using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Apex.Formats;

/// <summary>A virtual segment: a group of pages sharing memory flags. 16 bytes on disk.</summary>
public readonly record struct RPakSegment( uint Flags, uint Align, ulong Size );

/// <summary>A page of data. 12 bytes on disk. Pages are stored back to back, in order, after the tables.</summary>
public readonly record struct RPakPage( uint Segment, uint Align, uint Size );

/// <summary>A (page, offset) location. Used for pointer slots and GUID slots.</summary>
public readonly record struct RPakPtr( uint Page, uint Offset );

/// <summary>One asset entry. 0x50 bytes on disk.</summary>
public readonly record struct RPakAsset(
	ulong Guid,
	RPakPtr Head, RPakPtr Data,
	ulong StarpakOffset, ulong OptStarpakOffset,
	ushort PageEnd, ushort RemainingDependencies,
	uint DependentsIndex, uint DependenciesIndex, uint DependentsCount, uint DependenciesCount,
	uint HeaderSize, uint Version, uint Magic )
{
	/// <summary>The 4-character asset type, e.g. "mdl_", "txtr", "matl", "uiia".</summary>
	public string Type => new string( new[] { (char)(Magic & 0xFF), (char)((Magic >> 8) & 0xFF), (char)((Magic >> 16) & 0xFF), (char)(Magic >> 24) } );
}

/// <summary>
/// A parsed RPak v8 file. Layout of the (decompressed) body, in order:
/// starpak refs | optional starpak refs | segments | pages | pointer slots | assets | GUID slots | relations | extra | page data.
/// Patch paks (patch index &gt; 0, files named "name(01).rpak") are NOT handled: their body is a 0x1a byte prefix (patch header: edit stream size,
/// count, base pak compressed/decompressed size) + a complete table set (starpak refs ... extra) describing the FINAL pages, followed by an edit
/// stream (about 0x8c bytes, bit-packed, not decoded) and only the data of the pages that are new. The base pak stays usable as is.
/// </summary>
public sealed partial class RPakFile
{
	public RPakHeaderV8 Header { get; private set; }
	public byte[] Body { get; private set; }
	public string[] StarpakRefs { get; private set; }
	public string[] OptStarpakRefs { get; private set; }
	public RPakSegment[] Segments { get; private set; }
	public RPakPage[] Pages { get; private set; }
	/// <summary>Locations in page data that hold a (page, offset) pointer.</summary>
	public RPakPtr[] PointerSlots { get; private set; }
	public RPakAsset[] Assets { get; private set; }
	/// <summary>Locations in page data that hold a u64 asset GUID reference (to this pak or another).</summary>
	public RPakPtr[] GuidSlots { get; private set; }
	/// <summary>For each GUID slot that targets an asset in this pak, that asset's index.</summary>
	public uint[] Relations { get; private set; }
	/// <summary>Header-sized (0x74) block between the relations and the page data. Meaning not decoded yet.</summary>
	public byte[] Extra { get; private set; }
	/// <summary>Offset in <see cref="Body"/> where page data starts.</summary>
	public int PageDataStart { get; private set; }
	int[] pageStart;

	// Large paks (common.rpak decompresses to 1.5 GB) are decoded block by block, only where a lookup touches them
	IRandomAccess lazySource;
	long[] lazyBlocks;
	bool[] lazyDone;
	readonly object lazyGate = new();
	/// <summary>True when only some blocks of the body are decoded (the rest is filled in on demand by <see cref="Resolve"/>).</summary>
	public bool IsLazy => lazySource != null;

	public static RPakFile Parse( ReadOnlySpan<byte> file )
	{
		var body = RPakLoader.ReadBody( file, out var hdr );
		if ( body == null ) throw new InvalidOperationException( "RPak body could not be decompressed." );
		if ( hdr.PatchIndex != 0 ) throw new NotSupportedException( "Patch paks are not supported yet." );
		return Build( hdr, body, hdr.RelationCount, hdr.ExtraSize );
	}

	/// <summary>Whole-file parse for small paks, block-on-demand for big ones.</summary>
	public static RPakFile Open( IRandomAccess file )
	{
		var head = new byte[RPakHeaderV8.Size];
		file.Read( 0, head );
		var hdr = RPakHeaderV8.Read( head );
		if ( hdr.IsOodle && hdr.PatchIndex == 0 && hdr.DecompressedSize - RPakHeaderV8.Size > LazyThreshold && hdr.DecompressedSize - RPakHeaderV8.Size < int.MaxValue )
			return ParseLazy( file, tablesOnly: false );
		var bytes = new byte[file.Length];
		file.Read( 0, bytes );
		return Parse( bytes );
	}

	const long LazyThreshold = 96L << 20;

	/// <summary>
	/// Reads a pak whose body is a run of independent 16 MiB blocks without decoding all of it: the tables come from the first blocks and the page
	/// data is decoded when <see cref="Resolve"/> reaches it. With <paramref name="tablesOnly"/> nothing but the tables is decoded.
	/// </summary>
	public static RPakFile ParseLazy( IRandomAccess file, bool tablesOnly )
	{
		var head = new byte[RPakHeaderV8.Size];
		file.Read( 0, head );
		var hdr = RPakHeaderV8.Read( head );
		if ( !hdr.IsOodle ) throw new NotSupportedException( "Only Oodle paks can be read lazily." );
		if ( hdr.PatchIndex != 0 ) throw new NotSupportedException( "Patch paks are not supported yet." );
		long dsz = (long)hdr.DecompressedSize - RPakHeaderV8.Size;
		if ( dsz <= 0 || dsz >= int.MaxValue ) throw new InvalidOperationException( "RPak body too large to map." );
		var blocks = RPakLoader.ScanBlocks( file, RPakHeaderV8.Size, Math.Min( (long)hdr.CompressedSize, file.Length ), dsz );
		if ( blocks == null ) throw new InvalidOperationException( "RPak block framing not recognised." );

		long tables = hdr.StarpakRefBytes + hdr.StarpakOptRefBytes + hdr.SegmentCount * 16L + hdr.PageCount * 12L + hdr.PointerCount * 8L
			+ hdr.AssetCount * 0x50L + hdr.GuidSlotCount * 8L + hdr.RelationCount * 4L + hdr.ExtraSize;
		int bs = Apex.Oodle.OodleDecoder.BlockSize;
		int tableBlocks = (int)Math.Min( blocks.Length - 1, (tables + bs - 1) / bs );
		var f = new RPakFile { lazySource = file, lazyBlocks = blocks, lazyDone = new bool[blocks.Length - 1] };
		var body = new byte[tablesOnly ? Math.Min( dsz, (long)tableBlocks * bs ) : dsz];
		f.Body = body;
		for ( int k = 0; k < tableBlocks; k++ ) f.DecodeBlock( k );

		var built = Build( hdr, body, hdr.RelationCount, hdr.ExtraSize, tablesOnly: tablesOnly, lazy: !tablesOnly );
		built.lazySource = tablesOnly ? null : file;
		built.lazyBlocks = blocks;
		built.lazyDone = f.lazyDone;
		return built;
	}

	void DecodeBlock( int k )
	{
		if ( lazyDone[k] ) return;
		int bs = Apex.Oodle.OodleDecoder.BlockSize;
		var src = new byte[lazyBlocks[k + 1] - lazyBlocks[k]];
		lazySource.Read( lazyBlocks[k], src );
		int at = k * bs;
		int len = (int)Math.Min( bs, (long)Body.Length - at );
		if ( !Apex.Oodle.Oodle.TryDecompress( src, Body.AsSpan( at, len ) ) ) throw new InvalidDataException( $"RPak block {k} could not be decoded." );
		lazyDone[k] = true;
	}

	/// <summary>Makes sure the blocks covering [start, start + length) of the body are decoded.</summary>
	void EnsureRange( int start, int length )
	{
		if ( lazySource == null || length <= 0 ) return;
		int bs = Apex.Oodle.OodleDecoder.BlockSize;
		int first = start / bs, last = (int)(((long)start + length - 1) / bs);
		lock ( lazyGate )
			for ( int k = first; k <= last && k < lazyDone.Length; k++ ) DecodeBlock( k );
	}

	/// <summary>Parses just the tables of a pak (assets, GUID slots, ...); page data is not available, so only asset type/GUID/offset fields are meaningful.</summary>
	public static RPakFile ParseTables( IRandomAccess file )
	{
		var body = RPakLoader.ReadTables( file, out var hdr );
		if ( body == null )
		{
			// tables that span several blocks (common.rpak): decode just those blocks
			if ( hdr.IsOodle && hdr.PatchIndex == 0 ) return ParseLazy( file, tablesOnly: true );
			throw new InvalidOperationException( "RPak tables could not be read on their own." );
		}
		if ( hdr.PatchIndex != 0 ) throw new NotSupportedException( "Patch paks are not supported yet." );
		return Build( hdr, body, hdr.RelationCount, hdr.ExtraSize, tablesOnly: true );
	}

	internal static RPakFile Build( RPakHeaderV8 hdr, byte[] b, uint relCount, uint extraSize, bool tablesOnly = false, bool lazy = false )
	{
		var f = new RPakFile { Header = hdr, Body = b };
		int o = 0;
		f.StarpakRefs = ReadStrings( b, ref o, hdr.StarpakRefBytes );
		f.OptStarpakRefs = ReadStrings( b, ref o, hdr.StarpakOptRefBytes );

		f.Segments = new RPakSegment[hdr.SegmentCount];
		for ( int i = 0; i < f.Segments.Length; i++, o += 16 )
			f.Segments[i] = new RPakSegment( U32( b, o ), U32( b, o + 4 ), U64( b, o + 8 ) );

		f.Pages = new RPakPage[hdr.PageCount];
		long pageBytes = 0;
		for ( int i = 0; i < f.Pages.Length; i++, o += 12 )
		{
			f.Pages[i] = new RPakPage( U32( b, o ), U32( b, o + 4 ), U32( b, o + 8 ) );
			pageBytes += f.Pages[i].Size;
		}

		f.PointerSlots = ReadPtrs( b, ref o, hdr.PointerCount );

		f.Assets = new RPakAsset[hdr.AssetCount];
		for ( int i = 0; i < f.Assets.Length; i++, o += 0x50 )
		{
			f.Assets[i] = new RPakAsset(
				U64( b, o ), new RPakPtr( U32( b, o + 0x10 ), U32( b, o + 0x14 ) ), new RPakPtr( U32( b, o + 0x18 ), U32( b, o + 0x1C ) ),
				U64( b, o + 0x20 ), U64( b, o + 0x28 ),
				U16( b, o + 0x30 ), U16( b, o + 0x32 ),
				U32( b, o + 0x34 ), U32( b, o + 0x38 ), U32( b, o + 0x3C ), U32( b, o + 0x40 ),
				U32( b, o + 0x44 ), U32( b, o + 0x48 ), U32( b, o + 0x4C ) );
		}

		f.GuidSlots = ReadPtrs( b, ref o, hdr.GuidSlotCount );

		f.Relations = new uint[relCount];
		for ( int i = 0; i < f.Relations.Length; i++, o += 4 ) f.Relations[i] = U32( b, o );

		f.Extra = b.AsSpan( o, (int)extraSize ).ToArray();
		o += (int)extraSize;

		f.PageDataStart = o;
		if ( tablesOnly ) return f;
		if ( !lazy && o + pageBytes != b.Length ) throw new InvalidDataException( "RPak layout mismatch: tables + pages do not fill the body." );
		f.pageStart = new int[f.Pages.Length];
		int x = o;
		for ( int i = 0; i < f.Pages.Length; i++ ) { f.pageStart[i] = x; x += (int)f.Pages[i].Size; }
		return f;
	}

	/// <summary>Absolute offset in <see cref="Body"/> of a (page, offset) location, or -1 if out of range.</summary>
	public int Resolve( RPakPtr p )
	{
		if ( p.Page >= (uint)Pages.Length || p.Offset > Pages[p.Page].Size ) return -1;
		if ( lazySource != null ) EnsureRange( pageStart[p.Page], (int)Pages[p.Page].Size );
		if ( patchPlan != null ) BuildPatchedPage( (int)p.Page );
		return pageStart[p.Page] + (int)p.Offset;
	}

	/// <summary>The asset's header bytes (the bytes at its head pointer, HeaderSize long).</summary>
	public ReadOnlySpan<byte> GetHeader( in RPakAsset a )
	{
		int at = Resolve( a.Head );
		if ( at < 0 || at + (long)a.HeaderSize > Body.Length ) return default;
		return Body.AsSpan( at, (int)a.HeaderSize );
	}

	/// <summary>Follows a pointer stored at a location: reads the (page, offset) value there and resolves it.</summary>
	public int Follow( RPakPtr slot )
	{
		int at = Resolve( slot );
		if ( at < 0 || at + 8 > Body.Length ) return -1;
		return Resolve( new RPakPtr( U32( Body, at ), U32( Body, at + 4 ) ) );
	}

	static RPakPtr[] ReadPtrs( byte[] b, ref int o, uint count )
	{
		var r = new RPakPtr[count];
		for ( int i = 0; i < r.Length; i++, o += 8 ) r[i] = new RPakPtr( U32( b, o ), U32( b, o + 4 ) );
		return r;
	}

	static string[] ReadStrings( byte[] b, ref int o, int bytes )
	{
		var list = new List<string>();
		int end = o + bytes, s = o;
		for ( int i = o; i < end; i++ )
		{
			if ( b[i] != 0 ) continue;
			if ( i > s )
			{
				var c = new char[i - s];
				for ( int k = 0; k < c.Length; k++ ) c[k] = (char)b[s + k];
				list.Add( new string( c ) );
			}
			s = i + 1;
		}
		o = end;
		return list.ToArray();
	}

	static ushort U16( byte[] b, int o ) => BinaryPrimitives.ReadUInt16LittleEndian( b.AsSpan( o ) );
	static uint U32( byte[] b, int o ) => BinaryPrimitives.ReadUInt32LittleEndian( b.AsSpan( o ) );
	static ulong U64( byte[] b, int o ) => BinaryPrimitives.ReadUInt64LittleEndian( b.AsSpan( o ) );
}

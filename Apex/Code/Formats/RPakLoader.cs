using System;

namespace Apex.Formats;

public static class RPakLoader
{
	/// <summary>Returns the decompressed body (everything after the 0x80 header) of an RPak v8 file, or null on failure.</summary>
	public static byte[] ReadBody( ReadOnlySpan<byte> file, out RPakHeaderV8 header )
	{
		header = RPakHeaderV8.Read( file );
		long dsz = (long)header.DecompressedSize - RPakHeaderV8.Size;
		if ( dsz < 0 || dsz > int.MaxValue ) return null;
		var body = new byte[dsz];
		if ( header.IsOodle )
		{
			long end = (long)header.CompressedSize;
			if ( end < RPakHeaderV8.Size || end > file.Length ) return null;
			return Apex.Oodle.Oodle.TryDecompressLeviathan( file.Slice( RPakHeaderV8.Size, (int)(end - RPakHeaderV8.Size) ), body ) ? body : null;
		}
		if ( file.Length - RPakHeaderV8.Size < dsz ) return null;
		file.Slice( RPakHeaderV8.Size, (int)dsz ).CopyTo( body );
		return body;
	}

	/// <summary>
	/// Reads only the leading part of the body that holds the tables (starpak refs ... extra) from a file, without decoding the page data.
	/// The first Oodle block (16 MiB) is independent, so a prefix that ends on a 256 KiB boundary decodes on its own. Returns null when the tables
	/// are larger than one block (use <see cref="ReadBody"/> then).
	/// </summary>
	public static byte[] ReadTables( IRandomAccess file, out RPakHeaderV8 header )
	{
		var head = new byte[RPakHeaderV8.Size];
		file.Read( 0, head );
		header = RPakHeaderV8.Read( head );
		long dsz = (long)header.DecompressedSize - RPakHeaderV8.Size;
		long tables = header.StarpakRefBytes + header.StarpakOptRefBytes + header.SegmentCount * 16L + header.PageCount * 12L + header.PointerCount * 8L
			+ header.AssetCount * 0x50L + header.GuidSlotCount * 8L + header.RelationCount * 4L + header.ExtraSize;
		long want = Math.Min( dsz, (tables + 0x3FFFF) & ~0x3FFFFL );
		if ( dsz < 0 || want > Apex.Oodle.OodleDecoder.BlockSize ) return null;
		var body = new byte[want];
		if ( header.IsOodle )
		{
			long avail = Math.Min( (long)header.CompressedSize, file.Length ) - RPakHeaderV8.Size;
			long take = Math.Min( avail, want + 0x100000 );
			if ( take <= 0 ) return null;
			var src = new byte[take];
			file.Read( RPakHeaderV8.Size, src );
			return Apex.Oodle.Oodle.TryDecompress( src, body ) ? body : null;
		}
		file.Read( RPakHeaderV8.Size, body );
		return body;
	}

	/// <summary>
	/// Finds where each 16 MiB Oodle block of the body starts in the file without decoding anything: every 256 KiB quantum begins with a 2 byte
	/// header and a 3 byte size field (the same framing the decoder reads), so the compressed size of each quantum is known. The returned array has
	/// one entry per block plus the end offset; null if the framing is not what is expected.
	/// </summary>
	public static long[] ScanBlocks( IRandomAccess file, long start, long end, long rawLength )
	{
		int blockSize = Apex.Oodle.OodleDecoder.BlockSize;
		int blocks = (int)((rawLength + blockSize - 1) / blockSize);
		var starts = new long[blocks + 1];
		Span<byte> b = stackalloc byte[3];
		long pos = start;
		for ( int k = 0; k < blocks; k++ )
		{
			starts[k] = pos;
			int blockLen = (int)Math.Min( blockSize, rawLength - (long)k * blockSize );
			int rel = 0;
			bool uncompressed = false, checksums = false;
			while ( rel < blockLen )
			{
				if ( (rel & 0x3FFFF) == 0 )
				{
					if ( pos + 2 > end ) return null;
					file.Read( pos, b.Slice( 0, 2 ) );
					if ( (b[0] & 0xF) != 0xC || ((b[0] >> 4) & 3) != 0 ) return null;
					uncompressed = ((b[0] >> 6) & 1) != 0;
					checksums = (b[1] >> 7) != 0;
					pos += 2;
				}
				int left = Math.Min( 0x40000, blockLen - rel );
				if ( uncompressed ) pos += left;
				else
				{
					if ( pos + 3 > end ) return null;
					file.Read( pos, b );
					uint v = (uint)((b[0] << 16) | (b[1] << 8) | b[2]);
					uint size = v & 0x3FFFF;
					if ( size != 0x3ffff ) { pos += checksums ? 6 : 3; pos += size + 1; }
					else if ( (v >> 18) == 1 ) pos += 4;
					else return null;
				}
				rel += left;
			}
		}
		starts[blocks] = pos;
		return pos <= end ? starts : null;
	}
}

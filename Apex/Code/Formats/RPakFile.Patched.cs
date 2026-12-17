using System;
using System.Collections.Generic;
using System.IO;

namespace Apex.Formats;

/// <summary>
/// Patched paks ("name(01).rpak"). The patch carries the final tables, an edit stream and only the pages that are new; every other page is rebuilt
/// from the older pak of the chain ("name.rpak" for level 0) by the stream (see <see cref="RPakPatcher"/>). The result is a pak like any other:
/// its body is allocated at the final size but a page is only filled in when <see cref="Resolve"/> first reaches it.
/// </summary>
public sealed partial class RPakFile
{
	RPakPatcher.Segment[][] patchPlan;
	RPakPatcher patcher;
	bool[] patchBuilt;
	readonly object patchGate = new();
	List<(long Start, long Length, Action<long, Span<byte>> Read)> patchSources;
	readonly List<IDisposable> handles = [];

	/// <summary>File handles this pak keeps open (the older paks of a patch chain read lazily); dispose them when the pak is dropped.</summary>
	public IReadOnlyList<IDisposable> Handles => handles;
	public bool IsPatched => patchPlan != null;

	/// <summary>
	/// Bytes of the body that are actually decoded right now (a lazily read or patched pak only fills in the blocks and pages that were touched).
	/// The mount's pak cache evicts by this, so one big map pak does not push out everything else.
	/// </summary>
	public long ResidentBytes
	{
		get
		{
			if ( patchBuilt != null )
			{
				long total = PageDataStart;
				for ( int i = 0; i < patchBuilt.Length; i++ ) if ( patchBuilt[i] ) total += Pages[i].Size;
				return total;
			}
			if ( lazyDone != null )
			{
				long blocks = 0;
				foreach ( var done in lazyDone ) if ( done ) blocks++;
				return blocks * Apex.Oodle.OodleDecoder.BlockSize;
			}
			return Body.Length;
		}
	}

	/// <summary>Hands a file handle to the pak (a lazily read pak needs its file for as long as it lives).</summary>
	public void Own( IDisposable handle ) => handles.Add( handle );

	/// <summary>Closes the files this pak keeps open.</summary>
	public void Dispose()
	{
		foreach ( var handle in handles ) handle.Dispose();
		handles.Clear();
	}

	/// <summary>Copies bytes of the raw (undecoded-until-needed) body, as the patch edit stream addresses them.</summary>
	internal void ReadRaw( long offset, Span<byte> destination )
	{
		EnsureRange( (int)offset, destination.Length );
		Body.AsSpan( (int)offset, destination.Length ).CopyTo( destination );
	}

	/// <summary>
	/// Opens a patch pak. <paramref name="openLevel"/> returns the file of an older level of the chain (0 is the base pak) or null if it is missing;
	/// the handles it returns stay open until the pak's <see cref="Handles"/> are disposed.
	/// </summary>
	public static RPakFile OpenPatched( IRandomAccess patchFile, Func<int, IRandomAccess> openLevel )
	{
		var bytes = new byte[patchFile.Length];
		patchFile.Read( 0, bytes );
		var body = RPakLoader.ReadBody( bytes, out var hdr );
		if ( body == null ) throw new InvalidDataException( "Patch pak could not be decompressed." );
		if ( hdr.PatchIndex == 0 ) throw new InvalidOperationException( "Not a patch pak." );

		// 4 bytes edit stream size, 4 bytes first rebuilt page, 16 bytes per older pak (their sizes), then the level of each
		int count = hdr.PatchIndex;
		int streamSize = BitConverter.ToInt32( body, 0 );
		int firstPage = BitConverter.ToInt32( body, 4 );
		var levels = new int[count];
		for ( int i = 0; i < count; i++ ) levels[i] = BitConverter.ToUInt16( body, 8 + count * 16 + i * 2 );
		int tablesStart = 8 + count * 18;

		long tables = hdr.StarpakRefBytes + hdr.StarpakOptRefBytes + hdr.SegmentCount * 16L + hdr.PageCount * 12L + hdr.PointerCount * 8L
			+ hdr.AssetCount * 0x50L + hdr.GuidSlotCount * 8L + hdr.RelationCount * 4L + hdr.ExtraSize;
		var tableBytes = body.AsSpan( tablesStart, (int)tables ).ToArray();
		var pagesOnly = Build( hdr, tableBytes, hdr.RelationCount, hdr.ExtraSize, tablesOnly: true );
		long pageBytes = 0;
		foreach ( var page in pagesOnly.Pages ) pageBytes += page.Size;
		if ( tables + pageBytes >= int.MaxValue ) throw new InvalidOperationException( "Patched pak too large to map." );

		var full = new byte[tables + pageBytes];
		tableBytes.CopyTo( full, 0 );
		var pak = Build( hdr, full, hdr.RelationCount, hdr.ExtraSize, lazy: true );

		// the source: this pak's own body first, then the older paks of the chain in order
		var sources = new List<(long Start, long Length, Action<long, Span<byte>> Read)>
		{
			(0, body.Length, ( at, dst ) => body.AsSpan( (int)at, dst.Length ).CopyTo( dst ))
		};
		long total = body.Length;
		try
		{
			foreach ( var level in levels )
			{
				var access = openLevel( level ) ?? throw new FileNotFoundException( $"Patch chain level {level} is missing." );
				if ( access is IDisposable owned ) pak.handles.Add( owned );
				var head = new byte[RPakHeaderV8.Size];
				access.Read( 0, head );
				var olderHeader = RPakHeaderV8.Read( head );
				long length = (long)olderHeader.DecompressedSize - RPakHeaderV8.Size;
				if ( olderHeader.PatchIndex == 0 )
				{
					var older = Open( access );
					sources.Add( (total, length, ( at, dst ) => older.ReadRaw( at, dst )) );
				}
				else
				{
					var all = new byte[access.Length];
					access.Read( 0, all );
					var raw = RPakLoader.ReadBody( all, out _ ) ?? throw new InvalidDataException( "Older patch level could not be decompressed." );
					sources.Add( (total, raw.Length, ( at, dst ) => raw.AsSpan( (int)at, dst.Length ).CopyTo( dst )) );
					length = raw.Length;
				}
				total += length;
			}

			// plan every page: first the ones this pak carries itself (copied as they are), then the rest through the stream
			long ownPages = tablesStart + tables + streamSize;
			var stream = body.AsSpan( tablesStart + (int)tables, streamSize ).ToArray();
			var patcher = new RPakPatcher( stream, total, ownPages, body.Length - ownPages );
			var plan = new RPakPatcher.Segment[pak.Pages.Length][];
			for ( int i = 0; i < plan.Length; i++ )
			{
				int page = (firstPage + i) % plan.Length;
				plan[page] = patcher.PlanPage( (int)pak.Pages[page].Size )
					?? throw new InvalidDataException( $"Patch stream ended before page {page} was rebuilt." );
			}
			pak.patcher = patcher;
			pak.patchSources = sources;
			pak.patchBuilt = new bool[plan.Length];
			pak.patchPlan = plan;
		}
		catch
		{
			foreach ( var handle in pak.handles ) handle.Dispose();
			throw;
		}
		return pak;
	}

	void BuildPatchedPage( int page )
	{
		lock ( patchGate )
		{
			if ( patchBuilt[page] ) return;
			var destination = Body.AsSpan( pageStart[page], (int)Pages[page].Size );
			foreach ( var segment in patchPlan[page] )
			{
				var target = destination.Slice( segment.Dest, segment.Length );
				if ( segment.FromStream ) patcher.Stream.AsSpan( (int)segment.Position, segment.Length ).CopyTo( target );
				else ReadSource( segment.Position, target );
			}
			patchBuilt[page] = true;
		}
	}

	void ReadSource( long position, Span<byte> destination )
	{
		while ( !destination.IsEmpty )
		{
			bool found = false;
			foreach ( var (start, length, read) in patchSources )
			{
				if ( position < start || position >= start + length ) continue;
				int take = (int)Math.Min( destination.Length, start + length - position );
				read( position - start, destination[..take] );
				destination = destination[take..];
				position += take;
				found = true;
				break;
			}
			if ( !found ) throw new InvalidDataException( "Patch read past the end of its source." );
		}
	}
}

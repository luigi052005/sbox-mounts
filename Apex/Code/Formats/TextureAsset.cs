using System;
using System.Buffers.Binary;

namespace Apex.Formats;

/// <summary>
/// A 'txtr' asset (header version 10, 0x38 bytes):
/// 0x00 (zero in the file), 0x08 u16 format, 0x0A u16 width, 0x0C u16 height, 0x10 u32 (always 1 so far),
/// 0x14 u32 total bytes of the streamed mips, 0x18 u8 mip count, 0x19 u8 number of those streamed mips that live in the
/// starpak (the rest of the streamed mips are in the optional starpak). Remaining mips are in the pak's own page data.
/// Mips are ordered largest first.
/// </summary>
public sealed class TextureAsset
{
	public ushort Format { get; private set; }
	public ushort Width { get; private set; }
	public ushort Height { get; private set; }
	public int MipCount { get; private set; }
	/// <summary>Number of mips that are streamed (in either starpak). The largest ones.</summary>
	public int StreamedMipCount { get; private set; }
	/// <summary>How many of the streamed mips are in the regular starpak; the largest ones before them are in the optional starpak.</summary>
	public int StarpakMipCount { get; private set; }
	public RPakAsset Asset { get; private set; }

	public int OptionalMipCount => StreamedMipCount - StarpakMipCount;

	/// <summary>Bytes per 4x4 block for block-compressed formats, or 0 if unknown. Format ids follow the DXGI-style table: 0/1 BC1, 2/3 BC2, 4/5 BC3, 6/7 BC4, 8/9 BC5, 10/11 BC6H, 12/13 BC7.</summary>
	public static int BlockBytes( int format ) => format switch
	{
		0 or 1 or 6 or 7 => 8,
		>= 2 and <= 5 or 8 or 9 or 10 or 11 or 12 or 13 => 16,
		_ => 0
	};

	public static long MipSize( int format, int width, int height, int mip )
	{
		int bpb = BlockBytes( format );
		if ( bpb == 0 ) throw new NotSupportedException( $"Texture format {format} is not a known block format." );
		long w = Math.Max( 1, width >> mip ), h = Math.Max( 1, height >> mip );
		return ((w + 3) / 4) * ((h + 3) / 4) * bpb;
	}

	public static TextureAsset Read( RPakFile pak, in RPakAsset asset )
	{
		if ( asset.Type != "txtr" ) throw new ArgumentException( "Not a txtr asset." );
		var h = pak.GetHeader( asset ).ToArray();
		if ( h.Length < 0x1C ) throw new InvalidOperationException( "txtr header too small." );
		var t = new TextureAsset
		{
			Asset = asset,
			Format = BinaryPrimitives.ReadUInt16LittleEndian( h.AsSpan( 8 ) ),
			Width = BinaryPrimitives.ReadUInt16LittleEndian( h.AsSpan( 10 ) ),
			Height = BinaryPrimitives.ReadUInt16LittleEndian( h.AsSpan( 12 ) ),
			MipCount = h[0x18],
			StarpakMipCount = h[0x19],
		};
		uint streamed = BinaryPrimitives.ReadUInt32LittleEndian( h.AsSpan( 0x14 ) );
		long acc = 0;
		int k = 0;
		if ( streamed != 0 )
		{
			k = -1;
			for ( int m = 0; m < t.MipCount; m++ )
			{
				acc += MipSize( t.Format, t.Width, t.Height, m );
				if ( acc == streamed ) { k = m + 1; break; }
			}
			if ( k < 0 ) throw new InvalidOperationException( "txtr streamed size does not match any mip prefix." );
		}
		t.StreamedMipCount = k;
		if ( t.StarpakMipCount > k ) throw new InvalidOperationException( "txtr starpak mip count exceeds streamed mips." );

		return t;
	}

	/// <summary>
	/// Loads every mip (largest first). <paramref name="openStarpak"/> receives the starpak's path as written in the pak
	/// (e.g. "paks\Win64\x.starpak") and returns it, or null if it is not available (the mips are then missing: null entries).
	/// </summary>
	public byte[][] LoadMips( RPakFile pak, Func<string, StarpakFile> openStarpak )
	{
		var mips = new byte[MipCount][];
		var sizes = new long[MipCount];
		for ( int m = 0; m < MipCount; m++ ) sizes[m] = MipSize( Format, Width, Height, m );

		int opt = OptionalMipCount;
		if ( opt > 0 )
		{
			int idx = (int)(Asset.OptStarpakOffset & 0xFFF);
			var sp = idx < pak.OptStarpakRefs.Length ? openStarpak( pak.OptStarpakRefs[idx] ) : null;
			if ( sp != null ) ReadStreams( sp.ReadBlock( (long)(Asset.OptStarpakOffset & ~0xFFFul) ), mips, sizes, 0, opt );
		}
		if ( StarpakMipCount > 0 )
		{
			int idx = (int)(Asset.StarpakOffset & 0xFFF);
			var sp = idx < pak.StarpakRefs.Length ? openStarpak( pak.StarpakRefs[idx] ) : null;
			if ( sp != null ) ReadStreams( sp.ReadBlock( (long)(Asset.StarpakOffset & ~0xFFFul) ), mips, sizes, opt, StarpakMipCount );
		}
		// The mips kept inside the pak are stored smallest first, each rounded up to 16 bytes, and the run starts at 1x1
		// even though the mip count stops earlier (a 512x512 texture with 8 mips has 1x1, 2x2 and 4x4 in 16-byte slots, then 8x8 ... up to the first mip that is not streamed).
		int dataAt = pak.Resolve( Asset.Data );
		int last = 0;
		while ( (Math.Max( Width, Height ) >> (last + 1)) >= 1 ) last++;
		int at = 0;
		for ( int m = last; m >= StreamedMipCount; m-- )
		{
			long size = MipSize( Format, Width, Height, m );
			if ( m < MipCount && dataAt >= 0 && dataAt + at + size <= pak.Body.Length )
				mips[m] = pak.Body.AsSpan( dataAt + at, (int)size ).ToArray();
			at += (int)((size + 15) & ~15L);
		}
		return mips;
	}

	/// <summary>A starpak block is one Oodle stream per mip, each starting on a 0x1000 boundary; a block as large as its raw data is stored uncompressed.</summary>
	static void ReadStreams( byte[] block, byte[][] mips, long[] sizes, int first, int count )
	{
		if ( block == null ) return;
		long raw = 0;
		for ( int i = 0; i < count; i++ ) raw += sizes[first + i];
		int pos = 0;
		for ( int i = 0; i < count; i++ )
		{
			int m = first + i;
			var dst = new byte[sizes[m]];
			if ( block.Length == raw )
			{
				block.AsSpan( pos, dst.Length ).CopyTo( dst );
				pos += dst.Length;
			}
			else
			{
				if ( pos >= block.Length ) return;
				if ( Apex.Oodle.Oodle.TryDecompress( block.AsSpan( pos ), dst, out int used ) )
					pos = (pos + used + 0xFFF) & ~0xFFF;
				else
				{
					// A mip that did not compress is stored as plain bytes, without a stream header.
					if ( pos + dst.Length > block.Length ) return;
					block.AsSpan( pos, dst.Length ).CopyTo( dst );
					pos = (pos + dst.Length + 0xFFF) & ~0xFFF;
				}
			}
			mips[m] = dst;
		}
	}

	/// <summary>Largest mip that could be read: its index, size and data (null if none).</summary>
	public static byte[] BestMip( byte[][] mips, int width, int height, out int w, out int h )
	{
		for ( int m = 0; m < mips.Length; m++ )
		{
			if ( mips[m] == null ) continue;
			w = Math.Max( 1, width >> m ); h = Math.Max( 1, height >> m );
			return mips[m];
		}
		w = h = 0;
		return null;
	}

	/// <summary>
	/// The contiguous run of mips that could be read, starting at the largest available one, concatenated (largest first) as a texture upload expects.
	/// <paramref name="w"/> and <paramref name="h"/> are the size of the first mip in the run, <paramref name="count"/> how many mips it holds.
	/// </summary>
	public static byte[] MipChain( byte[][] mips, int width, int height, out int w, out int h, out int count )
	{
		w = h = count = 0;
		int first = Array.FindIndex( mips, m => m != null );
		if ( first < 0 ) return null;
		int total = 0, n = 0;
		for ( int m = first; m < mips.Length && mips[m] != null; m++ ) { total += mips[m].Length; n++; }
		var all = new byte[total];
		int at = 0;
		for ( int m = first; m < first + n; m++ ) { mips[m].CopyTo( all, at ); at += mips[m].Length; }
		w = Math.Max( 1, width >> first ); h = Math.Max( 1, height >> first ); count = n;
		return all;
	}

	/// <summary>The largest available mip no bigger than <paramref name="maxSize"/> on its longest side (falls back to the smallest one present).</summary>
	public int PickMip( byte[][] mips, int maxSize )
	{
		int best = -1;
		for ( int m = 0; m < mips.Length; m++ )
		{
			if ( mips[m] == null ) continue;
			best = m;
			if ( Math.Max( Width >> m, Height >> m ) <= maxSize ) break;
		}
		return best;
	}
}

using System;
using System.Buffers.Binary;

namespace Apex.Formats;

/// <summary>Software decoders for the single and dual channel block formats (BC4 / BC5), used for normal, gloss and occlusion maps.</summary>
public static class BlockDecode
{
	/// <summary>Decodes a BC4 image into one byte per pixel.</summary>
	public static byte[] Bc4( ReadOnlySpan<byte> data, int width, int height ) => Channel( data, width, height, 8, 0 );

	/// <summary>Decodes a BC5 image into two planes (red and green), one byte per pixel each.</summary>
	public static void Bc5( ReadOnlySpan<byte> data, int width, int height, out byte[] r, out byte[] g )
	{
		r = Channel( data, width, height, 16, 0 );
		g = Channel( data, width, height, 16, 8 );
	}

	static byte[] Channel( ReadOnlySpan<byte> data, int width, int height, int blockBytes, int channelOffset )
	{
		var result = new byte[width * height];
		int bw = (width + 3) / 4, bh = (height + 3) / 4;
		Span<byte> pal = stackalloc byte[8];
		for ( int by = 0; by < bh; by++ )
		for ( int bx = 0; bx < bw; bx++ )
		{
			int at = (by * bw + bx) * blockBytes + channelOffset;
			if ( at + 8 > data.Length ) return result;
			int a0 = data[at], a1 = data[at + 1];
			pal[0] = (byte)a0; pal[1] = (byte)a1;
			if ( a0 > a1 )
				for ( int i = 1; i <= 6; i++ ) pal[i + 1] = (byte)(((7 - i) * a0 + i * a1 + 3) / 7);
			else
			{
				for ( int i = 1; i <= 4; i++ ) pal[i + 1] = (byte)(((5 - i) * a0 + i * a1 + 2) / 5);
				pal[6] = 0; pal[7] = 255;
			}
			ulong bits = BinaryPrimitives.ReadUInt64LittleEndian( data.Slice( at ) ) >> 16;
			for ( int p = 0; p < 16; p++ )
			{
				int x = bx * 4 + (p & 3), y = by * 4 + (p >> 2);
				if ( x < width && y < height ) result[y * width + x] = pal[(int)((bits >> (p * 3)) & 7)];
			}
		}
		return result;
	}
}

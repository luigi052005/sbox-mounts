using System;
using System.Buffers.Binary;

namespace Apex.Formats;

/// <summary>Builds a DDS file (DX10 header) from block-compressed mips, largest first.</summary>
public static class DdsWriter
{
	/// <summary>DXGI format for an RPak texture format id (BC1..BC7, unorm/srgb pairs).</summary>
	public static uint DxgiFormat( int format ) => format switch
	{
		0 => 71, 1 => 72, 2 => 74, 3 => 75, 4 => 77, 5 => 78, 6 => 80, 7 => 81,
		8 => 83, 9 => 84, 10 => 95, 11 => 96, 12 => 98, 13 => 99,
		_ => throw new NotSupportedException( $"No DXGI format for texture format {format}." )
	};

	public static byte[] Write( int format, int width, int height, byte[][] mips )
	{
		int total = 148;
		foreach ( var m in mips ) total += m.Length;
		var o = new byte[total];
		void W( int at, uint v ) => BinaryPrimitives.WriteUInt32LittleEndian( o.AsSpan( at ), v );
		W( 0, 0x20534444 );          // "DDS "
		W( 4, 124 );
		W( 8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000 ); // caps, height, width, pixelformat, mipmapcount, linearsize
		W( 12, (uint)height );
		W( 16, (uint)width );
		W( 20, (uint)mips[0].Length );
		W( 28, (uint)mips.Length );
		W( 76, 32 );                 // pixel format size
		W( 80, 0x4 );                // FOURCC
		W( 84, 0x30315844 );         // "DX10"
		W( 108, 0x8 | 0x1000 | 0x400000 );
		W( 128, DxgiFormat( format ) );
		W( 132, 3 );                 // texture2D
		W( 140, 1 );                 // array size
		int at = 148;
		foreach ( var m in mips ) { m.CopyTo( o, at ); at += m.Length; }
		return o;
	}
}

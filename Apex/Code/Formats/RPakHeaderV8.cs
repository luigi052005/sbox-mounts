using System;
using System.Buffers.Binary;
using System.IO;

namespace Apex.Formats;

/// <summary>
/// Apex Legends RPak v8 header (0x80 bytes, always uncompressed). Everything after it is compressed
/// (flag 0x200 = Oodle on 3,4xx of 4,7xx paks in the 3.0.2.40 install; 0x20-only paks are stored raw).
/// Fields marked (?) are located by inspection of real paks but not yet validated against decompressed data.
/// </summary>
public readonly record struct RPakHeaderV8(
	ushort Version, ushort Flags, ulong CreatedTime, ulong Hash,
	ulong CompressedSize, ulong DecompressedSize, ulong EmbeddedStarpakOffset, ulong EmbeddedStarpakSize,
	ushort StarpakRefBytes, ushort StarpakOptRefBytes, ushort SegmentCount, ushort PageCount,
	ushort PatchIndex, uint PointerCount, uint AssetCount, uint GuidSlotCount, uint RelationCount, uint ExtraSize )
{
	public const int Size = 0x80;
	public bool IsOodle => (Flags & 0x200) != 0;
	public bool IsRTech => (Flags & 0x100) != 0;

	public static RPakHeaderV8 Read( ReadOnlySpan<byte> h )
	{
		if ( h.Length < Size || BinaryPrimitives.ReadUInt32LittleEndian( h ) != 0x6b615052 )
			throw new InvalidDataException( "Not an RPak." );
		var version = BinaryPrimitives.ReadUInt16LittleEndian( h[4..] );
		if ( version != 8 ) throw new NotSupportedException( $"RPak v{version}; this reader handles v8." );
		var a = h.Slice( 0, Size ).ToArray();
		ushort U16( int o ) => BinaryPrimitives.ReadUInt16LittleEndian( a.AsSpan( o ) );
		uint U32( int o ) => BinaryPrimitives.ReadUInt32LittleEndian( a.AsSpan( o ) );
		ulong U64( int o ) => BinaryPrimitives.ReadUInt64LittleEndian( a.AsSpan( o ) );
		return new( version, U16( 6 ), U64( 0x08 ), U64( 0x10 ), U64( 0x18 ), U64( 0x30 ), U64( 0x20 ), U64( 0x38 ),
			U16( 0x48 ), U16( 0x4A ), U16( 0x4C ), U16( 0x4E ), U16( 0x50 ), U32( 0x54 ), U32( 0x58 ), U32( 0x5C ), U32( 0x60 ), U32( 0x74 ) );
	}
}

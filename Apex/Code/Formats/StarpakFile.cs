using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Apex.Formats;

/// <summary>Minimal random-access byte source, so the format code does not care how files are opened.</summary>
public interface IRandomAccess
{
	long Length { get; }
	void Read( long offset, Span<byte> destination );
}

/// <summary>
/// A .starpak / .opt.starpak file: "SRPk" magic, version, data blocks aligned to 0x1000, then a table of
/// (offset, size) u64 pairs and finally a u64 entry count at the very end.
/// </summary>
public sealed class StarpakFile
{
	readonly IRandomAccess src;
	readonly Dictionary<long, long> sizes = new();
	public int EntryCount => sizes.Count;

	public StarpakFile( IRandomAccess source )
	{
		src = source;
		var head = new byte[8];
		src.Read( 0, head );
		if ( BinaryPrimitives.ReadUInt32LittleEndian( head ) != 0x6b505253 ) throw new InvalidDataException( "Not a starpak." );
		var cb = new byte[8];
		src.Read( src.Length - 8, cb );
		ulong count = BinaryPrimitives.ReadUInt64LittleEndian( cb );
		if ( count > (ulong)(src.Length / 16) ) throw new InvalidDataException( "Bad starpak entry count." );
		var table = new byte[count * 16];
		src.Read( src.Length - 8 - (long)count * 16, table );
		for ( int i = 0; i < (int)count; i++ )
			sizes[(long)BinaryPrimitives.ReadUInt64LittleEndian( table.AsSpan( i * 16 ) )] = (long)BinaryPrimitives.ReadUInt64LittleEndian( table.AsSpan( i * 16 + 8 ) );
	}

	/// <summary>Size of the data block that starts at <paramref name="offset"/>, or -1 if there is none.</summary>
	public long SizeAt( long offset ) => sizes.TryGetValue( offset, out var s ) ? s : -1;

	public byte[] ReadBlock( long offset )
	{
		long size = SizeAt( offset );
		if ( size < 0 ) return null;
		var b = new byte[size];
		src.Read( offset, b );
		return b;
	}
}

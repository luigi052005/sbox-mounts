using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Apex.Formats;

/// <summary>
/// A map's rBSP, read from the wrapped files ("wrap" assets) of its "*_client_perm.rpak". Apex has no maps folder or VPK: the header is one wrap
/// (r2\maps\NAME.bsp, stored) and every lump another (r2\maps\NAME.bsp.00XX.bsp_lump.client), compressed with Oodle unless its compressed size is 0.
/// </summary>
public sealed class ApexBsp
{
	/// <summary>Wrap header words (u32): name pointer (page, offset), data pointer (page, offset), guid low, compressed size (0 = stored), size, flags...</summary>
	readonly record struct Wrap( RPakFile Pak, RPakPtr Data, uint Compressed, uint Size, ulong StarpakOffset );

	readonly Dictionary<string, Wrap> wraps = new( StringComparer.OrdinalIgnoreCase );
	readonly byte[] header;
	readonly Func<string, StarpakFile> openStarpak;

	public string Name { get; }
	/// <summary>rBSP version as stored: the low 16 bits are the version, the upper bits a flag (65590 = 54 with flag 1).</summary>
	public int Version { get; }
	public int Revision { get; }

	/// <summary>Opens a map from its client paks (NAME_client_perm.rpak holds the header and some lumps, NAME_client_temp.rpak the rest and the entity files).</summary>
	public ApexBsp( IReadOnlyList<RPakFile> paks, string name, Func<string, StarpakFile> openStarpak )
	{
		Name = name;
		this.openStarpak = openStarpak;
		foreach ( var pak in paks )
		{
			foreach ( var asset in pak.Assets )
			{
				if ( asset.Type != "wrap" ) continue;
				var h = pak.GetHeader( asset );
				if ( h.Length < 28 ) continue;
				var wrapName = ReadName( pak, asset );
				if ( wrapName is null ) continue;
				wraps[wrapName.Replace( '\\', '/' )] = new Wrap( pak, new RPakPtr( BinaryPrimitives.ReadUInt32LittleEndian( h.Slice( 8 ) ), BinaryPrimitives.ReadUInt32LittleEndian( h.Slice( 12 ) ) ),
					BinaryPrimitives.ReadUInt32LittleEndian( h.Slice( 20 ) ), BinaryPrimitives.ReadUInt32LittleEndian( h.Slice( 24 ) ), asset.StarpakOffset );
			}
		}

		if ( !wraps.TryGetValue( $"r2/maps/{name}.bsp", out var bsp ) ) throw new InvalidOperationException( $"{name}: no rBSP in this pak." );
		header = Read( bsp );
		if ( header.Length < 16 + 128 * 16 || BinaryPrimitives.ReadUInt32LittleEndian( header ) != 0x50534272 ) throw new InvalidOperationException( $"{name}: not an rBSP." );
		Version = BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 4 ) );
		Revision = BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 8 ) );
	}

	/// <summary>The BSP's name in a client pak, or null when the pak holds none ("mp_rr_district_mu1" for mp_rr_district_mu1_client_perm.rpak).</summary>
	public static string FindName( RPakFile clientPerm )
	{
		foreach ( var asset in clientPerm.Assets )
		{
			if ( asset.Type != "wrap" ) continue;
			var name = ReadName( clientPerm, asset )?.Replace( '\\', '/' );
			if ( name is not null && name.StartsWith( "r2/maps/", StringComparison.OrdinalIgnoreCase ) && name.EndsWith( ".bsp", StringComparison.OrdinalIgnoreCase ) )
				return name.Substring( 8, name.Length - 12 );
		}
		return null;
	}

	static string ReadName( RPakFile pak, RPakAsset asset )
	{
		var h = pak.GetHeader( asset );
		if ( h.Length < 8 ) return null;
		int at = pak.Resolve( new RPakPtr( BinaryPrimitives.ReadUInt32LittleEndian( h ), BinaryPrimitives.ReadUInt32LittleEndian( h.Slice( 4 ) ) ) );
		if ( at < 0 ) return null;
		var body = pak.Body;
		int end = at;
		while ( end < body.Length && end - at < 260 && body[end] != 0 ) end++;
		return Encoding.ASCII.GetString( body, at, end - at );
	}

	byte[] Read( Wrap wrap )
	{
		var pak = wrap.Pak;
		if ( wrap.StarpakOffset != ulong.MaxValue )
		{
			// the data is streamed: the starpak entry holds the (compressed) bytes, padded to the block size
			int index = (int)(wrap.StarpakOffset & 0xFFF);
			var starpak = index < pak.StarpakRefs.Length ? openStarpak( pak.StarpakRefs[index] ) : null;
			if ( starpak is null ) throw new InvalidOperationException( $"{Name}: the starpak of a lump is missing." );
			var block = starpak.ReadBlock( (long)(wrap.StarpakOffset & ~0xFFFul) );
			var data = new byte[wrap.Size];
			if ( wrap.Compressed == 0 ) { block.AsSpan( 0, (int)wrap.Size ).CopyTo( data ); return data; }
			if ( !Apex.Oodle.Oodle.TryDecompress( block.AsSpan( 0, (int)Math.Min( block.Length, wrap.Compressed ) ), data ) ) throw new InvalidOperationException( $"{Name}: a streamed lump failed to decompress." );
			return data;
		}
		int at = pak.Resolve( wrap.Data );
		if ( at < 0 ) throw new InvalidOperationException( $"{Name}: wrap data is outside the pak." );
		var result = new byte[wrap.Size];
		if ( wrap.Compressed == 0 )
		{
			pak.Body.AsSpan( at, (int)wrap.Size ).CopyTo( result );
			return result;
		}
		if ( !Apex.Oodle.Oodle.TryDecompress( pak.Body.AsSpan( at, (int)wrap.Compressed ), result ) ) throw new InvalidOperationException( $"{Name}: a lump failed to decompress." );
		return result;
	}

	public (int Offset, int Length) LumpRange( int lump ) => (
		BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 16 + lump * 16 ) ),
		BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 20 + lump * 16 ) ) );

	/// <summary>A lump's bytes (empty when the map has none).</summary>
	public byte[] Lump( int lump )
	{
		if ( wraps.TryGetValue( $"r2/maps/{Name}.bsp.{lump:X4}.bsp_lump.client", out var wrap ) ) return Read( wrap );
		var (offset, length) = LumpRange( lump );
		return length <= 0 || offset < 0 || (long)offset + length > header.Length ? Array.Empty<byte>() : header.AsSpan( offset, length ).ToArray();
	}

	/// <summary>The text of a map's entity file (NAME_env.ent, _fx, _script, _snd, _spawn), or null.</summary>
	public string EntityFile( string suffix ) => wraps.TryGetValue( $"r2/maps/{Name}{suffix}.ent", out var wrap ) ? Encoding.UTF8.GetString( Read( wrap ) ) : null;

	/// <summary>Whether the map has a wrapped lump file for this lump.</summary>
	public bool HasLump( int lump ) => wraps.ContainsKey( $"r2/maps/{Name}.bsp.{lump:X4}.bsp_lump.client" );
}

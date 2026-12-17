using System;
using System.Collections.Generic;
using System.Globalization;

namespace Apex.Formats;

/// <summary>Where an asset lives. Built by scanning every pak once; the result can be cached as TSV.</summary>
public readonly record struct AssetLocation( ulong Guid, string Type, int Version, string Pak, string Name );

/// <summary>GUID to location lookup across all paks (the same GUID can appear in several paks; the first one wins).</summary>
public sealed class AssetIndex
{
	readonly Dictionary<ulong, AssetLocation> map = new();
	public int Count => map.Count;

	public void Add( in AssetLocation a ) { map.TryAdd( a.Guid, a ); }
	public bool TryGet( ulong guid, out AssetLocation loc ) => map.TryGetValue( guid, out loc );
	public IEnumerable<AssetLocation> All => map.Values;

	/// <summary>Adds every asset of a parsed pak.</summary>
	public void AddPak( string pakFileName, RPakFile pak )
	{
		foreach ( var a in pak.Assets )
			Add( new AssetLocation( a.Guid, a.Type, (int)a.Version, pakFileName, FirstString( pak, a ) ) );
	}

	/// <summary>The first printable, null-terminated string that one of the asset header's pointers leads to (the asset's name for matl/mdl_/aseq/...).</summary>
	static string FirstString( RPakFile pak, in RPakAsset a )
	{
		foreach ( var s in pak.PointerSlots )
		{
			if ( s.Page != a.Head.Page || s.Offset < a.Head.Offset || s.Offset >= a.Head.Offset + a.HeaderSize ) continue;
			int at = pak.Follow( s );
			if ( at < 0 ) continue;
			int e = at;
			while ( e < pak.Body.Length && e - at < 260 && pak.Body[e] >= 32 && pak.Body[e] < 127 ) e++;
			if ( e - at >= 4 && e < pak.Body.Length && pak.Body[e] == 0 )
			{
				var c = new char[e - at];
				for ( int i = 0; i < c.Length; i++ ) c[i] = (char)pak.Body[at + i];
				return new string( c );
			}
		}
		return "";
	}

	public static AssetIndex FromTsv( IEnumerable<string> lines )
	{
		var ix = new AssetIndex();
		foreach ( var l in lines )
		{
			var t = l.Split( '\t' );
			if ( t.Length < 4 ) continue;
			ix.Add( new AssetLocation( ulong.Parse( t[0], NumberStyles.HexNumber ), t[1], int.Parse( t[2] ), t[3], t.Length > 4 ? t[4] : "" ) );
		}
		return ix;
	}

	public IEnumerable<string> ToTsv()
	{
		foreach ( var a in map.Values ) yield return $"{a.Guid:x16}\t{a.Type}\t{a.Version}\t{a.Pak}\t{a.Name}";
	}
}

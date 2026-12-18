using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Apex.Formats;

/// <summary>
/// A 'matl' asset (header version 23, 200 bytes). Confirmed fields:
/// 0x08 GUID slot (another material/asset), 0x10 own GUID, 0x18 name ptr, 0x20 surface-property ptr,
/// 0x58 GUID slot (shader set), 0x60 ptr to the texture GUID table, 0x68 ptr to the streaming-texture table,
/// 0x72 u16 width, 0x74 u16 height, 0x84 bit 0x80 two-sided. The asset's data block holds the shader constants.
/// </summary>
public sealed class MaterialAsset
{
	public RPakAsset Asset { get; private set; }
	public string Name { get; private set; }
	public string Surface { get; private set; }
	public ulong GuidAt08 { get; private set; }
	public ulong ShaderSetGuid { get; private set; }
	public ushort Width { get; private set; }
	public ushort Height { get; private set; }
	/// <summary>
	/// Whether the material draws both faces: bit 0x80 of the byte at +0x84. The game ships the same chain-link material twice, <c>chain_link_IMC_01</c> (0x90)
	/// and <c>chain_link_IMC_01_onesided</c> (0x30); across Olympus the bit is set on leaves, grass, nets, draped cloth and mesh fences and clear on walls,
	/// solid grates and the one-sided variants.
	/// </summary>
	public bool TwoSided { get; private set; }
	/// <summary>
	/// The first UV transform of the material's constants block (data +0x10): a 2x3 matrix (m00, m01, m10, m11, tx, ty). The identity for models, whose UVs run 0..1; terrain
	/// and blend materials keep their tiling here (1/256 for a ground layer) because the BSP stores world-space coordinates.
	/// </summary>
	public float[] UvTransform { get; private set; } = { 1, 0, 0, 1, 0, 0 };
	/// <summary>
	/// How much finer or coarser the second layer of a terrain blend tiles than the first: the third transform of the constants block divided by the first
	/// (the matrices run detail, macro, second layer; the dirt blend holds 1/256, 1/1024 and 1/1424). (1, 1) when there is no usable third transform.
	/// </summary>
	public (float X, float Y) SecondLayerScale { get; private set; } = (1, 1);
	/// <summary>
	/// Meaning of a texture slot, inferred from the texture formats seen in each slot across ~4,400 materials
	/// (slot 0 BC1/BC7 colour, 1 BC5 normal, 2 BC4 gloss, 3 BC1 specular, 5 BC4 occlusion). Slots 4 and 6+ vary and are only guesses.
	/// </summary>
	public static string SlotName( int slot ) => slot switch
	{
		0 => "albedo", 1 => "normal", 2 => "gloss", 3 => "specular", 4 => "emissive", 5 => "occlusion", 6 => "cavity",
		_ => "extra" + slot
	};

	/// <summary>Texture slot GUIDs in table order (0 = unused). Empty if the material has no table.</summary>
	public ulong[] TextureGuids { get; private set; } = Array.Empty<ulong>();

	public static MaterialAsset Read( RPakFile pak, in RPakAsset asset )
	{
		if ( asset.Type != "matl" ) throw new ArgumentException( "Not a matl asset." );
		var h = pak.GetHeader( asset ).ToArray();
		if ( h.Length < 0x78 ) throw new InvalidOperationException( "matl header too small." );
		var m = new MaterialAsset { Asset = asset };
		uint U32( int o ) => BinaryPrimitives.ReadUInt32LittleEndian( h.AsSpan( o ) );
		RPakPtr P( int o ) => new RPakPtr( U32( o ), U32( o + 4 ) );
		ulong U64( int o ) => BinaryPrimitives.ReadUInt64LittleEndian( h.AsSpan( o ) );

		m.GuidAt08 = SlotGuid( pak, asset, 0x08 );
		m.ShaderSetGuid = SlotGuid( pak, asset, 0x58 );
		m.Width = BinaryPrimitives.ReadUInt16LittleEndian( h.AsSpan( 0x72 ) );
		m.Height = BinaryPrimitives.ReadUInt16LittleEndian( h.AsSpan( 0x74 ) );
		m.TwoSided = h.Length > 0x84 && (h[0x84] & 0x80) != 0;
		m.Name = ReadString( pak, P( 0x18 ) );
		int data = pak.Resolve( asset.Data );
		if ( data >= 0 && data + 0x28 <= pak.Body.Length )
		{
			var t = new float[6];
			for ( int i = 0; i < 6; i++ ) t[i] = BitConverter.ToSingle( pak.Body, data + 0x10 + i * 4 );
			// a plausible transform only: finite, with a non-zero scale
			if ( Array.TrueForAll( t, float.IsFinite ) && MathF.Abs( t[0] ) > 1e-7f && MathF.Abs( t[3] ) > 1e-7f )
			{
				m.UvTransform = t;
				if ( data + 0x10 + 18 * 4 <= pak.Body.Length )
				{
					float sx = BitConverter.ToSingle( pak.Body, data + 0x10 + 12 * 4 ), sy = BitConverter.ToSingle( pak.Body, data + 0x10 + 15 * 4 );
					if ( float.IsFinite( sx ) && float.IsFinite( sy ) && MathF.Abs( sx ) > 1e-7f && MathF.Abs( sy ) > 1e-7f ) m.SecondLayerScale = (sx / t[0], sy / t[3]);
				}
			}
		}
		m.Surface = ReadString( pak, P( 0x20 ) );

		var table = P( 0x60 );
		int at = pak.Resolve( table );
		if ( at >= 0 && (table.Page != 0 || table.Offset != 0) )
		{
			// the table is a run of GUID slots; its length is the number of consecutive slots
			var list = new List<ulong>();
			for ( uint i = 0; ; i++ )
			{
				var slot = new RPakPtr( table.Page, table.Offset + i * 8 );
				if ( Array.IndexOf( pak.GuidSlots, slot ) < 0 ) break;
				list.Add( BinaryPrimitives.ReadUInt64LittleEndian( pak.Body.AsSpan( at + (int)i * 8 ) ) );
			}
			m.TextureGuids = list.ToArray();
		}
		return m;
	}

	static ulong SlotGuid( RPakFile pak, in RPakAsset a, int headerOffset )
	{
		var slot = new RPakPtr( a.Head.Page, a.Head.Offset + (uint)headerOffset );
		int at = pak.Resolve( slot );
		return at >= 0 && at + 8 <= pak.Body.Length ? BinaryPrimitives.ReadUInt64LittleEndian( pak.Body.AsSpan( at ) ) : 0;
	}

	static string ReadString( RPakFile pak, RPakPtr p )
	{
		int at = pak.Resolve( p );
		if ( at < 0 || (p.Page == 0 && p.Offset == 0) ) return null;
		int end = at;
		while ( end < pak.Body.Length && pak.Body[end] != 0 && end - at < 512 ) end++;
		var c = new char[end - at];
		for ( int i = 0; i < c.Length; i++ ) c[i] = (char)pak.Body[at + i];
		return new string( c );
	}
}

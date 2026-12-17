using System;
using Apex.Formats;

namespace Apex;

/// <summary>
/// Builds an s&amp;box material from an Apex 'matl'. Every texture is uploaded in its own block-compressed format with its mip chain (nothing is decoded in
/// software). Texture slots: 0 albedo, 1 normal (BC5), 2 gloss (BC4), 3 specular colour, 4 emissive colour or occlusion, 5/6 occlusion and cavity (BC4).
/// </summary>
static class MaterialBuilder
{
	/// <summary>Surface shader shipped with the mount (Assets/shaders/apex/standard.shader), same approach as the Unity mount.</summary>
	const string Shader = "shaders/apex/standard.shader";
	/// <summary>Textures larger than this on their longest side are uploaded without their top mips (a 2048 skin texture costs 16x a 512 one).</summary>
	const int MaxDimension = 1024;

	// Materials and textures are shared between models (skins reuse the same eye, skin and gear materials), so they are built once.
	/// <summary>Forgets the cached materials and textures; they belong to the session that created them.</summary>
	public static void ClearCaches() { materials.Clear(); textures.Clear(); }

	static readonly Dictionary<ulong, Material> materials = new();
	static readonly Dictionary<(ulong, int[]), Texture> textures = new();

	static readonly HashSet<ulong> hidden = new();

	/// <summary>True for materials that must not be drawn at all (the eye cornea is clear glass with a black albedo and would hide the eye).</summary>
	public static bool IsHidden( ulong materialGuid ) { lock ( materials ) return hidden.Contains( materialGuid ); }

	static bool IsTranslucentName( string name ) => name is not null && (name.Contains( "transparent", StringComparison.OrdinalIgnoreCase )
		|| name.Contains( "glass", StringComparison.OrdinalIgnoreCase ) || name.Contains( "eyeshadow", StringComparison.OrdinalIgnoreCase )
		|| name.Contains( "visor", StringComparison.OrdinalIgnoreCase ) || name.Contains( "_vfx", StringComparison.OrdinalIgnoreCase ) || name.Contains( "lens", StringComparison.OrdinalIgnoreCase ));

	static readonly int[] ColourFormats = { 0, 1, 2, 3, 4, 5, 12, 13 };
	static readonly int[] NormalFormats = { 8, 9 };
	static readonly int[] MonoFormats = { 6, 7 };

	static ImageFormat? Convert( int format ) => format switch
	{
		0 or 1 => ImageFormat.DXT1,
		2 or 3 => ImageFormat.DXT3,
		4 or 5 => ImageFormat.DXT5,
		6 or 7 => ImageFormat.ATI1N,
		8 or 9 => ImageFormat.ATI2N,
		12 or 13 => ImageFormat.BC7,
		_ => null
	};

	/// <summary>Never throws: a material that cannot be built comes back as null and the mesh stays grey.</summary>
	public static Material Build( PakSet set, RPakFile pak, ulong materialGuid, Func<string, StarpakFile> openStarpak, string name )
	{
		lock ( materials )
		{
			if ( materials.TryGetValue( materialGuid, out var cached ) ) return cached;
			Material built = null;
			try { built = BuildCore( set, pak, materialGuid, openStarpak, name ); }
			catch ( Exception e ) { Log.Warning( $"Apex: material {name} failed: {e.Message}" ); }
			materials[materialGuid] = built;
			return built;
		}
	}

	static Material BuildCore( PakSet set, RPakFile pak, ulong materialGuid, Func<string, StarpakFile> openStarpak, string name )
	{
		if ( !set.TryFind( materialGuid, "matl", pak, out var matPak, out var matAsset ) )
		{
			Log.Warning( $"Apex: {name}: material {materialGuid:x} not found in any pak" );
			return null;
		}
		MaterialAsset matl;
		try { matl = MaterialAsset.Read( matPak, matAsset ); }
		catch ( InvalidOperationException ) { return null; }

		if ( matl.Name is not null && matl.Name.Contains( "cornea", StringComparison.OrdinalIgnoreCase ) ) { hidden.Add( materialGuid ); return null; }

		var albedo = Compressed( set, matPak, matl, 0, ColourFormats, openStarpak, $"{name}/albedo" );
		if ( albedo is null )
		{
			Log.Warning( $"Apex: {name}: material {matl.Name} has no usable albedo" );
			return null;
		}

		var material = Material.Create( name, Shader );
		material.Set( "g_tColor", albedo );
		// block formats with an alpha channel: translucent materials blend, the rest (hair, cut-out gear) are alpha tested
		int albedoFormat = AlbedoFormat( set, matPak, matl );
		bool hasAlpha = albedoFormat is 2 or 3 or 4 or 5 or 12 or 13;
		bool translucent = hasAlpha && IsTranslucentName( matl.Name );
		material.SetFeature( "F_TRANSLUCENT", translucent ? 1 : 0 );
		material.SetFeature( "F_ALPHA_TEST", hasAlpha && !translucent ? 1 : 0 );
		material.Attributes.Set( "NeedsLightProbe", true );
		material.Attributes.Set( "UsesBakedLightingFromProbe", true );

		// unset textures would read as black, so each optional map is only switched on when it exists and always has a texture bound
		var normal = Compressed( set, matPak, matl, 1, NormalFormats, openStarpak, $"{name}/normal" );
		material.Set( "g_tNormal", normal ?? Texture.White );
		material.Set( "g_bUseNormal", normal is not null );
		var gloss = Compressed( set, matPak, matl, 2, MonoFormats, openStarpak, $"{name}/gloss" );
		material.Set( "g_tGloss", gloss ?? Texture.White );
		material.Set( "g_bUseGloss", gloss is not null );
		// occlusion is the first single-channel map from slot 4 up (slot 4 or 5 depending on the material)
		Texture occlusion = null;
		for ( int slot = 4; slot < matl.TextureGuids.Length && occlusion is null; slot++ )
			occlusion = Compressed( set, matPak, matl, slot, MonoFormats, openStarpak, $"{name}/ao{slot}" );
		material.Set( "g_tOcclusion", occlusion ?? Texture.White );
		material.Set( "g_bUseOcclusion", occlusion is not null );
		var specular = Compressed( set, matPak, matl, 3, ColourFormats, openStarpak, $"{name}/specular" );
		material.Set( "g_tSpecular", specular ?? Texture.White );
		material.Set( "g_bUseSpecular", specular is not null );
		// slot 4 is an emissive colour map only where it is a colour texture; elsewhere it holds a mono occlusion map
		var emissive = matl.TextureGuids.Length > 4 ? Compressed( set, matPak, matl, 4, ColourFormats, openStarpak, $"{name}/emissive" ) : null;
		material.Set( "g_tEmissive", emissive ?? Texture.White );
		material.Set( "g_bUseEmissive", emissive is not null );
		return material;
	}

	static int AlbedoFormat( PakSet set, RPakFile pak, MaterialAsset matl )
	{
		if ( matl.TextureGuids.Length == 0 || matl.TextureGuids[0] == 0 ) return -1;
		return set.TryFind( matl.TextureGuids[0], "txtr", pak, out var texPak, out var asset ) ? (int)TextureAsset.Read( texPak, asset ).Format : -1;
	}

	/// <summary>
	/// The block-compressed texture in a material slot with its mip chain (smallest mip first, which is how the engine reads an upload), or null if the
	/// slot is empty or holds another format. Textures are cached by GUID and expected format.
	/// </summary>
	static Texture Compressed( PakSet set, RPakFile pak, MaterialAsset matl, int slot, int[] formats, Func<string, StarpakFile> openStarpak, string name )
	{
		if ( slot >= matl.TextureGuids.Length || matl.TextureGuids[slot] == 0 ) return null;
		ulong guid = matl.TextureGuids[slot];
		lock ( textures )
		{
			if ( textures.TryGetValue( (guid, formats), out var cached ) ) return cached;
			Texture made = null;
			try { made = CreateTexture( set, pak, guid, formats, openStarpak, name ); }
			catch ( Exception e ) { Log.Warning( $"Apex: texture {name} failed: {e.Message}" ); }
			textures[(guid, formats)] = made;
			return made;
		}
	}

	static Texture CreateTexture( PakSet set, RPakFile pak, ulong guid, int[] formats, Func<string, StarpakFile> openStarpak, string name )
	{
		if ( !set.TryFind( guid, "txtr", pak, out var texPak, out var texAsset ) ) return null;
		TextureAsset texture;
		byte[][] mips;
		ImageFormat format;
		try
		{
			texture = TextureAsset.Read( texPak, texAsset );
			if ( Array.IndexOf( formats, texture.Format ) < 0 || Convert( texture.Format ) is not { } known ) return null;
			format = known;
			mips = texture.LoadMips( texPak, openStarpak );
		}
		catch ( InvalidOperationException ) { return null; }
		catch ( NotSupportedException ) { return null; }

		// start at the first mip small enough, then take the run of mips that could be read
		int first = -1;
		for ( int m = 0; m < mips.Length; m++ )
		{
			if ( mips[m] == null ) continue;
			if ( first < 0 ) first = m;
			if ( Math.Max( texture.Width >> m, texture.Height >> m ) <= MaxDimension ) { first = m; break; }
		}
		if ( first < 0 ) return null;
		int count = 0, total = 0;
		for ( int m = first; m < mips.Length && mips[m] != null; m++ ) { total += mips[m].Length; count++; }
		int w = Math.Max( 1, texture.Width >> first ), h = Math.Max( 1, texture.Height >> first );

		// the engine is Source 2 based: the chain goes smallest mip first
		var ordered = new byte[total];
		int at = 0;
		for ( int m = first + count - 1; m >= first; m-- ) { mips[m].CopyTo( ordered, at ); at += mips[m].Length; }

		Texture created;
		try { created = Texture.Create( w, h, format ).WithName( name ).WithData( ordered ).WithMips( count ).WithStaticUsage().Finish(); }
		catch ( Exception ) { created = Texture.Create( w, h, format ).WithName( name ).WithData( mips[first] ).WithStaticUsage().Finish(); }
		return created;
	}
}

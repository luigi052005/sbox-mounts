import sbox.surface.v1;

public struct ApexVaryings
{
	float4 Unused : COLOR0;
}

// Apex shades with albedo + specular colour + gloss (spec/gloss workflow); the engine wants metalness + roughness, so metals (a bright specular colour on a dark albedo) are solved for here
float SolveMetallic( float diffuse, float specular, float oneMinusSpecularStrength )
{
	const float a = 0.04;
	if ( specular < a ) return 0;
	float b = diffuse * oneMinusSpecularStrength / (1 - a) + specular - 2 * a;
	float c = a - specular;
	float d = max( b * b - 4 * a * c, 0 );
	return saturate( (-b + sqrt( d )) / (2 * a) );
}

public struct Standard : ISurface
{
	typealias Varyings = ApexVaryings;

	[Feature, AlphaTest] bool AlphaTest;
	[Feature, Blend( BlendMode.Alpha )] bool Translucent;

	[Srgb, TextureAttribute( "RepresentativeTexture" )] Texture2D Color;
	[Srgb] Texture2D Specular;
	[Srgb] Texture2D Emissive;
	Texture2D Normal;
	Texture2D Gloss;
	Texture2D Occlusion;
	bool UseSpecular;
	bool UseEmissive;
	bool UseNormal;
	bool UseGloss;
	bool UseOcclusion;
	bool FlipNormalY;
	float4 MainColor = 1;
	float Roughness = 0.6;
	float EmissiveScale = 2;

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float4 sampled = i.Sample( Color, i.Uv ) * MainColor;
		float3 diffuse = sampled.rgb * i.VertexTint.rgb;
		o.Albedo = diffuse;
		// the albedo's alpha is real opacity for the block formats that have one (hair, glass, eye shadow)
		o.Opacity = (AlphaTest || Translucent) ? sampled.a * i.VertexTint.a : 1;
		o.AlphaTestReference = 0.5;
		o.Metalness = 0;
		o.Roughness = Roughness;

		if ( UseGloss ) o.Roughness = max( 1 - i.Sample( Gloss, i.Uv ).r, 0.04 );

		if ( UseSpecular )
		{
			float3 spec = i.Sample( Specular, i.Uv ).rgb;
			float specMax = max( spec.r, max( spec.g, spec.b ) );
			float oneMinus = 1 - specMax;
			float diffBright = dot( diffuse, float3( 0.299, 0.587, 0.114 ) );
			float metal = SolveMetallic( diffBright, specMax, oneMinus );
			float3 fromDiffuse = diffuse * (oneMinus / (1 - 0.04)) / max( 1 - metal, 0.0001 );
			float3 fromSpec = spec - 0.04 * (1 - metal) / max( metal, 0.0001 );
			o.Albedo = saturate( lerp( fromDiffuse, fromSpec, metal * metal ) );
			o.Metalness = metal;
		}

		// tangent-space normal stored in the red and green channels (the third is rebuilt)
		if ( UseNormal )
		{
			float2 rg = i.Sample( Normal, i.Uv ).rg;
			if ( FlipNormalY ) rg.y = 1 - rg.y;
			o.Normal = i.ToWorld( ComputeNormalFromRGTexture( rg ) );
		}
		if ( UseOcclusion ) o.AmbientOcclusion = i.Sample( Occlusion, i.Uv ).r;
		if ( UseEmissive ) o.Emission = i.Sample( Emissive, i.Uv ).rgb * EmissiveScale;
	}
}

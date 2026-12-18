using System;
using Apex.Formats;

namespace Apex;

/// <summary>
/// The BSP world as models, the way the SourceEngine mount builds Source maps (Map.World.cs): per material one model whose single mesh holds the grid cells
/// as sub meshes, each cell an <see cref="AggregateRenderer"/> fragment (at most 512 per model) that the GPU culls and draws as one indirect draw. Materials
/// that blend (decals, glass) cannot be aggregates and go into one ordinary model. Collision is one mesh model per cell, from the BSP's own collision tree (<see cref="ApexBspCollision"/>); a map without one falls back to its render triangles.
/// </summary>
internal sealed class ApexMapWorld
{
	internal readonly record struct Aggregate( Model Model, List<AggregateFragmentInfo> Fragments );
	internal readonly record struct CellCollision( Model Model, string Name );

	public List<Aggregate> Aggregates { get; } = new();
	public Model Surfaces { get; private set; }
	public List<CellCollision> Collision { get; } = new();
	/// <summary>Every model made, kept alive so the saved scene finds them again by name.</summary>
	public List<Model> Models { get; } = new();

	/// <summary>Terrain is looked at close up: the world's own materials keep 2048 textures (props use <see cref="MaterialBuilder.DefaultMaxDimension"/>).</summary>
	const int WorldTextureSize = 2048;

	[ConVar( "apex_world_collision", ConVarFlags.None, Help = "Build collision for the BSP world when a map loads (needed to stand on it)" )]
	public static bool WorldCollision { get; set; } = true;

	static bool BlendsByName( string material ) => material.Contains( "decal" ) || material.Contains( "glass" ) || material.Contains( "/fx/" ) || material.Contains( "translucent" );

	internal static ApexMapWorld Build( ApexMount host, string mapName )
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var stats = new ApexBspWorld.Stats();
		var collisionStats = new ApexBspCollision.Stats();
		var result = new ApexMapWorld();
		ApexMapData.WithBsp( host, mapName, ( bsp, open ) =>
		{
			var groups = ApexBspWorld.Read( bsp, stats );
			double readSeconds = timer.Elapsed.TotalSeconds;
			var ownPak = host.Paks.Get( $"{mapName}.rpak" );
			var index = MaterialIndex( host, ownPak, mapName );

			int missing = 0, built = 0;
			var surfaceChunks = new List<(Material Material, List<ApexBspWorld.Group> Groups, bool Blend)>();
			// the game's collision tree, when the map has one; otherwise the render triangles stand in for it
			var tree = WorldCollision ? ApexBspCollision.Read( bsp, collisionStats ) : null;
			bool fromTree = tree is { Count: > 0 };
			var collision = new Dictionary<(int, int, int), (List<Vector3> Positions, List<int> Indices)>();
			foreach ( var byMaterial in groups.GroupBy( g => g.Material ) )
			{
				Material material = null;
				bool decal = false, blend = false;
				var uv = new float[] { 1, 0, 0, 1, 0, 0 };
				if ( index.TryGetValue( byMaterial.Key, out var candidates ) )
					foreach ( var (candidatePak, candidate) in candidates )
					{
						material = MaterialBuilder.Build( host.Paks, ownPak, candidate.Guid, open, byMaterial.Key, WorldTextureSize );
						if ( material is null ) continue;
						decal = MaterialBuilder.IsDecal( candidate.Guid );
						blend = MaterialBuilder.IsBlend( candidate.Guid );
						try { uv = MaterialAsset.Read( candidatePak, candidate ).UvTransform; } catch ( Exception ) { }
						break;
					}
				if ( material is null ) { missing++; continue; }
				built++;

				var chunks = byMaterial.Where( g => g.Indices.Count > 0 ).ToList();
				if ( chunks.Count == 0 ) continue;
				// terrain keeps world-space UVs (tens of thousands of units) that the matl's tiling brings to texture space; every other material's BSP UVs are already in texture space
				// (measured: rocks -7..1, decals 0..1, trims +-200), where applying the transform would zoom them
				float reach = 0;
				foreach ( var g in chunks ) foreach ( var value in g.Uvs ) reach = MathF.Max( reach, MathF.Abs( value ) );
				if ( reach > 1000 && (uv[0] != 1 || uv[3] != 1 || uv[4] != 0 || uv[5] != 0) ) foreach ( var g in chunks ) ApplyUv( g, uv );

				if ( WorldCollision && !fromTree && !decal )
					foreach ( var g in chunks )
					{
						if ( !collision.TryGetValue( (g.CellX, g.CellY, g.CellZ), out var cell ) ) collision[(g.CellX, g.CellY, g.CellZ)] = cell = (new List<Vector3>(), new List<int>());
						int start = cell.Positions.Count;
						for ( int v = 0; v < g.Positions.Count; v += 3 ) cell.Positions.Add( new Vector3( g.Positions[v], g.Positions[v + 1], g.Positions[v + 2] ) );
						for ( int i = 0; i + 2 < g.Indices.Count; i += 3 ) { cell.Indices.Add( start + g.Indices[i] ); cell.Indices.Add( start + g.Indices[i + 2] ); cell.Indices.Add( start + g.Indices[i + 1] ); }
					}

				if ( decal || BlendsByName( byMaterial.Key ) ) { surfaceChunks.Add( (material, chunks, blend) ); continue; }
				for ( int offset = 0; offset < chunks.Count; offset += AggregateRenderer.MaxFragments )
				{
					var batch = chunks.Skip( offset ).Take( AggregateRenderer.MaxFragments ).ToList();
					var (builder, bounds, fragments) = BuildMesh( material, batch, Model.Builder, blend );
					var model = Create( result, builder.WithViewBounds( bounds ), $"{mapName}/world/aggregate_{result.Aggregates.Count}.vmdl" );
					result.Aggregates.Add( new Aggregate( model, fragments ) );
				}
			}

			if ( surfaceChunks.Count > 0 )
			{
				var builder = Model.Builder;
				BBox? total = null;
				foreach ( var (material, chunks, surfaceBlend) in surfaceChunks )
				{
					var (_, bounds, _) = BuildMesh( material, chunks, builder, surfaceBlend );
					total = total?.AddBBox( bounds ) ?? bounds;
				}
				result.Surfaces = Create( result, builder.WithViewBounds( total.Value ), $"{mapName}/world/surfaces.vmdl" );
			}

			if ( fromTree )
			{
				foreach ( var (cell, data) in tree )
					if ( data.Indices.Count > 0 )
						result.Collision.Add( AddCollision( result, mapName, cell, ToVectors( data.Positions ), data.Indices ) );
			}
			else
			{
				foreach ( var (cell, data) in collision )
					if ( data.Indices.Count > 0 )
						result.Collision.Add( AddCollision( result, mapName, cell, data.Positions, data.Indices ) );
			}
			if ( fromTree ) Log.Info( $"Apex: {mapName} collision tree: {collisionStats.Nodes} nodes, {collisionStats.Triangles} triangles ({collisionStats.Excluded} of {collisionStats.Primitives} primitives not blocking, {collisionStats.BadVertex} with a bad vertex), {collisionStats.Props} static props and {collisionStats.Skipped} other references not part of the world" );

			Log.Info( $"Apex: {mapName} world: {stats.Triangles} triangles in {stats.Drawn} BSP meshes (read {readSeconds:0.0}s), {built} materials, {missing} without a material, {result.Aggregates.Count} aggregates, {result.Collision.Count} collision cells, {timer.Elapsed.TotalSeconds:0.0}s" );
			return 0;
		} );
		return result;
	}

	static CellCollision AddCollision( ApexMapWorld world, string mapName, (int X, int Y, int Z) cell, List<Vector3> positions, List<int> indices )
	{
		string name = $"collision_{cell.X}_{cell.Y}_{cell.Z}";
		return new CellCollision( Create( world, Model.Builder.AddCollisionMesh( positions, indices ), $"{mapName}/world/{name}.vmdl" ), name );
	}

	static List<Vector3> ToVectors( List<float> positions )
	{
		var result = new List<Vector3>( positions.Count / 3 );
		for ( int i = 0; i + 2 < positions.Count; i += 3 ) result.Add( new Vector3( positions[i], positions[i + 1], positions[i + 2] ) );
		return result;
	}

	/// <summary>The material's own UV transform (tiling), applied to the BSP's coordinates before tangents are made. Once per group.</summary>
	static void ApplyUv( ApexBspWorld.Group group, float[] t )
	{
		for ( int i = 0; i + 1 < group.Uvs.Count; i += 2 )
		{
			float u = group.Uvs[i], v = group.Uvs[i + 1];
			group.Uvs[i] = u * t[0] + v * t[2] + t[4];
			group.Uvs[i + 1] = u * t[1] + v * t[3] + t[5];
		}
	}

	static Model Create( ApexMapWorld world, ModelBuilder builder, string name )
	{
		var model = builder.WithName( $"apex/{name}" ).Create();
		if ( model is null || !model.IsValid || model.IsError ) throw new InvalidDataException( $"Apex: failed to build world model '{name}'." );
		world.Models.Add( model );
		return model;
	}

	/// <summary>One mesh for a material: every group is a sub mesh (so a fragment draws its own range). The mesh's own range is the first group.</summary>
	static (ModelBuilder Builder, BBox Bounds, List<AggregateFragmentInfo> Fragments) BuildMesh( Material material, List<ApexBspWorld.Group> chunks, ModelBuilder builder, bool blend )
	{
		int vertexCount = chunks.Sum( c => c.Positions.Count / 3 ), indexCount = chunks.Sum( c => c.Indices.Count );
		var vertices = new ApexVertex[vertexCount];
		var indices = new int[indexCount];
		var fragments = new List<AggregateFragmentInfo>( chunks.Count );
		BBox? bounds = null;
		int vertexOffset = 0, indexOffset = 0;
		foreach ( var chunk in chunks )
		{
			int count = chunk.Positions.Count / 3;
			var tangents = ApexBspWorld.ComputeTangents( chunk.Positions, chunk.Uvs, chunk.Normals, chunk.Indices );
			Vector3 min = default, max = default;
			for ( int v = 0; v < count; v++ )
			{
				var p = new Vector3( chunk.Positions[v * 3], chunk.Positions[v * 3 + 1], chunk.Positions[v * 3 + 2] );
				var n = new Vector3( chunk.Normals[v * 3], chunk.Normals[v * 3 + 1], chunk.Normals[v * 3 + 2] );
				var tan = new Vector4( tangents[v * 4], tangents[v * 4 + 1], tangents[v * 4 + 2], tangents[v * 4 + 3] );
				vertices[vertexOffset + v] = new ApexVertex( p, n, tan, new Vector2( chunk.Uvs[v * 2], chunk.Uvs[v * 2 + 1] ) );
				// a blend material mixes its two layers by the vertex alpha: white tint, the BSP's alpha as the weight
				if ( blend ) vertices[vertexOffset + v].Color = new Color32( 255, 255, 255, chunk.Colors[v * 4 + 3] );
				if ( v == 0 ) { min = p; max = p; } else { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
			}
			// the stored triangles wind the other way round from the engine (the normals agree with the reversed order): swap the last two corners
			for ( int i = 0; i + 2 < chunk.Indices.Count; i += 3 )
			{
				indices[indexOffset + i] = chunk.Indices[i];
				indices[indexOffset + i + 1] = chunk.Indices[i + 2];
				indices[indexOffset + i + 2] = chunk.Indices[i + 1];
			}
			var box = new BBox( min, max );
			bounds = bounds?.AddBBox( box ) ?? box;
			fragments.Add( new AggregateFragmentInfo( box ) );
			vertexOffset += count;
			indexOffset += chunk.Indices.Count;
		}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Length, vertices );
		mesh.CreateIndexBuffer( indices.Length, indices );
		mesh.Bounds = bounds.Value;
		mesh.SetVertexRange( 0, chunks[0].Positions.Count / 3 );
		mesh.SetIndexRange( 0, chunks[0].Indices.Count );
		vertexOffset = chunks[0].Positions.Count / 3;
		indexOffset = chunks[0].Indices.Count;
		for ( int i = 1; i < chunks.Count; i++ )
		{
			mesh.AddSubMesh( material, indexOffset, chunks[i].Indices.Count, vertexOffset, chunks[i].Positions.Count / 3 );
			vertexOffset += chunks[i].Positions.Count / 3;
			indexOffset += chunks[i].Indices.Count;
		}
		builder.AddMesh( mesh );
		return (builder, bounds.Value, fragments);
	}

	/// <summary>Material names (lower case, forward slashes) to the guids of the matl assets that carry them: the map's own pak, then the shared ones.</summary>
	static Dictionary<string, List<(RPakFile Pak, RPakAsset Asset)>> MaterialIndex( ApexMount host, RPakFile ownPak, string mapName )
	{
		var index = new Dictionary<string, List<(RPakFile, RPakAsset)>>();
		void Add( RPakFile pak )
		{
			if ( pak is null ) return;
			foreach ( var asset in pak.Assets )
			{
				if ( asset.Type != "matl" ) continue;
				string name;
				try { name = MaterialAsset.Read( pak, asset ).Name; } catch ( Exception ) { continue; }
				if ( string.IsNullOrEmpty( name ) ) continue;
				name = name.Replace( '\\', '/' ).ToLowerInvariant();
				if ( !index.TryGetValue( name, out var list ) ) index[name] = list = new List<(RPakFile, RPakAsset)>();
				list.Add( (pak, asset) );
			}
		}
		Add( ownPak );
		Add( host.Paks.Pin( "common_mp.rpak" ) );
		Add( host.Paks.Pin( "common.rpak" ) );
		return index;
	}
}

using System;

namespace Apex;

/// <summary>
/// Draws the map's static props the engine's way for many placements: one <see cref="SceneModelInstances"/> per distinct model (the clutter system does
/// the same per chunk and model). The GPU culls every instance, picks its LOD and multi-draws them, so District's 437 752 props are ~2 100 scene objects
/// instead of as many GameObjects: the profile of the one-GameObject-per-prop scene showed ~45 ms a frame in a hook that scales with the object count,
/// on a GPU that only needed 9 ms. SceneModelInstances only draws opaque, skeleton-less models, so a model with a blended material falls back to
/// ordinary static GameObjects.
/// </summary>
public sealed class ApexMapInstances : Component
{
	[Property] public string MapName { get; set; }

	[ConVar( "apex_prop_collision", ConVarFlags.None, Help = "Give the map's static props mesh collision (their own coarsest triangles) when it loads" )]
	public static bool PropCollision { get; set; } = true;

	readonly List<SceneModelInstances> batches = new();
	readonly List<Model> collisionModels = new();
	readonly List<(string Model, Vector3 Origin, Rotation Rotation, float Scale, float Size)> solids = new();
	GameObject collisionRoot;
	GameObject fallback;

	protected override void OnEnabled()
	{
		var host = ApexMount.Instance;
		var data = host?.GetMapData( MapName );
		if ( data is null ) return;

		var byModel = new List<int>[data.ModelPaths.Length];
		for ( int i = 0; i < data.Count; i++ ) ( byModel[data.Models[i]] ??= new List<int>() ).Add( i );

		int instanced = 0, ordinary = 0, models = 0;
		for ( int index = 0; index < byModel.Length; index++ )
		{
			var props = byModel[index];
			if ( props is null ) continue;
			var model = Model.Load( $"mount://apex/{host.MapModelPath( MapName, data.ModelPaths[index] )}.vmdl" );
			if ( model is not { IsValid: true, IsError: false } ) continue;
			models++;

			// the model's own collision (what the game gives it, if anything) at each placement, baked into the cell collision meshes below
			if ( PropCollision && host.CollisionGeometry.ContainsKey( model.Name ) )
			{
				var box = model.Bounds;
				float longest = MathF.Max( box.Size.x, MathF.Max( box.Size.y, box.Size.z ) );
				foreach ( int i in props )
					solids.Add( (model.Name, data.Origins[i], data.Rotations[i], data.Scales[i], longest * data.Scales[i]) );
			}

			if ( CanInstance( model ) )
			{
				var transforms = new Transform[props.Count];
				for ( int k = 0; k < transforms.Length; k++ )
				{
					int i = props[k];
					transforms[k] = new Transform( data.Origins[i], data.Rotations[i], data.Scales[i] );
				}
				var batch = new SceneModelInstances( Scene.SceneWorld, model );
				batch.SetInstances( transforms );
				batches.Add( batch );
				instanced += props.Count;
			}
			else
			{
				fallback ??= new GameObject( true, "static_props" ) { Parent = GameObject, IsStatic = true };
				foreach ( int i in props )
				{
					var go = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( data.ModelPaths[index] ) )
					{
						Parent = fallback,
						IsStatic = true,
						WorldPosition = data.Origins[i],
						WorldRotation = data.Rotations[i],
						WorldScale = data.Scales[i]
					};
					go.AddComponent<ModelRenderer>().Model = model;
				}
				ordinary += props.Count;
			}
		}
		Log.Info( $"Apex: {MapName}: {instanced} props as {batches.Count} instanced objects, {ordinary} props as GameObjects, {models} models" );
		if ( PropCollision ) BuildCollision( data, host );
	}

	/// <summary>SceneModelInstances draws opaque models only: one whose material blends would draw nothing.</summary>
	static bool CanInstance( Model model )
	{
		try
		{
			foreach ( var mesh in model.MeshInfo.Meshes )
				foreach ( var draw in mesh.DrawCalls )
					if ( draw.AlphaBlended ) return false;
			return true;
		}
		catch { return false; }
	}

	/// <summary>Most triangles baked into prop collision; the biggest placements are kept first. Measured, not guessed: the log line says how many were kept.</summary>
	[ConVar( "apex_prop_collision_triangles", ConVarFlags.None, Help = "Most triangles baked into the map's prop collision (the biggest props are kept first)" )]
	public static int MaxTriangles { get; set; } = 3_000_000;

	/// <summary>One collision mesh model per grid cell, made of the props' own coarsest triangles: the same kind of model the BSP world uses, which the engine takes fine in these numbers.</summary>
	void BuildCollision( ApexMapData data, ApexMount host )
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		int total = solids.Count;
		var cells = new Dictionary<(int X, int Y), (List<Vector3> Positions, List<int> Indices)>();
		long triangles = 0, skipped = 0;
		foreach ( var (modelName, origin, rotation, scale, _) in solids.OrderByDescending( s => s.Size ) )
		{
			if ( !host.CollisionGeometry.TryGetValue( modelName, out var geometry ) ) continue;
			long count = geometry.Indices.Length / 3;
			if ( triangles + count > MaxTriangles ) { skipped++; continue; }
			triangles += count;
			var key = ApexMapData.CellOf( origin );
			if ( !cells.TryGetValue( key, out var cell ) ) cells[key] = cell = (new List<Vector3>(), new List<int>());
			int start = cell.Positions.Count;
			foreach ( var p in geometry.Positions ) cell.Positions.Add( origin + rotation * (p * scale) );
			foreach ( int index in geometry.Indices ) cell.Indices.Add( start + index );
		}
		collisionRoot = new GameObject( true, "prop_collision" ) { Parent = GameObject, IsStatic = true };
		foreach ( var (key, cell) in cells )
		{
			var model = Model.Builder.WithName( $"apex/{MapName}/props/collision_{key.X}_{key.Y}.vmdl" ).AddCollisionMesh( cell.Positions, cell.Indices ).Create();
			if ( model is null || !model.IsValid || model.IsError ) continue;
			collisionModels.Add( model );
			var go = new GameObject( true, $"collision_{key.X}_{key.Y}" ) { Parent = collisionRoot, IsStatic = true };
			go.AddComponent<ModelCollider>().Model = model;
		}
		solids.Clear();
		Log.Info( $"Apex: {MapName}: {total - skipped} of {total} solid props got mesh collision ({triangles} triangles) in {cells.Count} cells, {skipped} over the {MaxTriangles} triangle budget ({timer.Elapsed.TotalSeconds:0.0}s)" );
	}

	static readonly (int, int, int)[] Faces =
	{
		(0, 2, 1), (1, 2, 3), (4, 5, 6), (5, 7, 6), (0, 1, 4), (1, 5, 4), (2, 6, 3), (3, 6, 7), (0, 4, 2), (2, 4, 6), (1, 3, 5), (3, 7, 5)
	};


	protected override void OnDisabled()
	{
		collisionRoot?.Destroy();
		collisionRoot = null;
		collisionModels.Clear();
		solids.Clear();
		foreach ( var batch in batches ) batch.Delete();
		batches.Clear();
		fallback?.Destroy();
		fallback = null;
	}
}

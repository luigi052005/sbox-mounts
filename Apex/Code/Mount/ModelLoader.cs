using System;
using Apex.Formats;

namespace Apex;

/// <summary>Loads every model of one .rpak and converts them to a single s&amp;box model.</summary>
/// <summary>Loads the models of one pak (charms, legend skins), or, with a guid, one model out of a big shared pak (weapons in common.rpak).</summary>
sealed class ModelLoader( string pakPath, ulong guid = 0 ) : ResourceLoader<ApexMount>
{
	protected override object Load()
	{
		// loaders can run on worker threads, where an escaping exception ends the game: report and fall back to "no model"
		try { return LoadCore(); }
		catch ( Exception e ) { Log.Warning( $"Apex: {Path} failed to load: {e}" ); return null; }
	}

	static bool SafeIsViewModel( RPakFile pak, in RPakAsset asset )
	{
		try { return ModelAsset.Read( pak, asset ).IsViewModel( pak ); }
		catch ( Exception ) { return false; }
	}

	/// <summary>
	/// Longest side in the game's units (inches) a model may have to be offered in the spawn list: about 500 m. Bigger ones (vistas, stadium screens) still load,
	/// which maps need, but the sandbox gives every model without physics a box collider and rigid body of its size, which stalls the physics engine.
	/// </summary>
	internal const float MaxModelSize = 20000f;

	object LoadCore()
	{
		bool single = guid != 0;
		var timer = System.Diagnostics.Stopwatch.StartNew();
		long tPak = 0, tMeshes = 0, tMaterials = 0;
		RPakFile pak;
		var pakName = System.IO.Path.GetFileName( pakPath );
		if ( single ) pak = ApexMount.IsPinnedPak( pakName ) ? Host.Paks.Pin( pakName ) : Host.Paks.Get( pakName );
		else
		{
			try { pak = Host.OpenPak( System.IO.Path.GetFileName( pakPath ) ); }
			catch ( NotSupportedException ) { return null; }
		}
		tPak = timer.ElapsedMilliseconds;
		if ( pak is null ) return null; // patch paks: the edit stream is not decoded, the base pak is used instead
		var opened = new Dictionary<string, StreamRandomAccess>();
		var starpaks = new Dictionary<string, StarpakFile>();

		StarpakFile Open( string reference )
		{
			if ( starpaks.TryGetValue( reference, out var cached ) ) return cached;
			var access = Host.OpenRandomAccess( reference.Replace( '\\', '/' ) );
			StarpakFile result = null;
			if ( access is not null )
			{
				opened[reference] = access;
				result = new StarpakFile( access );
			}
			starpaks[reference] = result;
			return result;
		}

		try
		{
			// a skin pak holds several models (body, head, ...): all of them go into one model
			var allMeshes = new List<ModelMesh>();
			var allMaterials = new List<Material>();
			List<ModelMesh>[] lodSets = null;
			// the skeleton of the one model that contributes meshes (several models would have different skeletons and bone ids: then the result stays static)
			ApexSkeleton skeleton = null;
			ModelAsset skeletonModel = null, lastModel = null;
			int skeletons = 0;
			// a skin pak holds the world model and the first-person viewmodel (its own arms): only the world model is shown, unless it is all there is
			bool anyWorld = !single && pak.Assets.Any( a => a.Type == "mdl_" && !SafeIsViewModel( pak, a ) );
			foreach ( var asset in pak.Assets )
			{
				if ( asset.Type != "mdl_" || (single && asset.Guid != guid) ) continue;
				if ( anyWorld && SafeIsViewModel( pak, asset ) ) continue;
				ModelMesh[] meshes;
				long t0 = timer.ElapsedMilliseconds;
				var meshAsset = ModelAsset.Read( pak, asset );
				try { meshes = meshAsset.LoadMeshes( pak, Open ); }
				catch ( InvalidOperationException ) { continue; }
				catch ( NotSupportedException ) { continue; }
				catch ( Exception e ) { Log.Warning( $"Apex: {Path} model failed: {e.Message}" ); continue; }
				tMeshes += timer.ElapsedMilliseconds - t0;
				if ( meshes is null || meshes.Length == 0 ) continue;
				long t1 = timer.ElapsedMilliseconds;
				// the studio blob lists the model's materials and, per mesh, which of them it uses
				var model = ModelAsset.Read( pak, asset );
				var modelSkeleton = model.ReadSkeleton( pak );
				int firstMesh = allMeshes.Count;
				// lower levels of detail are only kept for a model on its own (a skin pak merges several models into one)
				var lodLists = single && meshAsset.Lods.Count > 0 ? lodSets ??= new List<ModelMesh>[meshAsset.Lods.Count].Select( _ => new List<ModelMesh>() ).ToArray() : null;
				var table = model.FindMaterialTable( pak );
				var perMesh = model.FindMeshMaterials( pak, meshes.Length );
				for ( int m = 0; m < meshes.Length; m++ )
				{
					if ( meshes[m].VertexCount == 0 ) continue; // an empty slot
					int slot = perMesh is not null ? perMesh[m] : Math.Min( m, table.Length - 1 );
					Material material = null;
					if ( slot >= 0 && slot < table.Length )
						material = MaterialBuilder.Build( Host.Paks, pak, table[slot], Open, $"{Path}/{table[slot]:x}" );
					if ( slot >= 0 && slot < table.Length && MaterialBuilder.IsHidden( table[slot] ) ) continue;
					if ( slot >= 0 && slot < table.Length && MaterialBuilder.IsDecal( table[slot] ) ) meshes[m].Decal = true;


					allMeshes.Add( meshes[m] );
					allMaterials.Add( material );
					if ( lodLists is not null )
						for ( int level = 0; level < lodLists.Length; level++ )
						{
							var lodMesh = meshAsset.Lods[level].Length == meshes.Length ? meshAsset.Lods[level][m] : null;
							if ( lodMesh is { VertexCount: > 0 } )
							{
								lodMesh.Decal = meshes[m].Decal;

								if ( modelSkeleton?.Remap is not null ) lodMesh.BuildSkin( modelSkeleton.Remap, modelSkeleton.BoneCount );
							}
							lodLists[level].Add( lodMesh );
						}
					if ( modelSkeleton?.Remap is not null ) meshes[m].BuildSkin( modelSkeleton.Remap, modelSkeleton.BoneCount );
				}
				tMaterials += timer.ElapsedMilliseconds - t1;
				if ( allMeshes.Count > firstMesh ) { skeleton = modelSkeleton; skeletonModel = model; lastModel = model; skeletons++; }
			}
			if ( allMeshes.Count > 0 )
			{
				var skinned = !single && skeletons == 1 && allMeshes.Any( m => m.BoneIds is not null ) ? skeleton : null;
				var (attachments, hitboxes) = skinned is not null ? skeletonModel.ReadGameplayData( pak, skinned.BoneCount ) : (null, null);
				long t2 = timer.ElapsedMilliseconds;
				var built = ModelConverter.Build( Path, allMeshes.ToArray(), allMaterials.ToArray(), skinned, attachments, hitboxes, lastModel?.ReadSurfaceProp( pak ), lodSets?.Select( list => list.ToArray() ).ToArray(), single ? lastModel?.ReadLodDistances( pak ) : null );
				// a rigid model's own collision block replaces the coarsest render triangles as its physics (props are placed with it)
				if ( skinned is null && skeletons == 1 && lastModel?.ReadCollision( pak ) is { } collision )
				{
					var positions = new Vector3[collision.Positions.Length / 3];
					for ( int i = 0; i < positions.Length; i++ ) positions[i] = new Vector3( collision.Positions[i * 3], collision.Positions[i * 3 + 1], collision.Positions[i * 3 + 2] );
					Host.CollisionGeometry[Path] = (positions, collision.Indices);
				}
				Log.Trace( $"Apex: loaded {Path} in {timer.ElapsedMilliseconds} ms (pak {tPak}, meshes {tMeshes}, materials {tMaterials}, build {timer.ElapsedMilliseconds - t2})" );
				return built;
			}
		}
		finally
		{
			foreach ( var access in opened.Values ) access.Dispose();
			if ( !single ) pak.Dispose();
		}

		return null;
	}
}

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
		RPakFile pak;
		var pakName = System.IO.Path.GetFileName( pakPath );
		if ( single ) pak = ApexMount.IsPinnedPak( pakName ) ? Host.Paks.Pin( pakName ) : Host.Paks.Get( pakName );
		else
		{
			try { pak = Host.OpenPak( System.IO.Path.GetFileName( pakPath ) ); }
			catch ( NotSupportedException ) { return null; }
		}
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
				try { meshes = ModelAsset.Read( pak, asset ).LoadMeshes( pak, Open ); }
				catch ( InvalidOperationException ) { continue; }
				catch ( NotSupportedException ) { continue; }
				catch ( Exception e ) { Log.Warning( $"Apex: {Path} model failed: {e.Message}" ); continue; }
				if ( meshes is null || meshes.Length == 0 ) continue;
				// the studio blob lists the model's materials and, per mesh, which of them it uses
				var model = ModelAsset.Read( pak, asset );
				var modelSkeleton = model.ReadSkeleton( pak );
				int firstMesh = allMeshes.Count;
				var table = model.FindMaterialTable( pak );
				var perMesh = model.FindMeshMaterials( pak, meshes.Length );
				for ( int m = 0; m < meshes.Length; m++ )
				{
					int slot = perMesh is not null ? perMesh[m] : Math.Min( m, table.Length - 1 );
					Material material = null;
					if ( slot >= 0 && slot < table.Length )
						material = MaterialBuilder.Build( Host.Paks, pak, table[slot], Open, $"{Path}/{table[slot]:x}" );
					if ( slot >= 0 && slot < table.Length && MaterialBuilder.IsHidden( table[slot] ) ) continue;
					allMeshes.Add( meshes[m] );
					allMaterials.Add( material );
					if ( modelSkeleton?.Remap is not null ) meshes[m].BuildSkin( modelSkeleton.Remap, modelSkeleton.BoneCount );
				}
				if ( allMeshes.Count > firstMesh ) { skeleton = modelSkeleton; skeletonModel = model; lastModel = model; skeletons++; }
			}
			if ( allMeshes.Count > 0 )
			{
				var skinned = !single && skeletons == 1 && allMeshes.Any( m => m.BoneIds is not null ) ? skeleton : null;
				var (attachments, hitboxes) = skinned is not null ? skeletonModel.ReadGameplayData( pak, skinned.BoneCount ) : (null, null);
				return ModelConverter.Build( Path, allMeshes.ToArray(), allMaterials.ToArray(), skinned, attachments, hitboxes, lastModel?.ReadSurfaceProp( pak ) );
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

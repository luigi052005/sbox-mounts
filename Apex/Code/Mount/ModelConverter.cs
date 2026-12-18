using System;
using System.Runtime.InteropServices;
using Apex.Formats;

namespace Apex;

/// <summary>
/// The vertex layout of converted Apex meshes. Surface shaders read the vertex colour as a tint and the tangent for normal maps, so both have to be
/// present (a missing colour stream reads as garbage and makes the model glow); same layout as the Unity mount.
/// </summary>
[StructLayout( LayoutKind.Sequential )]
public struct ApexVertex( Vector3 position, Vector3 normal, Vector4 tangent, Vector2 texcoord )
{
	[VertexLayout.Position]
	public Vector3 Position = position;

	[VertexLayout.Normal]
	public Vector3 Normal = normal;

	[VertexLayout.Tangent]
	public Vector4 Tangent = tangent;

	[VertexLayout.TexCoord]
	public Vector2 Texcoord = texcoord;

	[VertexLayout.Color]
	public Color32 Color = new Color32( 255, 255, 255, 255 );
}

/// <summary>The same layout plus up to four bone influences per vertex, used when the model has a skeleton.</summary>
[StructLayout( LayoutKind.Sequential )]
public struct ApexSkinnedVertex( Vector3 position, Vector3 normal, Vector4 tangent, Vector2 texcoord, Color32 blendIndices, Color32 blendWeights )
{
	[VertexLayout.Position]
	public Vector3 Position = position;

	[VertexLayout.Normal]
	public Vector3 Normal = normal;

	[VertexLayout.Tangent]
	public Vector4 Tangent = tangent;

	[VertexLayout.TexCoord]
	public Vector2 Texcoord = texcoord;

	[VertexLayout.Color]
	public Color32 Color = new Color32( 255, 255, 255, 255 );

	[VertexLayout.BlendIndices]
	public Color32 BlendIndices = blendIndices;

	[VertexLayout.BlendWeight]
	public Color32 BlendWeights = blendWeights;
}

/// <summary>Converts decoded Apex meshes into an s&amp;box <see cref="Model"/>.</summary>
static class ModelConverter
{
	/// <summary>Reads the finished model back and logs how its skeleton and physics parts differ from what was asked for.</summary>
	static void Diagnose( Model model, ApexSkeleton sk, string name )
	{
		int n = sk.BoneCount;
		var want = new Transform[n];
		for ( int i = 0; i < n; i++ )
			want[i] = new Transform( new Vector3( sk.WorldPositions[i * 3], sk.WorldPositions[i * 3 + 1], sk.WorldPositions[i * 3 + 2] ), new Rotation( sk.WorldRotations[i * 4], sk.WorldRotations[i * 4 + 1], sk.WorldRotations[i * 4 + 2], sk.WorldRotations[i * 4 + 3] ) );
		var bones = model.Bones.AllBones;
		var got = new Transform[bones.Count];
		float maxPos = 0, maxLocal = 0; int worst = -1, misnamed = 0;
		for ( int i = 0; i < bones.Count; i++ )
		{
			var b = bones[i];
			got[i] = b.LocalTransform; // model space, as SourceEngine reads it back
			if ( i < n )
			{
				if ( b.Name != BoneName( sk, i ) ) misnamed++;
				float e = got[i].Position.Distance( want[i].Position );
				if ( e > maxPos ) { maxPos = e; worst = i; }
			}
		}
		Log.Trace( $"Apex: {name} bones {bones.Count}/{n}, renamed/reordered {misnamed}, world position error max {maxPos:F3} (bone {worst}), local position error max {maxLocal:F3}" );
		foreach ( var i in new[] { 4, 5, 20 } )
			if ( i < bones.Count ) Log.Trace( $"Apex:   bone {i} {bones[i].Name} wants {want[i].Position} {want[i].Rotation.Angles()} got {got[i].Position} {got[i].Rotation.Angles()}" );
		var parts = model.Physics?.Parts;
		if ( parts is null ) { Log.Trace( $"Apex: {name} has no physics parts" ); return; }
		float partErr = 0;
		foreach ( var part in parts )
		{
			int bi = bones.ToList().FindIndex( x => x.Name == part.BoneName );
			if ( bi >= 0 ) partErr = MathF.Max( partErr, part.Transform.Position.Distance( want[bi].Position ) );
		}
		Log.Trace( $"Apex: {name} physics parts {parts.Count}, part-to-bone position error max {partErr:F3}" );
		float pivot = 0, rotErr = 0; int k = 0;
		foreach ( var joint in model.Physics.Joints )
		{
			var a = parts[joint.Body1].Transform.ToWorld( joint.Frame1 );
			var b = parts[joint.Body2].Transform.ToWorld( joint.Frame2 );
			float pe = a.Position.Distance( b.Position );
			float re = MathF.Abs( Vector3.Dot( a.Rotation.Forward, b.Rotation.Forward ) - 1 ) + MathF.Abs( Vector3.Dot( a.Rotation.Up, b.Rotation.Up ) - 1 );
			pivot = MathF.Max( pivot, pe ); rotErr = MathF.Max( rotErr, re );
			if ( k++ < 4 ) Log.Trace( $"Apex:   joint {joint.Type} {parts[joint.Body1].BoneName}->{parts[joint.Body2].BoneName} pivot gap {pe:F3} swing {joint.EnableSwingLimit} twist {joint.EnableTwistLimit} collide {joint.EnableCollision}" );
		}
		Log.Trace( $"Apex: {name} joints {model.Physics.Joints.Count}, max pivot gap {pivot:F3}, max frame rotation mismatch {rotErr:F3}" );
	}

	/// <summary>Studio axes (Y up) to the model's (x forward): the same cyclic permutation the bones use.</summary>
	static Vector3 ToModel( float x, float y, float z ) => new( z, x, y );

	static void AddAttachments( ModelBuilder builder, ApexSkeleton skeleton, ModelAsset.ApexAttachment[] attachments )
	{
		if ( attachments is null ) return;
		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var attachment in attachments )
		{
			if ( attachment.Bone < 0 || attachment.Bone >= skeleton.BoneCount || !used.Add( attachment.Name ) ) continue;
			// like the Source mount: forward and up come from the matrix columns, here after the permutation
			var forward = ToModel( attachment.Axes[0], attachment.Axes[1], attachment.Axes[2] );
			var up = ToModel( attachment.Axes[6], attachment.Axes[7], attachment.Axes[8] );
			var rotation = Vector3.Cross( forward, up ).LengthSquared >= 1e-12f ? Rotation.LookAt( forward, up ) : Rotation.Identity;
			builder.AddAttachment( attachment.Name, ToModel( attachment.Position[0], attachment.Position[1], attachment.Position[2] ), rotation, BoneName( skeleton, attachment.Bone ) );
		}
	}

	static void AddHitboxes( ModelBuilder builder, ApexSkeleton skeleton, ModelAsset.ApexHitbox[] hitboxes, string surface )
	{
		if ( hitboxes is not { Length: > 0 } ) return;
		var set = builder.AddHitboxSet( "default" );
		for ( int i = 0; i < hitboxes.Length; i++ )
		{
			var box = hitboxes[i];
			if ( box.Bone >= skeleton.BoneCount ) continue;
			var min = ToModel( box.Min[0], box.Min[1], box.Min[2] );
			var max = ToModel( box.Max[0], box.Max[1], box.Max[2] );
			var target = set.AddBox( $"hitbox_{i}", BoneName( skeleton, box.Bone ), new BBox( min, max ) );
			target.WithSurface( surface ).AddTag( $"hitgroup_{box.Group}" );
			var tag = box.Group switch { 0 => "generic", 1 => "head", 2 => "chest", 3 => "stomach", 4 => "left_arm", 5 => "right_arm", 6 => "left_leg", 7 => "right_leg", 10 => "gear", _ => null };
			if ( tag != null ) target.AddTag( tag );
		}
	}

	static string BoneName( ApexSkeleton skeleton, int i ) => skeleton.Names is { } names ? names[i] : $"bone_{i}";

	/// <summary>The engine's own physics surface that stands in for an Apex surface property (Apex has no surface table of its own that is decoded).</summary>
	public static string SurfaceName( string property ) => property?.ToLowerInvariant() switch
	{
		"flesh" => "flesh",
		"grenade" => "grenade",
		"wood" => "wood",
		"glass" => "glass",
		"rubber" => "rubber",
		"plastic" => "plastic",
		string s when s.StartsWith( "metal" ) || s is "weapon" or "ammo_box" || s.StartsWith( "shellcasing" ) => "metal",
		_ => "default"
	};

	/// <summary>
	/// The engine picks a level of detail by a metric, 50 over the pixel width of a one unit wide object, which depends on the view. The game's
	/// distances (in metres) are converted for a 1920 pixel wide view with a 90 degree field of view; the engine's own level scale adjusts from there.
	/// The engine measures to an object's centre, so the model's bounding sphere radius is added: standing at the wall of a huge model is not far from it.
	/// </summary>
	static float LodMetric( float metres, float radius ) => 100f * MathF.Tan( MathF.PI / 4f ) * (metres * 39.3701f + radius) / 1920f;

	public static Model Build( string name, ModelMesh[] meshes, Material[] materials = null, ApexSkeleton skeleton = null, ModelAsset.ApexAttachment[] attachments = null, ModelAsset.ApexHitbox[] hitboxes = null, string surfaceProperty = null, ModelMesh[][] lods = null, float[] lodDistances = null )
	{
		var surface = SurfaceName( surfaceProperty );
		var builder = Model.Builder.WithName( name ).WithSurface( surface );
		BBox? total = null;

		var driver = skeleton is not null ? Ragdoll.Drivers( skeleton ) : null;
		// one set of meshes per level of detail; the slots of the lower levels line up with the slots of LOD 0 (same materials), an empty one means the mesh is not drawn
		void AddSet( ModelMesh[] set, int lod )
		{
		for ( int m = 0; m < set.Length; m++ )
		{
			var source = set[m];
			if ( source is null || source.VertexCount == 0 ) continue;
			if ( driver is not null && source.BoneIds is not null ) source.RemapBones( driver );
			var normals = source.ComputeNormals();
			var tangents = source.ComputeTangents( normals );
			var vertices = new List<ApexVertex>( source.VertexCount );
			var skinned = skeleton is not null ? new List<ApexSkinnedVertex>( source.VertexCount ) : null;
			bool hasBones = skeleton is not null && source.BoneIds is not null;
			for ( int i = 0; i < source.VertexCount; i++ )
			{
				var p = new Vector3( source.Positions[i * 3], source.Positions[i * 3 + 1], source.Positions[i * 3 + 2] );
				var n = new Vector3( normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2] );
				// a decal lies exactly on its surface and would z fight with it (the game biases its depth): lift it off along its normals
				if ( source.Decal ) p += n * 0.12f;
				var tan = new Vector4( tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2], tangents[i * 4 + 3] );
				var uv = new Vector2( source.Uvs[i * 2], source.Uvs[i * 2 + 1] );
				vertices.Add( new ApexVertex( p, n, tan, uv ) );
				if ( skinned is null ) continue;
				// meshes without blend data are rigid: all weight on the root bone
				var ids = hasBones ? new Color32( source.BoneIds[i * 4], source.BoneIds[i * 4 + 1], source.BoneIds[i * 4 + 2], source.BoneIds[i * 4 + 3] ) : new Color32( 0, 0, 0, 0 );
				var weights = hasBones ? new Color32( source.BoneWeights[i * 4], source.BoneWeights[i * 4 + 1], source.BoneWeights[i * 4 + 2], source.BoneWeights[i * 4 + 3] ) : new Color32( 255, 0, 0, 0 );
				skinned.Add( new ApexSkinnedVertex( p, n, tan, uv, ids, weights ) );
			}

			// Apex stores clockwise triangles (negative signed volume on every mesh) and the engine culls the clockwise side, so the
			// order is reversed; the normals were computed from the original order and already point outward.
			var indices = new List<int>( source.Indices.Length );
			for ( int i = 0; i + 2 < source.Indices.Length; i += 3 )
			{
				indices.Add( source.Indices[i] );
				indices.Add( source.Indices[i + 2] );
				indices.Add( source.Indices[i + 1] );
			}

			// a mesh without a resolved material gets a flat grey one
			var material = materials is { Length: > 0 } && materials[m] is { } found
				? found : Material.Create( $"{name}/mesh{m}.vmat", "simple_color" );
			var mesh = new Mesh( material );
			if ( skinned is not null ) mesh.CreateVertexBuffer( skinned.Count, skinned );
			else mesh.CreateVertexBuffer( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			var bounds = BBox.FromPoints( vertices.Select( v => v.Position ) );
			mesh.Bounds = bounds;
			if ( lod == 0 ) total = total is { } t ? t.AddBBox( bounds ) : bounds;
			builder.AddMesh( mesh, lod );
		}
		}

		AddSet( meshes, 0 );
		if ( total is { } lodBounds )
		{
			float radius = lodBounds.Size.Length * 0.5f;
			int lodCount = lods?.Length ?? 0;
			for ( int l = 0; l < lodCount && l + 1 < 8; l++ )
			{
				// a level the game gives no distance (a table that is missing or short) takes over right after the one before it
				float metres = lodDistances is not null && lodDistances[l + 1] > 0 ? lodDistances[l + 1] : (l > 0 && lodDistances is not null ? lodDistances[l] : 0f);
				builder.WithLodDistance( l + 1, LodMetric( metres, radius ) );
				AddSet( lods[l], l + 1 );
			}

			// the entry after the last level is where the model is no longer drawn (grass, small clutter): a level without triangles
			int vanish = lodCount + 1;
			if ( lodDistances is not null && vanish < 8 && lodDistances[vanish] > 0 && meshes.Length > 0 )
			{
				builder.WithLodDistance( vanish, LodMetric( lodDistances[vanish], radius ) );
				var empty = new Mesh( Material.Create( $"{name}/vanished.vmat", "simple_color" ) );
				empty.CreateVertexBuffer( 3, new List<Vertex> { new( Vector3.Zero, Vector3.Up, Vector3.Forward, Vector4.Zero ), new( Vector3.Zero, Vector3.Up, Vector3.Forward, Vector4.Zero ), new( Vector3.Zero, Vector3.Up, Vector3.Forward, Vector4.Zero ) } );
				empty.CreateIndexBuffer( 3, new List<int> { 0, 1, 2 } );
				empty.Bounds = BBox.FromPositionAndSize( Vector3.Zero, 1f );
				builder.AddMesh( empty, vanish );
			}
		}

		if ( skeleton is not null )
		{
			// bone names only have to be unique; the converter keeps the studio's bone indices so vertex ids stay valid
			var bones = new ModelBuilder.Bone[skeleton.BoneCount];
			for ( int i = 0; i < bones.Length; i++ )
			{
				int p = skeleton.Parents[i];
				// like the other mounts: for a model that has meshes the engine takes bone transforms in model space, not relative to the parent
				var position = new Vector3( skeleton.WorldPositions[i * 3], skeleton.WorldPositions[i * 3 + 1], skeleton.WorldPositions[i * 3 + 2] );
				var rotation = new Rotation( skeleton.WorldRotations[i * 4], skeleton.WorldRotations[i * 4 + 1], skeleton.WorldRotations[i * 4 + 2], skeleton.WorldRotations[i * 4 + 3] );
				bones[i] = new ModelBuilder.Bone( BoneName( skeleton, i ), p >= 0 ? BoneName( skeleton, p ) : null, position, rotation ) { Bounds = BBox.FromPositionAndSize( Vector3.Zero, 8f ) };
			}
			builder.AddBones( bones );
			AddAttachments( builder, skeleton, attachments );
			AddHitboxes( builder, skeleton, hitboxes, surface );
			try { Ragdoll.Build( builder, skeleton, name, surface ); }
			catch ( Exception e ) { Log.Warning( $"Apex: {name} ragdoll failed: {e}" ); }
		}

		// Rigid models carry no physics of their own: the spawner then gives the prop a box collider and a rigidbody. A hull built here made
		// the model report one physics part, which skips that fallback and left weapons with no working collision.
		if ( total is { } viewBounds ) builder.WithViewBounds( viewBounds );
		var result = builder.Create();
		if ( skeleton is null ) Log.Trace( $"Apex: {name} rigid, physics parts {result.Physics?.Parts.Count ?? -1}, size {result.Bounds.Size}" );
		if ( skeleton is not null ) try { Diagnose( result, skeleton, name ); } catch ( Exception e ) { Log.Warning( $"Apex: {name} diagnose failed: {e.Message}" ); }
		return result;
	}
}

/// <summary>
/// Ragdoll physics for humanoid skeletons: one capsule per major bone, ball and hinge joints between them, picked by bone name (def_c_hip, def_l_thigh, ...).
/// Same layout as the other mounts' ragdolls (bodies on bones with their bind pose, joints as child to parent with frames in each body's space).
/// Skeletons that lack the humanoid bones simply get no physics.
/// </summary>
static class Ragdoll
{
	static List<(string Bone, string End, int Parent, float Radius, float Mass, int Kind, float A, float B)> PartList()
	{
		var parts = new List<(string Bone, string End, int Parent, float Radius, float Mass, int Kind, float A, float B)>
		{
			("def_c_hip", "def_c_spineB", -1, 6.5f, 15, 0, 0, 0),
			("def_c_spineB", "def_c_neckA", 0, 7f, 20, 1, 28, 60),
			("def_c_neckB", "def_c_head", 1, 4f, 3, 1, 25, 20),
			("def_c_head", null, 2, 5f, 4, 1, 25, 20),
		};
		foreach ( var side in new[] { "l", "r" } )
		{
			int thigh = parts.Count;
			parts.Add( ($"def_{side}_thigh", $"def_{side}_knee", 0, 4.5f, 8, 1, 50, 23) );
			parts.Add( ($"def_{side}_knee", $"def_{side}_ankle", thigh, 3.5f, 5, 2, -4, 95) );
			parts.Add( ($"def_{side}_ankle", $"def_{side}_ball", thigh + 1, 2.5f, 1.5f, 2, -35, 15) );
			int arm = parts.Count;
			parts.Add( ($"def_{side}_shoulder", $"def_{side}_elbow", 1, 3f, 2.5f, 1, 55, 0) );
			parts.Add( ($"def_{side}_elbow", $"def_{side}_wrist", arm, 2.5f, 1.5f, 2, -4, 120) );
			parts.Add( ($"def_{side}_wrist", null, arm + 1, 2f, 0.6f, 1, 60, 60) );
		}
		return parts;
	}

	/// <summary>Per bone: whether a ragdoll body sits on it; null when the skeleton is not a humanoid one.</summary>
	public static int[] Drivers( ApexSkeleton sk )
	{
		if ( sk.Names is null ) return null;
		var index = new Dictionary<string, int>();
		for ( int i = 0; i < sk.Names.Length; i++ ) index[sk.Names[i]] = i;
		var parts = PartList();
		foreach ( var part in parts ) if ( !index.ContainsKey( part.Bone ) || (part.End is not null && !index.ContainsKey( part.End )) ) return null;
		var body = new bool[sk.BoneCount];
		foreach ( var part in parts ) body[index[part.Bone]] = true;
		// every bone follows its nearest ancestor that has a body (bones without one are not moved by the physics)
		var driver = new int[sk.BoneCount];
		int hip = index["def_c_hip"];
		for ( int i = 0; i < driver.Length; i++ )
		{
			int b = i;
			while ( b >= 0 && !body[b] ) b = sk.Parents[b];
			driver[i] = b >= 0 ? b : hip;
		}
		return driver;
	}

	public static void Build( ModelBuilder builder, ApexSkeleton sk, string model, string surface = null )
	{
		if ( sk.Names is null ) { Log.Warning( $"Apex: {model} has no bone names, no ragdoll" ); return; }
		var index = new Dictionary<string, int>();
		for ( int i = 0; i < sk.Names.Length; i++ ) index[sk.Names[i]] = i;

		// world bind poses (the skeleton already holds them in model space)
		var poses = new Transform[sk.BoneCount];
		for ( int i = 0; i < poses.Length; i++ )
			poses[i] = new Transform(
				new Vector3( sk.WorldPositions[i * 3], sk.WorldPositions[i * 3 + 1], sk.WorldPositions[i * 3 + 2] ),
				new Rotation( sk.WorldRotations[i * 4], sk.WorldRotations[i * 4 + 1], sk.WorldRotations[i * 4 + 2], sk.WorldRotations[i * 4 + 3] ) );

		var parts = PartList();
		foreach ( var part in parts ) if ( !index.ContainsKey( part.Bone ) || (part.End is not null && !index.ContainsKey( part.End )) ) { Log.Warning( $"Apex: {model} lacks bone {part.Bone}/{part.End}, no ragdoll" ); return; }

		float totalMass = 0;
		for ( int i = 0; i < parts.Count; i++ )
		{
			var (boneName, endName, parent, radius, mass, kind, a, b) = parts[i];
			int bone = index[boneName];
			var pose = poses[bone];
			// capsule from the bone origin to its end (world), taken into the bone's space; heads and hands with no end bone get a fixed reach
			var endWorld = endName is not null ? poses[index[endName]].Position : pose.Position + Vector3.Up * (boneName.EndsWith( "head" ) ? 9f : 0f) + (boneName.Contains( "wrist" ) ? (pose.Position - poses[sk.Parents[bone]].Position).Normal * 3.5f : Vector3.Zero);
			var p0 = pose.PointToLocal( pose.Position );
			var p1 = pose.PointToLocal( endWorld );
			if ( p0.Distance( p1 ) < 0.5f ) p1 = p0 + Vector3.Up * 0.5f;
			var body = builder.AddBody( mass, surface is null ? null : Surface.FindByName( surface ), sk.Names[bone] ).SetBindPose( pose ).SetDamping( 0.1f, 0.6f );
			body.AddCapsule( new Capsule( p0, p1, radius ) );
			totalMass += mass;

			if ( parent < 0 ) continue;
			var parentPose = poses[index[parts[parent].Bone]];
			// joint axis: the limb direction for ball joints, the left-right axis for hinges
			var axis = (endWorld - pose.Position);
			var worldRot = kind == 2 ? Rotation.FromAxis( Vector3.Up, 90 ) : (axis.Length > 0.01f ? Rotation.FromToRotation( Vector3.Forward, axis.Normal ) : Rotation.Identity);
			var frame = new Transform( Vector3.Zero, pose.Rotation.Inverse * worldRot );
			var anchor = parentPose.ToLocal( new Transform( pose.Position, worldRot ) );
			if ( kind == 1 )
				builder.AddBallJoint( i, parent, frame, anchor, false ).WithSwingLimit( a ).WithTwistLimit( -b, b );
			else
				builder.AddHingeJoint( i, parent, frame, anchor, false ).WithTwistLimit( a, b );
		}
		// the capsules overlap at rest (thighs, shoulders against the chest); without this the solver shoves them apart
		for ( int i = 0; i < parts.Count; i++ )
			for ( int j = i + 1; j < parts.Count; j++ )
				builder.AddCollisionExclusion( i, j );
		builder.WithMass( totalMass );
		Log.Trace( $"Apex: {model} ragdoll with {parts.Count} bodies" );
	}
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Apex.Formats;

/// <summary>Decoded static geometry of one 'mdl_' asset (a single vertex group, no skinning applied).</summary>
public sealed class ModelMesh
{
	/// <summary>xyz per vertex, in the model's own space (units as stored: 1/1024 quantisation).</summary>
	public float[] Positions { get; set; }
	/// <summary>uv per vertex.</summary>
	public float[] Uvs { get; init; }
	/// <summary>Triangle list, 3 indices per triangle.</summary>
	public ushort[] Indices { get; init; }
	/// <summary>Vertex layout flags from the mesh entry (0x02005a42 for every mesh seen so far in simple models).</summary>
	public uint Flags { get; init; }
	/// <summary>Whether the positions were stored as raw floats (map pieces) rather than packed.</summary>
	public bool FloatPositions { get; init; }
	/// <summary>Upper 16 bits of the stride field of the mesh entry (meaning unknown; 1..0xc seen).</summary>
	public int StrideExtra { get; init; }
	/// <summary>Raw vertex records and their stride (kept so unknown attributes can be inspected).</summary>
	public byte[] Raw { get; init; }
	/// <summary>Set by the loader for a mesh whose material is a decal: the mesh lies flat on the surface it decorates, so it is lifted off it a little (z fighting).</summary>
	public bool Decal { get; set; }
	public int Stride { get; init; }
	/// <summary>Extra blend records of the mesh: pairs of (weight, remapped bone id) as u16, referenced by the vertices' blend data. Null when the mesh has none.</summary>
	public ushort[] Extras { get; init; }
	/// <summary>Per vertex: 4 skeleton bone indices (set by <see cref="BuildSkin"/>), null until then or when the layout carries no bones.</summary>
	public byte[] BoneIds { get; private set; }
	/// <summary>Moves every influence to another bone (map[bone]) and merges influences that end up on the same bone (blended weights are kept).</summary>
	public void RemapBones( int[] map )
	{
		for ( int v = 0; v < VertexCount; v++ )
		{
			for ( int k = 0; k < 4; k++ ) BoneIds[v * 4 + k] = (byte)map[BoneIds[v * 4 + k]];
			// influences that now sit on the same bone are merged; the rest stay blended
			for ( int a = 0; a < 4; a++ )
				for ( int b = a + 1; b < 4; b++ )
					if ( BoneWeights[v * 4 + b] > 0 && BoneIds[v * 4 + b] == BoneIds[v * 4 + a] ) { BoneWeights[v * 4 + a] += BoneWeights[v * 4 + b]; BoneWeights[v * 4 + b] = 0; }
		}
	}
	/// <summary>Per vertex: 4 weights summing to 255.</summary>
	public byte[] BoneWeights { get; private set; }
	public int VertexCount => Positions.Length / 3;

	/// <summary>
	/// Decodes the blend data of vertex layouts that carry it (stride 28 and up: 8 bytes at +8): u16 weight of the first bone, u16 index of this
	/// vertex's run in <see cref="Extras"/>, the first bone's id, and the run length plus one in the last byte. Ids go through the model's remap
	/// table (mesh bone id to skeleton bone). Returns false when the layout has no blend data (the mesh is then rigid).
	/// </summary>
	public bool BuildSkin( ushort[] remap, int boneCount )
	{
		if ( Stride < 28 || Raw is null || remap is null ) return false;
		int n = VertexCount;
		var ids = new byte[n * 4];
		var weights = new byte[n * 4];
		Span<int> bone = stackalloc int[16];
		Span<float> w = stackalloc float[16];
		Span<float> top = stackalloc float[4];
		for ( int v = 0; v < n; v++ )
		{
			int at = v * Stride + 8;
			float w0 = (Raw[at] | (Raw[at + 1] << 8)) / 32767f;
			int run = Raw[at + 2] | (Raw[at + 3] << 8);
			int first = Raw[at + 4];
			int count = Raw[at + 7];
			int used = 0;
			bone[used] = first < remap.Length ? remap[first] : 0; w[used++] = MathF.Max( w0, 1e-4f );
			if ( Extras is not null )
				for ( int j = 0; j < count - 1 && used < bone.Length && (run + j) * 2 + 1 < Extras.Length; j++ )
				{
					int id = Extras[(run + j) * 2 + 1] & 0xFF;
					bone[used] = id < remap.Length ? remap[id] : 0; w[used++] = Extras[(run + j) * 2] / 32767f;
				}
			// merge repeats, keep the four heaviest, normalise
			for ( int a = 0; a < used; a++ )
				for ( int b = a + 1; b < used; b++ )
					if ( bone[b] == bone[a] && w[b] > 0 ) { w[a] += w[b]; w[b] = 0; }
			top.Clear();
			float total = 0;
			for ( int k = 0; k < 4; k++ )
			{
				int best = -1; float bw = 0;
				for ( int a = 0; a < used; a++ ) if ( w[a] > bw ) { bw = w[a]; best = a; }
				if ( best < 0 ) break;
				ids[v * 4 + k] = (byte)(bone[best] < boneCount && bone[best] < 256 ? bone[best] : 0);
				top[k] = bw; total += bw; w[best] = 0;
			}
			int acc = 0;
			for ( int k = 0; k < 4; k++ ) { weights[v * 4 + k] = (byte)(top[k] / total * 255f); acc += weights[v * 4 + k]; }
			weights[v * 4] += (byte)(255 - acc);
		}
		BoneIds = ids; BoneWeights = weights;
		return true;
	}

	/// <summary>
	/// Smooth vertex normals (xyz per vertex) computed from the triangles, area weighted. The stored winding is clockwise seen
	/// from outside, so the outward face normal is the negated right-handed cross product. The game's packed normals are not decoded yet.
	/// </summary>
	public float[] ComputeTangents( float[] normals )
	{
		// per-vertex tangent (xyz) and handedness (w) from the uv layout, accumulated over the triangles and orthogonalised against the normal
		var t = new float[VertexCount * 4];
		var tan = new float[VertexCount * 3];
		var bit = new float[VertexCount * 3];
		for ( int k = 0; k + 2 < Indices.Length; k += 3 )
		{
			int a = Indices[k], b = Indices[k + 1], c = Indices[k + 2];
			float e1x = Positions[b * 3] - Positions[a * 3], e1y = Positions[b * 3 + 1] - Positions[a * 3 + 1], e1z = Positions[b * 3 + 2] - Positions[a * 3 + 2];
			float e2x = Positions[c * 3] - Positions[a * 3], e2y = Positions[c * 3 + 1] - Positions[a * 3 + 1], e2z = Positions[c * 3 + 2] - Positions[a * 3 + 2];
			float du1 = Uvs[b * 2] - Uvs[a * 2], dv1 = Uvs[b * 2 + 1] - Uvs[a * 2 + 1];
			float du2 = Uvs[c * 2] - Uvs[a * 2], dv2 = Uvs[c * 2 + 1] - Uvs[a * 2 + 1];
			float det = du1 * dv2 - du2 * dv1;
			if ( MathF.Abs( det ) < 1e-12f ) continue;
			float r = 1f / det;
			float tx = (e1x * dv2 - e2x * dv1) * r, ty = (e1y * dv2 - e2y * dv1) * r, tz = (e1z * dv2 - e2z * dv1) * r;
			float bx = (e2x * du1 - e1x * du2) * r, by = (e2y * du1 - e1y * du2) * r, bz = (e2z * du1 - e1z * du2) * r;
			foreach ( int v in new[] { a, b, c } )
			{
				tan[v * 3] += tx; tan[v * 3 + 1] += ty; tan[v * 3 + 2] += tz;
				bit[v * 3] += bx; bit[v * 3 + 1] += by; bit[v * 3 + 2] += bz;
			}
		}
		for ( int v = 0; v < VertexCount; v++ )
		{
			float nx = normals[v * 3], ny = normals[v * 3 + 1], nz = normals[v * 3 + 2];
			float x = tan[v * 3], y = tan[v * 3 + 1], z = tan[v * 3 + 2];
			float d = nx * x + ny * y + nz * z;
			x -= nx * d; y -= ny * d; z -= nz * d;
			float len = MathF.Sqrt( x * x + y * y + z * z );
			if ( len < 1e-9f ) { x = 1; y = 0; z = 0; len = 1; if ( MathF.Abs( nx ) > 0.9f ) { x = 0; y = 1; } }
			x /= len; y /= len; z /= len;
			// handedness: does cross(n, t) agree with the accumulated bitangent
			float cx = ny * z - nz * y, cy = nz * x - nx * z, cz = nx * y - ny * x;
			float w = (cx * bit[v * 3] + cy * bit[v * 3 + 1] + cz * bit[v * 3 + 2]) < 0 ? -1f : 1f;
			t[v * 4] = x; t[v * 4 + 1] = y; t[v * 4 + 2] = z; t[v * 4 + 3] = w;
		}
		return t;
	}

	public float[] ComputeNormals()
	{
		var n = new float[Positions.Length];
		for ( int t = 0; t + 2 < Indices.Length; t += 3 )
		{
			int a = Indices[t] * 3, b = Indices[t + 1] * 3, c = Indices[t + 2] * 3;
			float ux = Positions[b] - Positions[a], uy = Positions[b + 1] - Positions[a + 1], uz = Positions[b + 2] - Positions[a + 2];
			float vx = Positions[c] - Positions[a], vy = Positions[c + 1] - Positions[a + 1], vz = Positions[c + 2] - Positions[a + 2];
			float nx = -(uy * vz - uz * vy), ny = -(uz * vx - ux * vz), nz = -(ux * vy - uy * vx);
			n[a] += nx; n[a + 1] += ny; n[a + 2] += nz;
			n[b] += nx; n[b + 1] += ny; n[b + 2] += nz;
			n[c] += nx; n[c + 1] += ny; n[c + 2] += nz;
		}
		for ( int i = 0; i < n.Length; i += 3 )
		{
			float len = MathF.Sqrt( n[i] * n[i] + n[i + 1] * n[i + 1] + n[i + 2] * n[i + 2] );
			if ( len < 1e-12f ) { n[i] = 0; n[i + 1] = 0; n[i + 2] = 1; }
			else { n[i] /= len; n[i + 1] /= len; n[i + 2] /= len; }
		}
		return n;
	}
	public int TriangleCount => Indices.Length / 3;
}


/// <summary>
/// The bone hierarchy of an 'mdl_' studio blob, in the same axis convention as the decoded vertex positions (model x,y,z = native z,x,y).
/// The studio header keeps the bone count at u16 +0x74 and the bone table offset at +0x78; a block of nine u16 follows the 16 byte bone records:
/// [0] count, [1] flags, [2] parent table (i16), [3] local positions (3 f32), [4] local quaternions, [8] scale, [6] pose-to-bone matrices (3x4 f32, the
/// inverse of the bind pose, which is what gives the bind rotations). The header's u16 pair at +0xB0 (self relative offset, count) is the remap
/// that turns a vertex's mesh bone id into a bone of this table.
/// </summary>
public sealed class ApexSkeleton
{
	public int BoneCount { get; init; }
	public int[] Parents { get; init; }
	/// <summary>Bind pose per bone relative to its parent: position (3 f32) and rotation (x, y, z, w).</summary>
	public float[] LocalPositions { get; init; }
	public float[] LocalRotations { get; init; }
	/// <summary>The true world bind pose (model axes), kept to check the local transforms against.</summary>
	public float[] WorldPositions { get; init; }
	public float[] WorldRotations { get; init; }
	/// <summary>Bone names in bone order (they are stored as consecutive strings in the studio blob), or null if they could not be found.</summary>
	public string[] Names { get; init; }
	/// <summary>Mesh bone id to skeleton bone.</summary>
	public ushort[] Remap { get; init; }

	public static ApexSkeleton Read( ReadOnlySpan<byte> studio )
	{
		if ( studio.Length < 0xC0 ) return null;
		int n = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( 0x74 ) );
		int records = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( 0x78 ) );
		if ( n <= 0 || n > 512 ) return null;
		long blk = records + 16L * n;
		if ( blk + 18 > studio.Length ) return null;
		int t0 = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( (int)blk ) );
		int t2 = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( (int)blk + 4 ) );
		int t6 = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( (int)blk + 12 ) );
		if ( t0 != n ) return null;
		long parents = blk + t2, pose = blk + t6;
		if ( parents + 2L * n > studio.Length || pose + 48L * n > studio.Length ) return null;

		var parent = new int[n];
		for ( int i = 0; i < n; i++ )
		{
			parent[i] = BinaryPrimitives.ReadInt16LittleEndian( studio.Slice( (int)parents + i * 2 ) );
			if ( parent[i] >= n || parent[i] < -1 ) return null;
		}

		// world bind pose from the pose-to-bone matrices: rotation = transpose of the stored one, position = -R^T t; then into model axes
		var worldRot = new float[n][];
		var worldPos = new float[n][];
		for ( int i = 0; i < n; i++ )
		{
			var m = new float[12];
			for ( int k = 0; k < 12; k++ ) m[k] = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( studio.Slice( (int)pose + (i * 12 + k) * 4 ) ) );
			// R (3x3 rows) with translation column at 3, 7, 11
			var rt = new float[9];
			for ( int r = 0; r < 3; r++ ) for ( int c = 0; c < 3; c++ ) rt[r * 3 + c] = m[c * 4 + r]; // transpose
			float tx = m[3], ty = m[7], tz = m[11];
			float px = -(rt[0] * tx + rt[1] * ty + rt[2] * tz), py = -(rt[3] * tx + rt[4] * ty + rt[5] * tz), pz = -(rt[6] * tx + rt[7] * ty + rt[8] * tz);
			// axis change C: model = (native z, native x, native y); R' = C R C^T
			int[] sel = { 2, 0, 1 };
			var rm = new float[9];
			for ( int r = 0; r < 3; r++ ) for ( int c = 0; c < 3; c++ ) rm[r * 3 + c] = rt[sel[r] * 3 + sel[c]];
			worldRot[i] = rm;
			worldPos[i] = new[] { pz, px, py };
		}

		var lp = new float[n * 3];
		var lr = new float[n * 4];
		for ( int i = 0; i < n; i++ )
		{
			float[] rot = worldRot[i];
			float dx = worldPos[i][0], dy = worldPos[i][1], dz = worldPos[i][2];
			if ( parent[i] >= 0 )
			{
				var pr = worldRot[parent[i]];
				var pp = worldPos[parent[i]];
				dx -= pp[0]; dy -= pp[1]; dz -= pp[2];
				// local position = parentRot^T * delta, local rotation = parentRot^T * rot
				float lx = pr[0] * dx + pr[3] * dy + pr[6] * dz, ly = pr[1] * dx + pr[4] * dy + pr[7] * dz, lz = pr[2] * dx + pr[5] * dy + pr[8] * dz;
				dx = lx; dy = ly; dz = lz;
				var m2 = new float[9];
				for ( int r = 0; r < 3; r++ ) for ( int c = 0; c < 3; c++ ) m2[r * 3 + c] = pr[0 * 3 + r] * rot[0 * 3 + c] + pr[1 * 3 + r] * rot[1 * 3 + c] + pr[2 * 3 + r] * rot[2 * 3 + c];
				rot = m2;
			}
			lp[i * 3] = dx; lp[i * 3 + 1] = dy; lp[i * 3 + 2] = dz;
			ToQuaternion( rot, lr, i * 4 );
		}

		ushort[] remap = null;
		if ( studio.Length >= 0xB4 )
		{
			int rel = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( 0xB0 ) );
			int count = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( 0xB2 ) );
			if ( count > 0 && count <= 1024 && 0xB0L + rel + 2L * count <= studio.Length )
			{
				remap = new ushort[count];
				for ( int i = 0; i < count; i++ )
				{
					remap[i] = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( 0xB0 + rel + i * 2 ) );
					if ( remap[i] >= n ) remap[i] = 0;
				}
			}
		}
		var wpArr = new float[n * 3]; var wrArr = new float[n * 4];
		for ( int i = 0; i < n; i++ ) { wpArr[i * 3] = worldPos[i][0]; wpArr[i * 3 + 1] = worldPos[i][1]; wpArr[i * 3 + 2] = worldPos[i][2]; ToQuaternion( worldRot[i], wrArr, i * 4 ); }
		return new ApexSkeleton { WorldPositions = wpArr, WorldRotations = wrArr, Names = ReadNames( studio, n ), BoneCount = n, Parents = parent, LocalPositions = lp, LocalRotations = lr, Remap = remap };
	}

	/// <summary>
	/// The same skeleton with every bone rotation set to identity and the offsets expressed in model axes. Positions (and so the skinning of a
	/// ragdoll, which only rotates whole parts) stay exact; bone orientations, which only matter for animation, are dropped.
	/// </summary>
	public ApexSkeleton Flattened()
	{
		var lp = new float[BoneCount * 3];
		var lr = new float[BoneCount * 4];
		for ( int i = 0; i < BoneCount; i++ )
		{
			int p = Parents[i];
			for ( int k = 0; k < 3; k++ ) lp[i * 3 + k] = WorldPositions[i * 3 + k] - (p >= 0 ? WorldPositions[p * 3 + k] : 0);
			lr[i * 4 + 3] = 1;
		}
		return new ApexSkeleton { BoneCount = BoneCount, Parents = Parents, LocalPositions = lp, LocalRotations = lr, WorldPositions = WorldPositions, WorldRotations = lr, Names = Names, Remap = Remap };
	}

	static string[] ReadNames( ReadOnlySpan<byte> studio, int n )
	{
		// the bone names are the non-empty NUL separated strings that start at the first jx_/def_ name
		var tokens = new System.Collections.Generic.List<string>();
		int i = 0;
		while ( i < studio.Length && tokens.Count < n )
		{
			int e = i;
			while ( e < studio.Length && studio[e] >= 32 && studio[e] < 127 ) e++;
			if ( e < studio.Length && studio[e] == 0 && e > i )
			{
				var t = System.Text.Encoding.ASCII.GetString( studio.Slice( i, e - i ) );
				if ( tokens.Count > 0 || t.StartsWith( "jx_" ) || t.StartsWith( "def_" ) ) tokens.Add( t );
			}
			i = e + 1;
		}
		if ( tokens.Count != n ) return null;
		var seen = new System.Collections.Generic.HashSet<string>();
		for ( int k = 0; k < n; k++ ) if ( !seen.Add( tokens[k] ) ) tokens[k] += "_" + k;
		return tokens.ToArray();
	}

	static void ToQuaternion( float[] m, float[] q, int at )
	{
		float tr = m[0] + m[4] + m[8], x, y, z, w;
		if ( tr > 0 ) { float s = MathF.Sqrt( tr + 1f ) * 2f; w = 0.25f * s; x = (m[7] - m[5]) / s; y = (m[2] - m[6]) / s; z = (m[3] - m[1]) / s; }
		else if ( m[0] > m[4] && m[0] > m[8] ) { float s = MathF.Sqrt( 1f + m[0] - m[4] - m[8] ) * 2f; w = (m[7] - m[5]) / s; x = 0.25f * s; y = (m[1] + m[3]) / s; z = (m[2] + m[6]) / s; }
		else if ( m[4] > m[8] ) { float s = MathF.Sqrt( 1f + m[4] - m[0] - m[8] ) * 2f; w = (m[2] - m[6]) / s; x = (m[1] + m[3]) / s; y = 0.25f * s; z = (m[5] + m[7]) / s; }
		else { float s = MathF.Sqrt( 1f + m[8] - m[0] - m[4] ) * 2f; w = (m[3] - m[1]) / s; x = (m[2] + m[6]) / s; y = (m[5] + m[7]) / s; z = 0.25f * s; }
		float len = MathF.Sqrt( x * x + y * y + z * z + w * w );
		q[at] = x / len; q[at + 1] = y / len; q[at + 2] = z / len; q[at + 3] = w / len;
	}
}

/// <summary>
/// An 'mdl_' asset (header version 21, 96 bytes). The header's first pointer leads to the studio blob; the
/// geometry itself is an Oodle (Kraken) stream in the asset's starpak, "VG" format (single mesh shown, see ParseVertexGroup for the general case):
///   0x00 0x30-byte header: u32[6] (+0x18) vertex count, u32[9] (+0x24) low 16 bits = number of valid indices
///   0x30 16 bytes of table
///   0x40 u16 triangle list
///   align16(0x40 + indexBytes): vertices, 28 bytes each:
///        +0 u64 packed position (21+21+22 bits, /1024, biases 2^20, 2^20, 2^21; model x,y,z = third,first,second field)
///        +8 8 bytes bone weights / ids, +16 packed normal (not decoded yet), +20 two f32 uv
/// A vertex group can hold several meshes (see <see cref="ParseVertexGroup"/>). Not handled yet: skinning/bones, other vertex strides,
/// what each mesh is (submesh vs LOD), per-mesh material assignment.
/// </summary>
public sealed class ModelAsset
{
	public RPakAsset Asset { get; private set; }
	/// <summary>Compressed size of the vertex-group stream (as stored in the studio blob).</summary>
	public int CompressedSize { get; private set; }
	/// <summary>Decompressed size of the vertex-group stream.</summary>
	public int RawSize { get; private set; }
	/// <summary>Bounding box from the mdl_ header (min xyz then max xyz), in the same space as the decoded positions.</summary>
	public float[] Bounds { get; private set; }
	float[] _packedBounds;

	int _studioAt, _studioEnd;

	/// <summary>
	/// The model's material table: the run of consecutive GUID slots in the studio blob that contains 'matl' assets of this pak, in table order.
	/// Entries can point at materials in other paks (they are not checked here). Empty if there is none.
	/// </summary>
	public ulong[] FindMaterialTable( RPakFile pak )
	{
		var matls = new HashSet<ulong>();
		foreach ( var a in pak.Assets ) if ( a.Type == "matl" ) matls.Add( a.Guid );
		var offsets = new List<uint>();
		foreach ( var slot in pak.GuidSlots )
			if ( slot.Page == StudioPage && slot.Offset >= StudioPtr.Offset ) offsets.Add( slot.Offset );
		offsets.Sort();
		int i = 0;
		while ( i < offsets.Count )
		{
			int j = i;
			while ( j + 1 < offsets.Count && offsets[j + 1] == offsets[j] + 8 ) j++;
			var run = new List<ulong>();
			bool hasMatl = false;
			for ( int k = i; k <= j; k++ )
			{
				int at = pak.Resolve( new RPakPtr( StudioPage, offsets[k] ) );
				if ( at < 0 || at + 8 > pak.Body.Length ) { run.Add( 0 ); continue; }
				ulong g = BinaryPrimitives.ReadUInt64LittleEndian( pak.Body.AsSpan( at ) );
				run.Add( g );
				if ( matls.Contains( g ) ) hasMatl = true;
			}
			if ( hasMatl ) return run.ToArray();
			i = j + 1;
		}
		return Array.Empty<ulong>();
	}

	/// <summary>
	/// For each mesh, the index into <see cref="FindMaterialTable"/>. The studio blob holds a table of 20 byte records
	/// (u16 material, u16 mesh index, u32 0, 3 floats), one per mesh in vertex group order; it is found by its running mesh index.
	/// Returns null when no such table is present (then the caller has to guess).
	/// </summary>
	/// <summary>
	/// True for a first-person viewmodel: the studio data names the model's source file (".../legends/loba/v/loba_icon_v26_hopscotch_v/....config.usd"
	/// for the viewmodel, ".../w/..._w/..." for the world model).
	/// </summary>
	public bool IsViewModel( RPakFile pak )
	{
		int at = pak.Resolve( StudioPtr );
		if ( at < 0 ) return false;
		int end = Math.Min( pak.Body.Length, at + 4096 );
		var chars = new char[end - at];
		for ( int i = 0; i < chars.Length; i++ ) { byte c = pak.Body[at + i]; chars[i] = c >= 32 && c < 127 ? (char)c : '\u0001'; }
		var text = new string( chars );
		int usd = text.IndexOf( ".config.usd", StringComparison.Ordinal );
		if ( usd < 0 ) return false;
		int start = text.LastIndexOf( '\u0001', usd ) + 1;
		var path = text.Substring( start, usd - start ).Replace( '/', '\\' );
		return path.Contains( "\\v\\" ) && !path.Contains( "\\w\\" );
	}

	public int[] FindMeshMaterials( RPakFile pak, int meshCount )
	{
		if ( meshCount < 2 ) return meshCount == 1 ? new[] { 0 } : null;
		var s = pak.Body.AsSpan( _studioAt, _studioEnd - _studioAt );
		for ( int p = 0; p + meshCount * 20 <= s.Length; p += 4 )
		{
			bool ok = true;
			for ( int i = 0; i < meshCount && ok; i++ )
			{
				int o = p + i * 20;
				ok = BinaryPrimitives.ReadUInt16LittleEndian( s.Slice( o + 2 ) ) == i
					&& BinaryPrimitives.ReadUInt32LittleEndian( s.Slice( o + 4 ) ) < 16 // 0 for most meshes, a small flag on some (2 on the decal meshes of the skygarden lights)
					&& BinaryPrimitives.ReadUInt16LittleEndian( s.Slice( o ) ) < 64
					&& float.IsFinite( BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( s.Slice( o + 8 ) ) ) )
					&& float.IsFinite( BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( s.Slice( o + 12 ) ) ) )
					&& float.IsFinite( BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( s.Slice( o + 16 ) ) ) );
			}
			if ( !ok ) continue;
			var result = new int[meshCount];
			for ( int i = 0; i < meshCount; i++ ) result[i] = BinaryPrimitives.ReadUInt16LittleEndian( s.Slice( p + i * 20 ) );
			return result;
		}
		return null;
	}
	/// <summary>Page that holds the studio blob.</summary>
	public uint StudioPage { get; private set; }
	public RPakPtr StudioPtr { get; private set; }
	ulong _starpakOffset;

	static float ReadF( ReadOnlySpan<byte> b, int off ) => BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( b.Slice( off ) ) );

	public static ModelAsset Read( RPakFile pak, in RPakAsset asset )
	{
		if ( asset.Type != "mdl_" ) throw new ArgumentException( "Not an mdl_ asset." );
		var h = pak.GetHeader( asset );
		if ( h.Length < 0x10 ) throw new InvalidOperationException( "mdl_ header too small." );
		var ptr = new RPakPtr( BinaryPrimitives.ReadUInt32LittleEndian( h ), BinaryPrimitives.ReadUInt32LittleEndian( h.Slice( 4 ) ) );
		var m = new ModelAsset { Asset = asset, _starpakOffset = asset.StarpakOffset };
		m.StudioPage = ptr.Page; m.StudioPtr = ptr;
		m._studioAt = pak.Resolve( ptr );
		m._studioEnd = pak.Resolve( new RPakPtr( ptr.Page, pak.Pages[ptr.Page].Size ) );
		if ( m._studioEnd - m._studioAt < 0x60 ) throw new InvalidOperationException( "studio blob too small." );
		// Bounding box in the mdl_ header at +0x30: three minimums then three extents, in packed field order (our y, z, x).
		if ( h.Length < 0x48 ) throw new InvalidOperationException( "mdl_ header too small for a bounding box." );
		float minA = ReadF( h, 0x30 ), minB = ReadF( h, 0x34 ), minC = ReadF( h, 0x38 );
		float extA = ReadF( h, 0x3C ), extB = ReadF( h, 0x40 ), extC = ReadF( h, 0x44 );
		m.Bounds = new[] { minC, minA, minB, minC + extC, minA + extA, minB + extB };
		m._packedBounds = new[] { minA, minB, minC, extA, extB, extC };
		return m;
	}

	/// <summary>
	/// Decodes the vertex group. <paramref name="openStarpak"/> receives the starpak path as written in the pak and returns it,
	/// or null when it is not available (the result is then null).
	/// </summary>
	/// <summary>The lower levels of detail (LOD 1, 2, ...) found after the vertex group in the same starpak block; filled by <see cref="LoadMeshes"/>.</summary>
	public List<ModelMesh[]> Lods { get; } = new();

	public ModelMesh[] LoadMeshes( RPakFile pak, Func<string, StarpakFile> openStarpak )
	{
		Lods.Clear();
		var meshes = LoadMeshesRaw( pak, openStarpak );
		if ( meshes is not null && meshes.Length > 0 )
		{
			int shift = OrientToHull( pak, meshes );
			foreach ( var lod in Lods ) Rotate( lod, shift );
		}
		return meshes;
	}

	/// <summary>
	/// Which of a vertex's three stored fields is x, y and z differs between model kinds (rigged characters keep their fields in (y, z, x) order, props in
	/// (x, y, z)). The studio header carries the model's hull box in the real axes, so the cyclic order whose vertex box matches it best is the right one.
	/// </summary>
	int OrientToHull( RPakFile pak, ModelMesh[] meshes )
	{
		int at = _studioAt + 0x44;
		if ( at + 24 > _studioEnd ) return 0;
		var body = pak.Body;
		if ( body is null ) return 0;
		var hull = new float[6];
		for ( int k = 0; k < 6; k++ ) hull[k] = BitConverter.ToSingle( body, at + k * 4 );
		if ( hull.Any( v => !float.IsFinite( v ) ) || hull[3] - hull[0] < 1f && hull[4] - hull[1] < 1f && hull[5] - hull[2] < 1f ) return 0;

		var lo = new float[] { float.MaxValue, float.MaxValue, float.MaxValue };
		var hi = new float[] { float.MinValue, float.MinValue, float.MinValue };
		foreach ( var mesh in meshes )
			for ( int i = 0; i + 2 < mesh.Positions.Length; i += 3 )
				for ( int k = 0; k < 3; k++ ) { var v = mesh.Positions[i + k]; if ( v < lo[k] ) lo[k] = v; if ( v > hi[k] ) hi[k] = v; }
		if ( lo[0] == float.MaxValue ) return 0;

		// candidate s: new axis k takes the current axis (k + s) % 3
		float Error( int s )
		{
			float e = 0;
			for ( int k = 0; k < 3; k++ ) e += MathF.Abs( lo[(k + s) % 3] - hull[k] ) + MathF.Abs( hi[(k + s) % 3] - hull[3 + k] );
			return e;
		}
		int best = 0;
		for ( int s = 1; s < 3; s++ ) if ( Error( s ) < Error( best ) ) best = s;
		if ( best == 0 || Error( best ) > 0.8f * Error( 0 ) ) return 0;
		Rotate( meshes, best );
		return best;
	}

	/// <summary>Cyclic permutation of the three coordinates of every vertex: new axis k takes the old axis (k + shift) % 3.</summary>
	static void Rotate( ModelMesh[] meshes, int shift )
	{
		if ( shift == 0 ) return;
		foreach ( var mesh in meshes )
		{
			var pos = mesh.Positions;
			for ( int i = 0; i + 2 < pos.Length; i += 3 )
			{
				float a = pos[i], b = pos[i + 1], c = pos[i + 2];
				var src = new[] { a, b, c };
				pos[i] = src[shift % 3]; pos[i + 1] = src[(1 + shift) % 3]; pos[i + 2] = src[(2 + shift) % 3];
			}
		}
	}

	/// <summary>
	/// The compressed length after each 256 KiB chunk of a stream that starts at <paramref name="start"/>: every chunk has 2 header bytes and a 3 byte size field
	/// (compressed size - 1), so the ends can be walked without decoding anything.
	/// </summary>
	static System.Collections.Generic.List<(long comp, int chunks)> WalkChunkEnds( ReadOnlySpan<byte> block, long start )
	{
		var ends = new System.Collections.Generic.List<(long comp, int chunks)>();
		long at = start;
		for ( int chunk = 1; at + 6 <= block.Length && chunk <= 64; chunk++ )
		{
			int b0 = block[(int)at], b1 = block[(int)at + 1];
			if ( (b0 & 0xF) != 0xC || ((b0 >> 4) & 3) != 0 || ((b1 & 0x7F) is not (6 or 10 or 12)) ) break;
			if ( ((b0 >> 6) & 1) != 0 ) break; // stored chunk: its length depends on the raw size, not walked
			uint v = (uint)((block[(int)at + 2] << 16) | (block[(int)at + 3] << 8) | block[(int)at + 4]);
			uint field = v & 0x3FFFF;
			if ( field == 0x3FFFF ) { if ( (v >> 18) != 1 ) break; at += 2 + 4; }
			else at += 2 + ((b1 >> 7) != 0 ? 6 : 3) + field + 1;
			ends.Add( (at - start, chunk) );
		}
		return ends;
	}

	/// <summary>
	/// A model's starpak block holds one stream per level of detail, back to back, each starting on a 16 byte boundary: the vertex group of LOD 0, then LOD 1, 2, ...
	/// The studio blob lists their (compressed, raw) sizes next to each other like the first one, so each stream is found the way the first one is.
	/// </summary>
	void ReadLodStreams( byte[] block, System.Collections.Generic.List<(uint comp, uint raw)> candidates, int mainComp )
	{
		long start = (mainComp + 15L) & ~15L;
		for ( int lod = 1; lod < 8 && start + 6 <= block.Length; lod++ )
		{
			var ends = WalkChunkEnds( block, start );
			if ( ends.Count == 0 ) return;
			var fits = candidates.FindAll( c => ends.Exists( e => e.comp == c.comp && c.raw > (e.chunks - 1) * 0x40000L && c.raw <= e.chunks * 0x40000L ) );
			ModelMesh[] found = null;
			byte[] lodBuffer = null;
			uint foundComp = 0;
			foreach ( var cand in fits )
			{
				var buf = new byte[cand.raw];
				if ( !Apex.Oodle.Oodle.TryDecompress( block.AsSpan( (int)start ), buf, out _ ) || !LooksLikeVertexGroup( buf, _packedBounds ) ) continue;
				found = ParseVertexGroup( buf, _packedBounds, keepEmptySlots: true );
				lodBuffer = buf;
				foundComp = cand.comp;
				break;
			}
			if ( found is null ) return;
			Lods.Add( found );
			start = (start + foundComp + 15L) & ~15L;
		}
	}

	ModelMesh[] LoadMeshesRaw( RPakFile pak, Func<string, StarpakFile> openStarpak )
	{
		int fileIndex = (int)(_starpakOffset & 0xFFF);
		if ( fileIndex >= pak.StarpakRefs.Length ) throw new InvalidOperationException( "mdl_ has no regular starpak." );
		var sp = openStarpak( pak.StarpakRefs[fileIndex] );
		if ( sp == null ) return null;

		long off = (long)(_starpakOffset & ~0xFFFul);
		long blockSize = sp.SizeAt( off );
		var block = sp.ReadBlock( off );

		// Small incompressible vertex groups are stored raw: the block already is the vertex group.
		if ( block.Length >= 0x40 && LooksLikeVertexGroup( block, _packedBounds ) )
		{
			return ParseVertexGroup( block, _packedBounds );
		}

		// The stream's compressed and raw sizes sit somewhere in the studio blob. Several byte pairs can satisfy the size rule
		// (a block is the compressed size plus a 5 byte stream header, rounded up to 4 KiB; legend models keep more than the
		// vertex group in one block, so it may be larger), the real one is the last that decodes into a valid vertex group,
		// so try the candidates from the back.
		var studio = pak.Body.AsSpan( _studioAt, _studioEnd - _studioAt );
		var cands = new System.Collections.Generic.List<(uint comp, uint raw)>();
		for ( int i = 0; i + 8 <= studio.Length; i++ )
		{
			uint x = BinaryPrimitives.ReadUInt32LittleEndian( studio.Slice( i ) );
			uint y = BinaryPrimitives.ReadUInt32LittleEndian( studio.Slice( i + 4 ) );
			if ( x > 0 && y > x && y < (1u << 26) && y < 64u * x && ((x + 5 + 0xFFF) & ~0xFFFu) <= blockSize )
				cands.Add( (x, y) );
		}
		if ( cands.Count == 0 ) throw new InvalidOperationException( "mdl_ stream sizes not found in the studio blob." );

		// The stream states its own layout: every 256 KiB chunk starts with 2 header bytes and a 3 byte size field (compressed size - 1) followed by the data,
		// so the compressed length after each chunk can be walked without decoding anything. The right number pair is the one whose compressed size lands
		// on one of those ends and whose raw size fits that many chunks, which leaves one or two of the hundreds of pairs to try. If nothing matches
		// (odd headers), the whole list is kept.
		var allCands = cands;
		var ends = WalkChunkEnds( block, 0 );
		if ( ends.Count > 0 )
		{
			var exact = cands.FindAll( c => ends.Exists( e => e.comp == c.comp && c.raw > (e.chunks - 1) * 0x40000L && c.raw <= e.chunks * 0x40000L ) );
			if ( exact.Count > 0 ) cands = exact;
		}

		byte[] vg = null;
		// one scratch buffer for all the attempts (most candidates are not stream sizes at all); if the pruned list finds nothing, the whole list is tried
		uint maxRaw = 0;
		foreach ( var cand in allCands ) if ( cand.raw > maxRaw ) maxRaw = cand.raw;
		var scratch = new byte[maxRaw];
		for ( int pass = 0; pass < 2 && vg == null; pass++ )
		{
			var list = pass == 0 ? cands : allCands;
			if ( pass == 1 && ReferenceEquals( list, cands ) ) break;
			for ( int c = list.Count - 1; c >= 0 && vg == null; c-- )
			{
				var buf = scratch.AsSpan( 0, (int)list[c].raw );
				if ( !Apex.Oodle.Oodle.TryDecompress( block, buf, out _ ) ) continue;
				if ( !LooksLikeVertexGroup( buf, _packedBounds ) ) continue;
				vg = buf.ToArray();
				CompressedSize = (int)list[c].comp;
				RawSize = (int)list[c].raw;
			}
		}
		if ( vg == null )
		{
			// last resort (a few models in thousands): the compressed size is not stored next to the raw size, so every distinct plausible 32 bit value in
			// the studio blob is tried as the raw size and the first that decodes into a vertex group wins
			var tried = new System.Collections.Generic.HashSet<uint>();
			var wide = new byte[1 << 22];
			for ( int i = 0; i + 4 <= studio.Length && vg == null; i++ )
			{
				uint y = BinaryPrimitives.ReadUInt32LittleEndian( studio.Slice( i ) );
				if ( y < 0x40 || y > wide.Length || y < block.Length / 4 || !tried.Add( y ) ) continue;
				var buf = wide.AsSpan( 0, (int)y );
				if ( !Apex.Oodle.Oodle.TryDecompress( block, buf, out _ ) || !LooksLikeVertexGroup( buf, _packedBounds ) ) continue;
				vg = buf.ToArray();
				RawSize = (int)y;
			}
		}
		if ( vg == null ) throw new InvalidOperationException( "mdl_ vertex group failed to decompress." );
		if ( CompressedSize > 0 ) ReadLodStreams( block, allCands, CompressedSize );
		return ParseVertexGroup( vg, _packedBounds );
	}

	/// <summary>The skeleton from the studio blob, or null when it does not parse.</summary>
	public ApexSkeleton ReadSkeleton( RPakFile pak )
	{
		try { return ApexSkeleton.Read( pak.Body.AsSpan( _studioAt, _studioEnd - _studioAt ) ); }
		catch ( Exception ) { return null; }
	}

	/// <summary>
	/// The distance at which each level of detail takes over (index 0 is the first level and always 0; unused levels are 0): eight floats (one per possible level) at the offset
	/// stored in the u16 at +0xE4 of the studio header; the entry after the last level, when set, is the distance beyond which the model is not drawn at all. Null when the header has no such table. The unit is metres, judged from the values (a tree's last level
	/// at 550, a rock cluster's at 60) against the models' sizes: in inches they would be shorter than the models themselves.
	/// </summary>
	public float[] ReadLodDistances( RPakFile pak )
	{
		var studio = pak.Body.AsSpan( _studioAt, _studioEnd - _studioAt );
		if ( studio.Length < 0xE6 ) return null;
		int at = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( 0xE4 ) );
		if ( at == 0 || at + 32 > studio.Length ) return null;
		var distances = new float[8];
		for ( int i = 0; i < 8; i++ ) distances[i] = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( studio.Slice( at + i * 4 ) ) );
		return distances[0] == 0 && distances.All( d => float.IsFinite( d ) && d >= 0 ) ? distances : null;
	}

	/// <summary>The model's own collision geometry (<see cref="ApexModelCollision"/>), or null when its studio header has none.</summary>
	public ApexModelCollision.Mesh? ReadCollision( RPakFile pak )
	{
		try { return ApexModelCollision.Read( pak.Body.AsSpan( _studioAt, _studioEnd - _studioAt ) ); }
		catch ( ArgumentOutOfRangeException ) { return null; }
	}

	/// <summary>
	/// The model's Source style surface property ("flesh", "metal", ...): the string that follows the model's own "name.rmdl" string in the studio blob.
	/// Null when there is none.
	/// </summary>
	public string ReadSurfaceProp( RPakFile pak )
	{
		try
		{
			var studio = pak.Body.AsSpan( _studioAt, _studioEnd - _studioAt );
			int limit = Math.Min( studio.Length, 8192 );
			bool afterName = false;
			for ( int i = 0; i < limit; )
			{
				int e = i;
				while ( e < limit && studio[e] >= 32 && studio[e] < 127 ) e++;
				if ( e < limit && studio[e] == 0 && e - i >= 3 )
				{
					var token = System.Text.Encoding.ASCII.GetString( studio.Slice( i, e - i ) );
					if ( afterName ) return token.All( c => char.IsLower( c ) || char.IsDigit( c ) || c == '_' ) ? token : null;
					if ( token.EndsWith( ".rmdl", StringComparison.Ordinal ) ) afterName = true;
				}
				i = e + 1;
			}
		}
		catch ( Exception ) { }
		return null;
	}

	/// <summary>An attachment point: a name, the bone it rides on, and its local frame as the studio stores it (Y up; axes are the matrix columns).</summary>
	public sealed record ApexAttachment( string Name, int Bone, float[] Position, float[] Axes );

	/// <summary>A hitbox: a bone local box (studio axes) and its hit group (1 head, 2 chest, 3 stomach, 4/5 arms, 6/7 legs).</summary>
	public sealed record ApexHitbox( int Bone, int Group, float[] Min, float[] Max );

	/// <summary>
	/// Attachments and the default hitbox set of the studio blob. The header holds the attachment count (a byte at 0x83) and offset (u16 at 0x84);
	/// 56 byte records follow: name offset (low 16 bits, relative to the record) and bone (high 16 bits), flags, then a 3x4 matrix (rotation columns,
	/// translation last). The hitbox set sits right behind them: name and box count, the box offset, then 32 byte boxes (bone, group, min, max, name).
	/// </summary>
	static float Float( ReadOnlySpan<byte> s, int at ) => BitConverter.ToSingle( s.Slice( at, 4 ) );

	public (ApexAttachment[] Attachments, ApexHitbox[] Hitboxes) ReadGameplayData( RPakFile pak, int boneCount )
	{
		var attachments = new List<ApexAttachment>();
		var hitboxes = new List<ApexHitbox>();
		try
		{
			var studio = pak.Body.AsSpan( _studioAt, _studioEnd - _studioAt );
			if ( studio.Length < 0x90 ) return (attachments.ToArray(), hitboxes.ToArray());
			int count = studio[0x83];
			int offset = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( 0x84 ) );
			for ( int k = 0; k < count && offset + 56 * (k + 1) <= studio.Length; k++ )
			{
				int a = offset + 56 * k;
				uint word = BinaryPrimitives.ReadUInt32LittleEndian( studio.Slice( a ) );
				int bone = (int)(word >> 16), name = a + (int)(word & 0xFFFF);
				if ( bone >= boneCount || name <= 0 || name >= studio.Length ) continue;
				int end = name;
				while ( end < studio.Length && studio[end] >= 32 && studio[end] < 127 ) end++;
				if ( end >= studio.Length || studio[end] != 0 || end - name < 2 ) continue;
				var axes = new float[9];
				var position = new float[3];
				// the matrix is stored row by row: [r00 r01 r02 tx][r10 ...][r20 ...]
				for ( int row = 0; row < 3; row++ )
				{
					for ( int col = 0; col < 3; col++ ) axes[col * 3 + row] = Float( studio, a + 8 + row * 16 + col * 4 );
					position[row] = Float( studio, a + 8 + row * 16 + 12 );
				}
				if ( axes.Concat( position ).Any( v => !float.IsFinite( v ) ) ) continue;
				attachments.Add( new ApexAttachment( System.Text.Encoding.ASCII.GetString( studio.Slice( name, end - name ) ), bone, position, axes ) );
			}

			int set = offset + 56 * count;
			if ( set + 12 <= studio.Length )
			{
				int boxes = (int)(BinaryPrimitives.ReadUInt32LittleEndian( studio.Slice( set ) ) >> 16);
				int first = set + (int)BinaryPrimitives.ReadUInt32LittleEndian( studio.Slice( set + 4 ) );
				for ( int i = 0; i < boxes && i < 256 && first + 32 * (i + 1) <= studio.Length; i++ )
				{
					int b = first + 32 * i;
					int bone = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( b ) ), group = BinaryPrimitives.ReadUInt16LittleEndian( studio.Slice( b + 2 ) );
					var min = new[] { Float( studio, b + 4 ), Float( studio, b + 8 ), Float( studio, b + 12 ) };
					var max = new[] { Float( studio, b + 16 ), Float( studio, b + 20 ), Float( studio, b + 24 ) };
					if ( bone >= boneCount || min.Concat( max ).Any( v => !float.IsFinite( v ) || MathF.Abs( v ) > 4096 ) || min[0] > max[0] || min[1] > max[1] || min[2] > max[2] ) continue;
					hitboxes.Add( new ApexHitbox( bone, group, min, max ) );
				}
			}
		}
		catch ( Exception ) { }
		return (attachments.ToArray(), hitboxes.ToArray());
	}


	static bool LooksLikeVertexGroup( ReadOnlySpan<byte> vg, float[] pb )
	{
		try { return ParseVertexGroup( vg, pb ).Length > 0; }
		catch ( InvalidOperationException ) { return false; }
		catch ( NotSupportedException ) { return false; }
	}

	/// <summary>
	/// Parses a decompressed vertex group: a 0x10 byte header (mesh count at +8), then one 0x30 byte entry per mesh
	/// (8 u32: flags, 0, vertex count, stride | (extra &lt;&lt; 16), index data offset relative to that field's own position,
	/// 0x1000_0000 | index count, index bytes, vertex bytes; then two more self-relative offsets). Each mesh is its u16 triangle list
	/// at that offset, followed by its vertices at the next 16 byte boundary. Legend meshes carry extra data after the vertices
	/// (unparsed), so the next mesh's start is taken from its own entry rather than from the end of the previous one.
	/// </summary>
	public static ModelMesh[] ParseVertexGroup( ReadOnlySpan<byte> vg, float[] packedBounds = null, bool keepEmptySlots = false )
	{
		if ( vg.Length < 0x40 ) throw new InvalidOperationException( "vertex group too small." );
		// the upper half of the field carries the LOD number in the vertex groups of the lower levels
		int meshCount = (int)(BinaryPrimitives.ReadUInt32LittleEndian( vg.Slice( 8 ) ) & 0xFFFF);
		// the mesh entries start at 0x0C + u32[3]: 0x10 in the common header (u32[3] = 4), 0x20 in the longer variant (0x03000200 / u32[3] = 0x14)
		long eb = 0x0C + (long)BinaryPrimitives.ReadUInt32LittleEndian( vg.Slice( 12 ) );
		if ( meshCount <= 0 || meshCount > 64 )
			throw new NotSupportedException( $"unsupported vertex group (mesh count {meshCount})." );
		// some groups start with empty placeholder entries (flags 0, no vertices, no stride): the real meshes follow them
		while ( !keepEmptySlots && meshCount > 1 && eb + meshCount * 0x30 <= vg.Length && BinaryPrimitives.ReadUInt32LittleEndian( vg.Slice( (int)eb, 4 ) ) == 0
			&& BinaryPrimitives.ReadUInt32LittleEndian( vg.Slice( (int)eb + 8, 4 ) ) == 0 && BinaryPrimitives.ReadUInt16LittleEndian( vg.Slice( (int)eb + 12, 2 ) ) == 0 )
			{ eb += 0x30; meshCount--; } // the placeholder is counted in the header's mesh count
		try { return ParseVertexGroupAt( vg, packedBounds, meshCount, eb ); }
		catch ( Exception e ) when ( e is NotSupportedException or InvalidOperationException or ArgumentOutOfRangeException )
		{
			// the kit pieces of the maps and the vistas put an extra 0x20 bytes (a small table) before the mesh entries: the table's
			// position is not stored where the formula looks, so the 16 byte aligned positions are tried, and the first that parses wins
			for ( long at = 0x10; at <= 0x100; at += 0x10 )
			{
				if ( at == eb ) continue;
				try { return ParseVertexGroupAt( vg, packedBounds, meshCount, at ); }
				catch ( Exception inner ) when ( inner is NotSupportedException or InvalidOperationException or ArgumentOutOfRangeException ) { }
			}
			throw;
		}
	}

	static ModelMesh[] ParseVertexGroupAt( ReadOnlySpan<byte> vg, float[] packedBounds, int meshCount, long eb )
	{
		if ( eb < 0x10 || eb > 0x200 || eb + meshCount * 0x30 > vg.Length )
			throw new NotSupportedException( $"unsupported vertex group (mesh count {meshCount})." );

		var meshes = new ModelMesh[meshCount];
		for ( int m = 0; m < meshCount; m++ )
		{
			var e = vg.Slice( (int)eb + m * 0x30, 0x30 );
			// an empty slot (no vertices): the mesh is not drawn in this level of detail
			if ( BinaryPrimitives.ReadUInt32LittleEndian( e.Slice( 8 ) ) == 0 )
			{
				meshes[m] = new ModelMesh { Positions = Array.Empty<float>(), Uvs = Array.Empty<float>(), Indices = Array.Empty<ushort>(), Raw = Array.Empty<byte>() };
				continue;
			}
			// field [4] is an offset relative to its own position (entry + 0x10): where this mesh's index data starts
			long cursor = eb + m * 0x30 + 0x10 + (long)BinaryPrimitives.ReadUInt32LittleEndian( e.Slice( 16 ) );
			if ( cursor < eb + meshCount * 0x30 || cursor >= vg.Length ) throw new NotSupportedException( "mesh index offset out of range." );
			uint flags = BinaryPrimitives.ReadUInt32LittleEndian( e );
			int nv = (int)BinaryPrimitives.ReadUInt32LittleEndian( e.Slice( 8 ) );
			int stride = BinaryPrimitives.ReadUInt16LittleEndian( e.Slice( 12 ) );
			int ntri = (int)(BinaryPrimitives.ReadUInt32LittleEndian( e.Slice( 20 ) ) & 0x0FFFFFFF) / 3;
			if ( stride < 16 || stride > 128 || (stride & 3) != 0 ) throw new NotSupportedException( $"unsupported vertex stride {stride}." );
			long vs = (cursor + ntri * 6L + 15) & ~15L;
			long end = vs + (long)nv * stride;
			if ( nv <= 0 || ntri <= 0 || end > vg.Length ) throw new NotSupportedException( $"unsupported mesh layout (nv={nv}, tris={ntri})." );

			var indices = new ushort[ntri * 3];
			for ( int i = 0; i < indices.Length; i++ )
			{
				ushort v = BinaryPrimitives.ReadUInt16LittleEndian( vg.Slice( (int)cursor + i * 2 ) );
				if ( v >= nv ) throw new InvalidOperationException( "vertex group index out of range." );
				indices[i] = v;
			}

			var pos = new float[nv * 3];
			var uv = new float[nv * 2];

			// Some models (the map's own pieces, the vistas) store plain float32 positions in the same field order instead of the 64 bit pack.
			// They are recognised by the floats all lying inside the model's own bounding box, which random packed bits practically never do.
			bool floatPositions = packedBounds != null;
			for ( int i = 0; i < nv && floatPositions; i++ )
			{
				var rec = vg.Slice( (int)vs + i * stride, 12 );
				for ( int k = 0; k < 3 && floatPositions; k++ )
				{
					float value = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( rec.Slice( k * 4 ) ) );
					float low = packedBounds[k], extent = packedBounds[3 + k], slack = extent * 0.01f + 1f;
					floatPositions = float.IsFinite( value ) && value >= low - slack && value <= low + extent + slack;
				}
			}
			for ( int i = 0; i < nv; i++ )
			{
				var rec = vg.Slice( (int)vs + i * stride, stride );
				ulong q = BinaryPrimitives.ReadUInt64LittleEndian( rec );
				float a, b, c;
				if ( floatPositions )
				{
					a = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( rec ) );
					b = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( rec.Slice( 4 ) ) );
					c = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( rec.Slice( 8 ) ) );
				}
				else if ( (flags & 1) != 0 && packedBounds != null )
				{
					// bounds-relative: the pack spans the model's header bounding box (fields are 21, 21 and 22 bits)
					a = packedBounds[0] + packedBounds[3] * ((int)(q & 0x1FFFFF) / 2097152f);
					b = packedBounds[1] + packedBounds[4] * ((int)((q >> 21) & 0x1FFFFF) / 2097152f);
					c = packedBounds[2] + packedBounds[5] * ((int)(q >> 42) / 4194304f);
				}
				else
				{
					a = ((int)(q & 0x1FFFFF) - 1048576) / 1024f;
					b = ((int)((q >> 21) & 0x1FFFFF) - 1048576) / 1024f;
					c = ((int)(q >> 42) - 2097152) / 1024f;
				}
				// packed positions are stored in (y, z, x) field order; raw float positions (the map pieces) are already x, y, z with z up
				if ( floatPositions ) { pos[i * 3] = a; pos[i * 3 + 1] = b; pos[i * 3 + 2] = c; }
				else { pos[i * 3] = c; pos[i * 3 + 1] = a; pos[i * 3 + 2] = b; }
				// uv: two f32. Layouts seen: 20/24/28/32 end with the uv (24 has no bone data, 32 has a vertex colour before the uv);
				// 36 and 40 carry a second uv set after the first (uv at +20 resp. +24, no colour in 36, colour in 40).
				int uvAt = stride == 36 ? 20 : stride == 40 ? 24 : stride - 8;
				// the 0x...a42 family (packed position, packed normal, [colour when bit 0x10], uv) has no bone data; whatever follows the uv (wind, a second set) must not shift it
				if ( (flags & 0xF) == 2 && (flags & 0x5000) == 0 && !floatPositions ) uvAt = 12 + ((flags & 0x10) != 0 ? 4 : 0);
				if ( uvAt >= 12 )
				{
					uv[i * 2] = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( rec.Slice( uvAt ) ) );
					uv[i * 2 + 1] = BitConverter.Int32BitsToSingle( BinaryPrimitives.ReadInt32LittleEndian( rec.Slice( uvAt + 4 ) ) );
				}
			}
			ushort[] extras = null;
			long exAt = eb + m * 0x30 + 0x20 + (long)BinaryPrimitives.ReadUInt32LittleEndian( e.Slice( 0x20 ) );
			long exSize = BinaryPrimitives.ReadUInt32LittleEndian( e.Slice( 0x24 ) );
			if ( stride >= 28 && exSize >= 4 && (exSize & 3) == 0 && exAt >= end && exAt + exSize <= vg.Length )
			{
				extras = new ushort[exSize / 2];
				for ( int i = 0; i < extras.Length; i++ ) extras[i] = BinaryPrimitives.ReadUInt16LittleEndian( vg.Slice( (int)exAt + i * 2 ) );
			}
			meshes[m] = new ModelMesh { Extras = extras, Positions = pos, Uvs = uv, Indices = indices, Flags = BinaryPrimitives.ReadUInt32LittleEndian( e ), FloatPositions = floatPositions, StrideExtra = BinaryPrimitives.ReadUInt16LittleEndian( e.Slice( 14 ) ), Stride = stride, Raw = vg.Slice( (int)vs, nv * stride ).ToArray() };
		}
		return meshes;
	}
}

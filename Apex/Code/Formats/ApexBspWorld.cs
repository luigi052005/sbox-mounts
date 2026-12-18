using System;
using System.Buffers.Binary;
using System.Text;

namespace Apex.Formats;

/// <summary>
/// The drawable world of an Apex rBSP (version 54): the meshes of BSP model 0 grouped by material and by a grid cell of their bounds.
/// Same lump layout as the Titanfall 2 reader in the SourceEngine mount (meshes 0x50, mesh bounds 0x51, material sorts 0x52, 16 bit indices 0x4F, positions 0x03,
/// normals 0x1E), with Apex's own vertex records: lit bump (0x49) is 32 bytes (position index, normal index, uv, colour, lightmap uv, tangent),
/// unlit (0x47) 20 bytes and unlit with tangent (0x4A) 24 bytes. A texdata entry is (name offset, width, height, flags) and its name lives in lump 0x0F.
/// </summary>
public static class ApexBspWorld
{
	public const float CellSize = 4096f;

	/// <summary>Everything one material has in one cell.</summary>
	public sealed class Group
	{
		public string Material;
		public int CellX, CellY, CellZ;
		public readonly List<float> Positions = new();
		public readonly List<float> Normals = new();
		public readonly List<float> Uvs = new();
		/// <summary>Per vertex colour, r, g, b, a (the blend weights of terrain materials live here).</summary>
		public readonly List<byte> Colors = new();
		public readonly List<int> Indices = new();
		internal readonly Dictionary<long, int> Map = new();
	}

	public sealed class Stats
	{
		public int Meshes, Drawn, SkippedTools, SkippedType, BadVertex, Triangles;
		public long VerticesOutsideBounds, VerticesChecked;
		public double WindingDot; // sum of sign(dot(geometric normal, stored normal)) over triangles
		public long WindingCount;
		public readonly Dictionary<uint, int> Types = new();
	}

	static readonly Dictionary<uint, (int Lump, int Stride)> VertexLumps = new()
	{
		[0x200] = (0x49, 32),
		[0x400] = (0x47, 20),
		[0x600] = (0x4A, 24),
	};

	public static string[] TextureNames( ApexBsp bsp )
	{
		var data = bsp.Lump( 0x02 );
		var strings = bsp.Lump( 0x0F );
		var names = new string[data.Length / 16];
		for ( int i = 0; i < names.Length; i++ )
		{
			int at = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( i * 16 ) );
			if ( at < 0 || at >= strings.Length ) { names[i] = ""; continue; }
			int end = Array.IndexOf( strings, (byte)0, at );
			names[i] = Encoding.UTF8.GetString( strings, at, (end < 0 ? strings.Length : end) - at ).Replace( '\\', '/' ).ToLowerInvariant();
		}
		return names;
	}

	static float[] Floats( byte[] data )
	{
		var result = new float[data.Length / 4];
		for ( int i = 0; i < result.Length; i++ ) result[i] = BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( i * 4 ) );
		return result;
	}

	public static List<Group> Read( ApexBsp bsp, Stats stats = null )
	{
		stats ??= new Stats();
		var names = TextureNames( bsp );
		var models = bsp.Lump( 0x0E );
		var meshes = bsp.Lump( 0x50 );
		var sorts = bsp.Lump( 0x52 );
		var indexBytes = bsp.Lump( 0x4F );
		var positions = Floats( bsp.Lump( 0x03 ) );
		var normals = Floats( bsp.Lump( 0x1E ) );
		var vertexData = new Dictionary<uint, byte[]>();
		foreach ( var (type, (lump, _)) in VertexLumps ) vertexData[type] = bsp.Lump( lump );

		// BSP model 0 is the world: mins, maxs (24 bytes), first mesh, mesh count
		int firstMesh = BinaryPrimitives.ReadInt32LittleEndian( models.AsSpan( 24 ) );
		int meshCount = BinaryPrimitives.ReadInt32LittleEndian( models.AsSpan( 28 ) );
		int total = Math.Min( meshCount, meshes.Length / 28 - firstMesh );

		var groups = new Dictionary<(string, int, int, int), Group>();
		var list = new List<Group>();
		for ( int m = firstMesh; m < firstMesh + total; m++ )
		{
			stats.Meshes++;
			var mesh = meshes.AsSpan( m * 28, 28 );
			int firstIndex = BinaryPrimitives.ReadInt32LittleEndian( mesh );
			int triangles = BinaryPrimitives.ReadUInt16LittleEndian( mesh[4..] );
			int sortIndex = BinaryPrimitives.ReadUInt16LittleEndian( mesh[22..] );
			uint flags = BinaryPrimitives.ReadUInt32LittleEndian( mesh[24..] );
			uint type = flags & 0x600;
			stats.Types[type] = stats.Types.GetValueOrDefault( type ) + 1;
			if ( sortIndex * 12 + 12 > sorts.Length ) { stats.BadVertex++; continue; }
			var sort = sorts.AsSpan( sortIndex * 12, 12 );
			int texData = BinaryPrimitives.ReadInt16LittleEndian( sort );
			int sortFirst = BinaryPrimitives.ReadInt32LittleEndian( sort[8..] );
			if ( texData < 0 || texData >= names.Length ) { stats.BadVertex++; continue; }
			var material = names[texData];
			if ( material.StartsWith( "tools/" ) ) { stats.SkippedTools++; continue; }
			if ( !VertexLumps.TryGetValue( type, out var layout ) ) { stats.SkippedType++; continue; }
			var data = vertexData[type];

			// the mesh bounds lump (0x51) is not reliable (its extents are off), so the cell comes from the mesh's own vertices
			float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
			for ( int k = 0; k < triangles * 3; k++ )
			{
				int at = (firstIndex + k) * 2;
				if ( at + 2 > indexBytes.Length ) break;
				int rec = (sortFirst + BinaryPrimitives.ReadUInt16LittleEndian( indexBytes.AsSpan( at ) )) * layout.Stride;
				if ( rec < 0 || rec + layout.Stride > data.Length ) break;
				int p = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( rec ) );
				if ( p < 0 || p * 3 + 3 > positions.Length ) break;
				float x = positions[p * 3], y = positions[p * 3 + 1], z = positions[p * 3 + 2];
				minX = MathF.Min( minX, x ); minY = MathF.Min( minY, y ); minZ = MathF.Min( minZ, z );
				maxX = MathF.Max( maxX, x ); maxY = MathF.Max( maxY, y ); maxZ = MathF.Max( maxZ, z );
			}
			if ( minX > maxX ) { stats.BadVertex++; continue; }
			float cx = (minX + maxX) * 0.5f, cy = (minY + maxY) * 0.5f, cz = (minZ + maxZ) * 0.5f;
			int gx = (int)MathF.Floor( cx / CellSize ), gy = (int)MathF.Floor( cy / CellSize ), gz = (int)MathF.Floor( cz / CellSize );
			if ( !groups.TryGetValue( (material, gx, gy, gz), out var group ) )
			{
				groups[(material, gx, gy, gz)] = group = new Group { Material = material, CellX = gx, CellY = gy, CellZ = gz };
				list.Add( group );
			}

			bool ok = true;
			var corner = new int[3];
			for ( int t = 0; t < triangles && ok; t++ )
			{
				for ( int c = 0; c < 3; c++ )
				{
					int at = (firstIndex + t * 3 + c) * 2;
					if ( at + 2 > indexBytes.Length ) { ok = false; break; }
					int vertex = sortFirst + BinaryPrimitives.ReadUInt16LittleEndian( indexBytes.AsSpan( at ) );
					long key = ((long)type << 32) | (uint)vertex;
					if ( !group.Map.TryGetValue( key, out var mapped ) )
					{
						int rec = vertex * layout.Stride;
						if ( vertex < 0 || rec + layout.Stride > data.Length ) { ok = false; break; }
						var record = data.AsSpan( rec, layout.Stride );
						int p = BinaryPrimitives.ReadInt32LittleEndian( record ), n = BinaryPrimitives.ReadInt32LittleEndian( record[4..] );
						if ( p < 0 || p * 3 + 3 > positions.Length || n < 0 || n * 3 + 3 > normals.Length ) { ok = false; break; }
						mapped = group.Positions.Count / 3;
						group.Map[key] = mapped;
						float px = positions[p * 3], py = positions[p * 3 + 1], pz = positions[p * 3 + 2];
						group.Positions.Add( px ); group.Positions.Add( py ); group.Positions.Add( pz );
						group.Normals.Add( normals[n * 3] ); group.Normals.Add( normals[n * 3 + 1] ); group.Normals.Add( normals[n * 3 + 2] );
						group.Uvs.Add( BinaryPrimitives.ReadSingleLittleEndian( record[8..] ) ); group.Uvs.Add( BinaryPrimitives.ReadSingleLittleEndian( record[12..] ) );
						// the colour sits at +16 in the lit and unlit vertex records
						for ( int k = 0; k < 4; k++ ) group.Colors.Add( record[16 + k] );
					}
					corner[c] = mapped;
				}
				if ( !ok ) { stats.BadVertex++; break; }
				// does the stored winding agree with the stored normals? (right handed cross product vs the vertex normals)
				var P = group.Positions; var N = group.Normals;
				int a = corner[0] * 3, b = corner[1] * 3, d = corner[2] * 3;
				float ux = P[b] - P[a], uy = P[b + 1] - P[a + 1], uz = P[b + 2] - P[a + 2], vx = P[d] - P[a], vy = P[d + 1] - P[a + 1], vz = P[d + 2] - P[a + 2];
				float gxn = uy * vz - uz * vy, gyn = uz * vx - ux * vz, gzn = ux * vy - uy * vx;
				float dot = gxn * (N[a] + N[b] + N[d]) + gyn * (N[a + 1] + N[b + 1] + N[d + 1]) + gzn * (N[a + 2] + N[b + 2] + N[d + 2]);
				if ( dot != 0 ) { stats.WindingDot += dot > 0 ? 1 : -1; stats.WindingCount++; }
				group.Indices.Add( corner[0] ); group.Indices.Add( corner[1] ); group.Indices.Add( corner[2] );
				stats.Triangles++;
			}
			if ( ok ) stats.Drawn++;
		}
		return list;
	}

	/// <summary>Per-vertex tangent (xyz) and handedness (w) from the uv layout, accumulated over the triangles and orthogonalised against the normals.</summary>
	public static float[] ComputeTangents( IReadOnlyList<float> pos, IReadOnlyList<float> uv, IReadOnlyList<float> nrm, IReadOnlyList<int> idx )
	{
		int count = pos.Count / 3;
		var t = new float[count * 4];
		var tan = new float[count * 3];
		var bit = new float[count * 3];
		for ( int k = 0; k + 2 < idx.Count; k += 3 )
		{
			int a = idx[k], b = idx[k + 1], c = idx[k + 2];
			float e1x = pos[b * 3] - pos[a * 3], e1y = pos[b * 3 + 1] - pos[a * 3 + 1], e1z = pos[b * 3 + 2] - pos[a * 3 + 2];
			float e2x = pos[c * 3] - pos[a * 3], e2y = pos[c * 3 + 1] - pos[a * 3 + 1], e2z = pos[c * 3 + 2] - pos[a * 3 + 2];
			float du1 = uv[b * 2] - uv[a * 2], dv1 = uv[b * 2 + 1] - uv[a * 2 + 1];
			float du2 = uv[c * 2] - uv[a * 2], dv2 = uv[c * 2 + 1] - uv[a * 2 + 1];
			float det = du1 * dv2 - du2 * dv1;
			if ( MathF.Abs( det ) < 1e-12f ) continue;
			float r = 1f / det;
			float tx = (e1x * dv2 - e2x * dv1) * r, ty = (e1y * dv2 - e2y * dv1) * r, tz = (e1z * dv2 - e2z * dv1) * r;
			float bx = (e2x * du1 - e1x * du2) * r, by = (e2y * du1 - e1y * du2) * r, bz = (e2z * du1 - e1z * du2) * r;
			for ( int i = 0; i < 3; i++ )
			{
				int v = i == 0 ? a : i == 1 ? b : c;
				tan[v * 3] += tx; tan[v * 3 + 1] += ty; tan[v * 3 + 2] += tz;
				bit[v * 3] += bx; bit[v * 3 + 1] += by; bit[v * 3 + 2] += bz;
			}
		}
		for ( int v = 0; v < count; v++ )
		{
			float nx = nrm[v * 3], ny = nrm[v * 3 + 1], nz = nrm[v * 3 + 2];
			float x = tan[v * 3], y = tan[v * 3 + 1], z = tan[v * 3 + 2];
			float d = nx * x + ny * y + nz * z;
			x -= nx * d; y -= ny * d; z -= nz * d;
			float len = MathF.Sqrt( x * x + y * y + z * z );
			if ( len < 1e-9f ) { x = 1; y = 0; z = 0; len = 1; if ( MathF.Abs( nx ) > 0.9f ) { x = 0; y = 1; } }
			x /= len; y /= len; z /= len;
			float cx = ny * z - nz * y, cy = nz * x - nx * z, cz = nx * y - ny * x;
			float w = (cx * bit[v * 3] + cy * bit[v * 3 + 1] + cz * bit[v * 3 + 2]) < 0 ? -1f : 1f;
			t[v * 4] = x; t[v * 4 + 1] = y; t[v * 4 + 2] = z; t[v * 4 + 3] = w;
		}
		return t;
	}
}

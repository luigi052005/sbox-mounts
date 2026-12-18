using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Apex.Formats;

/// <summary>
/// The collision geometry of a map's world, from the BSP's own collision tree (<see cref="ApexBvh"/>, lumps 0x12 and 0x13) instead of its render triangles. It
/// finds what the render mesh does not have: the invisible player clip volumes. A primitive's surface property (lump 0x11, 8 bytes: int16, byte, contents index
/// byte, int32 name) names one of the contents masks of lump 0x10.
/// </summary>
public static class ApexBspCollision
{
	/// <summary>
	/// Contents bits that make a surface block movement. The game's names for them are not known; they were measured on mp_rr_olympus_mu3 with the render mesh as the
	/// reference: every mask with bit 12 describes visible, rendered geometry, and bit 16 is set on the rendered ones and on the clip volumes that match no render
	/// triangle. The few masks with neither (0x20, 0xA0, 0xC00080, 0x300000 and 0x400000: about 4,600 of 2.96 million primitives) are left out.
	/// </summary>
	const uint BlockingBits = 0x1000 | 0x10000;

	const int SurfaceEntrySize = 8, SurfaceContentsOffset = 3;

	/// <summary>One grid cell of collision triangles (positions as x, y, z triples), wound the way the engine wants them.</summary>
	public sealed class Cell
	{
		public readonly List<float> Positions = new();
		public readonly List<int> Indices = new();
		internal readonly Dictionary<int, int> Map = new();
	}

	public sealed class Stats
	{
		public int Nodes, Primitives, Triangles, Excluded, BadVertex, Props, Skipped;
	}

	/// <summary>The world model (model 0) as collision cells of <see cref="ApexBspWorld.CellSize"/>, keyed by cell.</summary>
	public static Dictionary<(int X, int Y, int Z), Cell> Read( ApexBsp bsp, Stats stats = null )
	{
		stats ??= new Stats();
		var models = bsp.Lump( 0x0E );
		var masks = bsp.Lump( 0x10 );
		var surfaces = bsp.Lump( 0x11 );
		var positions = Floats( bsp.Lump( 0x03 ) );
		var cells = new Dictionary<(int, int, int), Cell>();
		if ( models.Length < ModelSize ) return cells;

		// a model is 6 floats of bounds, the mesh range, then the collision tree: first node, first leaf, first vertex
		int firstNode = BinaryPrimitives.ReadInt32LittleEndian( models.AsSpan( 32 ) );
		int firstLeaf = BinaryPrimitives.ReadInt32LittleEndian( models.AsSpan( 36 ) );
		int firstVertex = BinaryPrimitives.ReadInt32LittleEndian( models.AsSpan( 40 ) );
		var bvh = new ApexBvh( bsp.Lump( 0x12 ), bsp.Lump( 0x13 ) );

		bool Blocks( int surface )
		{
			int at = surface * SurfaceEntrySize + SurfaceContentsOffset;
			if ( at >= surfaces.Length ) return false;
			int mask = surfaces[at] * 4;
			return mask + 4 <= masks.Length && (BinaryPrimitives.ReadUInt32LittleEndian( masks.AsSpan( mask ) ) & BlockingBits) != 0;
		}

		bool Position( int vertex, out float x, out float y, out float z )
		{
			x = y = z = 0;
			if ( vertex < 0 || vertex * 3 + 3 > positions.Length ) return false;
			x = positions[vertex * 3]; y = positions[vertex * 3 + 1]; z = positions[vertex * 3 + 2];
			return float.IsFinite( x ) && float.IsFinite( y ) && float.IsFinite( z );
		}

		var result = bvh.Walk( firstNode, firstLeaf, firstVertex, primitive =>
		{
			stats.Primitives++;
			if ( !Blocks( primitive.Surface ) ) { stats.Excluded++; return; }
			if ( !Position( primitive.A, out var ax, out var ay, out var az ) || !Position( primitive.B, out var bx, out var by, out var bz ) || !Position( primitive.C, out var cx, out var cy, out var cz ) ) { stats.BadVertex++; return; }

			// the cell is the one of the triangle's centre
			var key = ((int)MathF.Floor( (ax + bx + cx) / 3 / ApexBspWorld.CellSize ), (int)MathF.Floor( (ay + by + cy) / 3 / ApexBspWorld.CellSize ), (int)MathF.Floor( (az + bz + cz) / 3 / ApexBspWorld.CellSize ));
			if ( !cells.TryGetValue( key, out var cell ) ) cells[key] = cell = new Cell();

			int a = Add( cell, primitive.A, ax, ay, az ), b = Add( cell, primitive.B, bx, by, bz ), c = Add( cell, primitive.C, cx, cy, cz );
			if ( !primitive.Quad )
			{
				cell.Indices.Add( a ); cell.Indices.Add( b ); cell.Indices.Add( c );
				stats.Triangles++;
				return;
			}
			// a quad is a parallelogram: its fourth corner is B + C - A and has no index of its own; the outline runs A, B, D, C
			int d = cell.Positions.Count / 3;
			cell.Positions.Add( bx + cx - ax ); cell.Positions.Add( by + cy - ay ); cell.Positions.Add( bz + cz - az );
			cell.Indices.Add( a ); cell.Indices.Add( b ); cell.Indices.Add( d );
			cell.Indices.Add( a ); cell.Indices.Add( d ); cell.Indices.Add( c );
			stats.Triangles += 2;
		} );
		stats.Nodes = result.Nodes;
		stats.Props = result.Props.Count;
		stats.Skipped = result.Skipped;
		return cells;
	}

	const int ModelSize = 64;

	static int Add( Cell cell, int vertex, float x, float y, float z )
	{
		if ( cell.Map.TryGetValue( vertex, out int index ) ) return index;
		index = cell.Positions.Count / 3;
		cell.Map[vertex] = index;
		cell.Positions.Add( x ); cell.Positions.Add( y ); cell.Positions.Add( z );
		return index;
	}

	static float[] Floats( byte[] data )
	{
		var result = new float[data.Length / 4];
		for ( int i = 0; i < result.Length; i++ ) result[i] = BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( i * 4 ) );
		return result;
	}
}

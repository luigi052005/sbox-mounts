using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace Apex.Formats;

/// <summary>
/// The collision geometry a model carries in its studio header: a block (its offset is the 16 bit value at 0xE6) of the same BVH the BSP uses
/// (<see cref="ApexBvh"/>). The block is a 16 byte header (contents offset, table offset, contents end, entry count), then 40 byte entries (packed flag, offsets
/// of the nodes, vertices and leaves relative to the block, two more ints, an origin and a scale) and the data. Packed entries store their vertices as int16
/// triples, position = origin + value * scale * 65536. The signed bytes at 0xE8 and 0xE9 name the entries that serve as the physics hull and as the trace
/// mesh (-1 for none). Measured on the models of mp_rr_olympus_mu3: a box has an exact 12 triangle hull next to a 36 triangle trace mesh; a sign only a trace mesh.
/// </summary>
public static class ApexModelCollision
{
	const int BlockOffset = 0xE6, HullEntry = 0xE8, TraceEntry = 0xE9;
	const int HeaderSize = 0x10, EntrySize = 0x28, PackedStride = 6, FloatStride = 12;

	/// <summary>Triangles as x, y, z positions and indices, in the model's own space and the engine's winding.</summary>
	public readonly record struct Mesh( float[] Positions, int[] Indices );

	/// <summary>The physics hull of a model, or its trace mesh when it has no hull; null when the header has no collision block or it does not parse.</summary>
	public static Mesh? Read( ReadOnlySpan<byte> studio )
	{
		if ( studio.Length < HullEntry + 2 ) return null;
		int block = BinaryPrimitives.ReadUInt16LittleEndian( studio[BlockOffset..] );
		if ( block == 0 || block + HeaderSize > studio.Length ) return null;
		int count = BinaryPrimitives.ReadInt32LittleEndian( studio[(block + 12)..] );
		if ( count <= 0 || count > 16 || block + HeaderSize + count * EntrySize > studio.Length ) return null;

		int entry = (sbyte)studio[HullEntry];
		if ( entry < 0 || entry >= count ) entry = (sbyte)studio[TraceEntry];
		if ( entry < 0 || entry >= count ) return null;

		// the size of a data run is only known from where the next one starts
		var starts = new SortedSet<int> { studio.Length - block };
		for ( int k = 0; k < count; k++ )
			for ( int field = 1; field <= 3; field++ )
				starts.Add( BinaryPrimitives.ReadInt32LittleEndian( studio[(block + HeaderSize + k * EntrySize + field * 4)..] ) );
		int End( int offset ) => starts.First( s => s > offset );

		var at = studio[(block + HeaderSize + entry * EntrySize)..];
		bool packed = BinaryPrimitives.ReadInt32LittleEndian( at ) != 0;
		int nodes = BinaryPrimitives.ReadInt32LittleEndian( at[4..] ), vertices = BinaryPrimitives.ReadInt32LittleEndian( at[8..] ), leaves = BinaryPrimitives.ReadInt32LittleEndian( at[12..] );
		var origin = new float[3];
		for ( int i = 0; i < 3; i++ ) origin[i] = BinaryPrimitives.ReadSingleLittleEndian( at[(24 + i * 4)..] );
		float step = BinaryPrimitives.ReadSingleLittleEndian( at[36..] ) * 65536f;
		if ( nodes <= 0 || vertices <= 0 || leaves <= 0 || block + End( leaves ) > studio.Length ) return null;

		int stride = packed ? PackedStride : FloatStride, vertexCount = (End( vertices ) - vertices) / stride;
		var positions = new float[vertexCount * 3];
		for ( int v = 0; v < vertexCount; v++ )
			for ( int axis = 0; axis < 3; axis++ )
				positions[v * 3 + axis] = packed
					? origin[axis] + BinaryPrimitives.ReadInt16LittleEndian( studio[(block + vertices + v * stride + axis * 2)..] ) * step
					: BinaryPrimitives.ReadSingleLittleEndian( studio[(block + vertices + v * stride + axis * 4)..] );

		var bvh = new ApexBvh( studio.Slice( block + nodes, End( nodes ) - nodes ).ToArray(), studio.Slice( block + leaves, End( leaves ) - leaves ).ToArray() );
		var indices = new List<int>();
		var extra = new List<float>();
		bool Valid( int v ) => v >= 0 && v < vertexCount;
		bvh.Walk( 0, 0, 0, primitive =>
		{
			if ( !Valid( primitive.A ) || !Valid( primitive.B ) || !Valid( primitive.C ) ) return;
			if ( !primitive.Quad ) { indices.Add( primitive.A ); indices.Add( primitive.B ); indices.Add( primitive.C ); return; }
			// a parallelogram's fourth corner is B + C - A; the outline runs A, B, D, C
			int d = vertexCount + extra.Count / 3;
			for ( int axis = 0; axis < 3; axis++ ) extra.Add( positions[primitive.B * 3 + axis] + positions[primitive.C * 3 + axis] - positions[primitive.A * 3 + axis] );
			indices.Add( primitive.A ); indices.Add( primitive.B ); indices.Add( d );
			indices.Add( primitive.A ); indices.Add( d ); indices.Add( primitive.C );
		} );
		if ( indices.Count == 0 ) return null;
		return new Mesh( positions.Concat( extra ).ToArray(), indices.ToArray() );
	}
}

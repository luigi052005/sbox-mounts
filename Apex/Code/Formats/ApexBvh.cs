using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Apex.Formats;

/// <summary>
/// The collision tree Apex Legends uses in its BSP (lumps 0x12 and 0x13) and in its models (the collision block of the rmdl header): a BVH with four children per
/// node. Both store the same structures, only the vertices differ (the BSP indexes its float positions, a model its packed 16 bit ones).
/// <list type="bullet">
/// <item>A node is 64 bytes: three axes of 4 minimums then 4 maximums (int16, so 24 values), then four index words. The upper 24 bits of a word are the child's
/// index; the low byte of the first word is the node's contents mask (an index into lump 0x10); the low bytes of the third and fourth word hold the four child
/// types, the low nibble for the even child.</item>
/// <item>Child types: 0 node, 1 empty, 3 list of leaves, 4 triangles (float vertices), 5 triangles (packed), 6 parallelogram quads (float), 7 quads (packed),
/// 8 and 9 refer to entities and static props (not geometry). Node indices count nodes and leaf indices count 32 bit words, both from the start of the model.</item>
/// <item>A triangle or quad leaf is a header word (bits 0..11 surface property, 12..15 count minus one, 16..31 the vertex page of 1024) followed by one word per
/// primitive. A triangle word is A:11, B:9, C:9 and 3 edge bits, a quad word A:10, B:9, C:9 and 4 bits. The first A is relative to the page, every later A to the
/// previous one; the corners are A, A+B+1 and A+C+1. A quad's fourth corner is B + C - A.</item>
/// <item>A list is a count, then one word per sub leaf (type in bits 8..15, length in words, header included, in bits 16..23), then the sub leaves in order.</item>
/// </list>
/// Measured on mp_rr_olympus_mu3: all 513,869 nodes of the world tree read, 99.7% of the triangle and quad leaves have their vertices inside the box of their node.
/// </summary>
public sealed class ApexBvh
{
	public const int NodeSize = 64;

	const int Node = 0, Empty = 1, List = 3, Triangles = 4, PackedTriangles = 5, Quads = 6, PackedQuads = 7, Entity = 8, Prop = 9;
	const int VertexPage = 1024;

	/// <summary>One triangle (corners A, B, C) or quad (corners A, B, C and B + C - A, as a parallelogram) with the vertex indices as stored.</summary>
	public readonly record struct Primitive( int A, int B, int C, bool Quad, bool Packed, int Surface, int ContentsIndex );

	/// <summary>What a walk found besides geometry.</summary>
	public sealed class Result
	{
		public int Nodes, Primitives;
		/// <summary>Static props the tree refers to (index into the game lump's prop list), each once.</summary>
		public readonly HashSet<int> Props = new();
		/// <summary>Children of a type this reader does not decode, and leaves that ran out of the data.</summary>
		public int Skipped, Broken;
	}

	readonly byte[] nodes, leaves;

	public ApexBvh( byte[] nodes, byte[] leaves )
	{
		this.nodes = nodes;
		this.leaves = leaves;
	}

	public int NodeCount => nodes.Length / NodeSize;

	/// <summary>Reads the tree whose root is node <paramref name="firstNode"/>; leaf indices count from <paramref name="firstLeaf"/>, vertex indices from <paramref name="firstVertex"/>.</summary>
	public Result Walk( int firstNode, int firstLeaf, int firstVertex, Action<Primitive> emit )
	{
		var result = new Result();
		var seen = new HashSet<int>();
		var pending = new Stack<int>();
		pending.Push( firstNode );
		while ( pending.Count > 0 )
		{
			int index = pending.Pop();
			if ( index < 0 || (long)(index + 1) * NodeSize > nodes.Length || !seen.Add( index ) ) { if ( index < 0 || (long)(index + 1) * NodeSize > nodes.Length ) result.Broken++; continue; }
			result.Nodes++;
			var node = nodes.AsSpan( index * NodeSize, NodeSize );
			uint w0 = BinaryPrimitives.ReadUInt32LittleEndian( node[48..] ), w2 = BinaryPrimitives.ReadUInt32LittleEndian( node[56..] ), w3 = BinaryPrimitives.ReadUInt32LittleEndian( node[60..] );
			int contents = (int)(w0 & 0xFF);
			for ( int child = 0; child < 4; child++ )
			{
				uint word = BinaryPrimitives.ReadUInt32LittleEndian( node[(48 + child * 4)..] );
				int type = child switch { 0 => (int)(w2 & 15), 1 => (int)((w2 >> 4) & 15), 2 => (int)(w3 & 15), _ => (int)((w3 >> 4) & 15) };
				int target = (int)(word >> 8);
				switch ( type )
				{
					case Empty: break;
					case Node: pending.Push( firstNode + target ); break;
					case Entity: result.Skipped++; break;
					default: ReadLeaf( type, firstLeaf + target, firstVertex, contents, emit, result ); break;
				}
			}
		}
		return result;
	}

	bool Word( int index, out uint value )
	{
		value = 0;
		if ( index < 0 || (long)(index + 1) * 4 > leaves.Length ) return false;
		value = BinaryPrimitives.ReadUInt32LittleEndian( leaves.AsSpan( index * 4 ) );
		return true;
	}

	void ReadLeaf( int type, int at, int firstVertex, int contents, Action<Primitive> emit, Result result )
	{
		switch ( type )
		{
			case List:
			{
				if ( !Word( at, out uint count ) || count > 16 ) { result.Broken++; return; }
				int position = at + 1 + (int)count;
				for ( int i = 0; i < count; i++ )
				{
					if ( !Word( at + 1 + i, out uint entry ) ) { result.Broken++; return; }
					int sub = (int)((entry >> 8) & 0xFF), length = (int)((entry >> 16) & 0xFF);
					ReadLeaf( sub, position, firstVertex, contents, emit, result );
					position += length;
				}
				break;
			}
			case Prop:
				if ( Word( at, out uint prop ) ) result.Props.Add( (int)prop ); else result.Broken++;
				break;
			case Triangles:
			case PackedTriangles:
			case Quads:
			case PackedQuads:
			{
				if ( !Word( at, out uint header ) ) { result.Broken++; return; }
				bool quad = type == Quads || type == PackedQuads;
				int surface = (int)(header & 0xFFF), count = (int)((header >> 12) & 15) + 1;
				int a = firstVertex + (int)(header >> 16) * VertexPage;
				for ( int i = 0; i < count; i++ )
				{
					if ( !Word( at + 1 + i, out uint word ) ) { result.Broken++; return; }
					int b, c;
					if ( quad ) { a += (int)(word & 0x3FF); b = a + 1 + (int)((word >> 10) & 0x1FF); c = a + 1 + (int)((word >> 19) & 0x1FF); }
					else { a += (int)(word & 0x7FF); b = a + 1 + (int)((word >> 11) & 0x1FF); c = a + 1 + (int)((word >> 20) & 0x1FF); }
					emit( new Primitive( a, b, c, quad, type == PackedTriangles || type == PackedQuads, surface, contents ) );
					result.Primitives++;
				}
				break;
			}
			default:
				result.Skipped++;
				break;
		}
	}
}

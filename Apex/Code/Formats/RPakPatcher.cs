using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Apex.Formats;

/// <summary>
/// Plays a patched pak's edit stream. Port of the Respawn mount's RPakPatcher (SourceEngine/Code/Formats/Respawn), which handles Titanfall 2 paks:
/// the stream is a list of commands, each a prefix-coded opcode and, for the first four, a prefix-coded size: copy source bytes, skip them,
/// insert new bytes, or replace them with new ones. The last three replace one byte (or two) and then copy, with a fixed size. New bytes come
/// from a data block whose offset leads the stream. The source is the decompressed paks read in order, each without its header.
/// Apex's common.rpak decompresses to 1.5 GB, so instead of filling pages the commands are recorded as segments (<see cref="Segment"/>) per page,
/// and a page is only built when something reads it.
/// </summary>
public sealed class RPakPatcher
{
	/// <summary>Where a run of bytes of a page comes from.</summary>
	public readonly record struct Segment( int Dest, int Length, bool FromStream, long Position );

	private enum Op { Copy, Skip, Insert, Replace, ReplaceOneThenCopy3, ReplaceOneThenCopy7, ReplaceTwoThenCopy }

	private static readonly long[] FixedSizes = [0, 0, 0, 0, 3, 7, 6];

	private readonly byte[] stream;
	private readonly long sourceLength;
	private long sourcePosition;
	private int dataPosition;

	private ulong bits;
	private int consumed;
	private int cursor;
	private readonly byte[] ops = new byte[64], opLengths = new byte[64];
	private readonly byte[] sizeExponents = new byte[256], sizeLengths = new byte[256];

	private Op op;
	private long left;

	/// <summary>The edit stream (the new bytes of Insert/Replace commands are read from it).</summary>
	public byte[] Stream => stream;

	/// <param name="editStream">The patch edit stream.</param>
	/// <param name="sourceLength">Total length of the paks the patch reads from, in chain order, each without its header.</param>
	/// <param name="sourceStart">Where the pages this pak carries itself start in that source.</param>
	/// <param name="ownSize">The size of those pages, which are copied before the first command.</param>
	public RPakPatcher( byte[] editStream, long sourceLength, long sourceStart, long ownSize )
	{
		stream = new byte[editStream.Length + 16];
		editStream.CopyTo( stream, 0 );
		this.sourceLength = sourceLength;
		sourcePosition = sourceStart;

		var position = ReadCodeTable( 0, 6, ops, opLengths );
		position += ReadCodeTable( position, 8, sizeExponents, sizeLengths );
		var start = BinaryPrimitives.ReadUInt64LittleEndian( stream.AsSpan( position ) );
		dataPosition = position + (int)(start & 0xFFFFFF);
		bits = start >> 24;
		consumed = 24;
		cursor = position + 8;

		op = Op.Copy;
		left = ownSize;
	}

	/// <summary>
	/// Reads a prefix code that fills a table of <c>2^bits</c> entries. Each byte is one code: its low bits are the code
	/// length minus one, the rest its value. Codes are assigned in order, each the last plus one, widened to its length,
	/// and stored bit-reversed so the table can be indexed by the next bits of the stream.
	/// </summary>
	private int ReadCodeTable( int start, int tableBits, byte[] values, byte[] lengths )
	{
		var lengthBits = 32 - System.Numerics.BitOperations.LeadingZeroCount( (uint)(tableBits - 2) );
		var lengthMask = (1 << lengthBits) - 1;
		var size = 1 << tableBits;
		var unfilled = size;
		var code = 0;
		var length = (stream[start] & lengthMask) + 1;
		for ( var i = 0; ; i++ )
		{
			var entry = stream[start + i];
			for ( var slot = ReverseBits( code, length ); slot < size; slot += 1 << length )
			{
				values[slot] = (byte)(entry >> lengthBits);
				lengths[slot] = (byte)length;
				unfilled--;
			}
			if ( unfilled == 0 )
				return i + 1;
			var next = (stream[start + i + 1] & lengthMask) + 1;
			code = (code + 1) << (next - length);
			length = next;
		}
	}

	private static int ReverseBits( int code, int length )
	{
		var reversed = 0;
		for ( var i = 0; i < length; i++ )
			reversed |= ((code >> i) & 1) << (length - 1 - i);
		return reversed;
	}

	private ulong Take( int count )
	{
		var value = bits & ((1UL << count) - 1);
		bits >>= count;
		consumed += count;
		return value;
	}

	private void NextCommand()
	{
		if ( consumed > 0 )
		{
			bits |= BinaryPrimitives.ReadUInt64LittleEndian( stream.AsSpan( cursor ) ) << (64 - consumed);
			cursor += consumed >> 3;
			consumed &= 7;
		}

		var index = (int)(bits & 63);
		op = (Op)ops[index];
		Take( opLengths[index] );
		if ( op > Op.ReplaceTwoThenCopy )
			throw new InvalidDataException( $"Unknown RPak patch command {(int)op}." );
		if ( op <= Op.Replace )
		{
			index = (int)(bits & 0xFF);
			int exponent = sizeExponents[index];
			Take( sizeLengths[index] );
			left = (1L << exponent) + (long)Take( exponent );
		}
		else
		{
			left = FixedSizes[(int)op];
		}
	}

	/// <summary>Plans one page of <paramref name="size"/> bytes; returns null if the commands or the source ran out first.</summary>
	public Segment[] PlanPage( int size )
	{
		var page = new Sink( size );
		while ( page.Remaining > 0 )
		{
			if ( left == 0 )
				NextCommand();
			var before = (page.Remaining, sourcePosition, left, op);
			Run( page );
			if ( before == (page.Remaining, sourcePosition, left, op) )
				return null;
		}
		return page.Segments.ToArray();
	}

	private sealed class Sink( int size )
	{
		public int Remaining = size;
		public readonly int Size = size;
		public readonly List<Segment> Segments = [];

		public void Add( bool fromStream, long position, int count )
		{
			if ( count <= 0 ) return;
			// neighbouring runs of the same stretch merge, which keeps the plan of a mostly untouched page to one entry
			if ( Segments.Count > 0 )
			{
				var last = Segments[^1];
				if ( last.FromStream == fromStream && last.Position + last.Length == position )
				{
					Segments[^1] = last with { Length = last.Length + count };
					Remaining -= count;
					return;
				}
			}
			Segments.Add( new Segment( Size - Remaining, count, fromStream, position ) );
			Remaining -= count;
		}
	}

	private long SourceLeft => sourceLength - sourcePosition;

	private void Run( Sink page )
	{
		switch ( op )
		{
			case Op.Copy:
				CopySource( page );
				break;
			case Op.Skip:
			{
				var count = Math.Min( left, SourceLeft );
				sourcePosition += count;
				left -= count;
				break;
			}
			case Op.Insert:
				left -= CopyData( page, Math.Min( left, SourceLeft ) );
				break;
			case Op.Replace:
			{
				var count = CopyData( page, Math.Min( left, SourceLeft ) );
				sourcePosition += count;
				left -= count;
				break;
			}
			case Op.ReplaceOneThenCopy3:
			case Op.ReplaceOneThenCopy7:
				if ( SourceLeft == 0 )
					return;
				sourcePosition += CopyData( page, 1 );
				op = Op.Copy;
				CopySource( page );
				break;
			case Op.ReplaceTwoThenCopy:
			{
				var count = Math.Min( 2, SourceLeft );
				if ( count == 0 )
					return;
				var copied = CopyData( page, count );
				sourcePosition += copied;
				// The size covers only the copy; one replaced byte left over is finished as a replace-one command.
				if ( copied == 2 )
				{
					op = Op.Copy;
					CopySource( page );
				}
				else
				{
					op = Op.ReplaceOneThenCopy3;
				}
				break;
			}
		}
	}

	private void CopySource( Sink page )
	{
		var count = (int)Math.Min( Math.Min( left, SourceLeft ), page.Remaining );
		page.Add( false, sourcePosition, count );
		sourcePosition += count;
		left -= count;
	}

	/// <summary>Takes up to <paramref name="limit"/> new bytes from the stream into the page and returns how many fit.</summary>
	private int CopyData( Sink page, long limit )
	{
		var count = (int)Math.Min( limit, page.Remaining );
		page.Add( true, dataPosition, count );
		dataPosition += count;
		return count;
	}
}

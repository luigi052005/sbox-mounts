// GPL-3.0-or-later. Safe-code port of the Kraken and Mermaid paths of ooz (https://github.com/powzix/ooz), Copyright (C) 2016 Powzix.
using System;

namespace Apex.Oodle;

internal sealed partial class OodleDecoder
{
	const int KrakenTableSize = 48;
	const int MermaidTableSize = 104;

	// =====================================================================================
	// Kraken (decoder type 6)
	// =====================================================================================
	sealed class KrakenLz
	{
		public int cmd, cmdSize, lit, litSize, offsSize, lenSize;
	}

	bool KrakenReadLzTable( int mode, int src, int srcEnd, int dst, int dstSize, int offset, int scratch, int scratchEnd, KrakenLz lz )
	{
		int decodeCount, n, o;
		if ( mode > 1 ) return F();
		if ( srcEnd - src < 13 ) return F();

		if ( offset == 0 )
		{
			W64( dst, U64( src ) );
			dst += 8;
			src += 8;
		}
		if ( (m[src] & 0x80) != 0 ) return F();

		o = scratch;
		n = DecodeBytes( ref o, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, dstSize ), false, scratch, scratchEnd );
		if ( n < 0 ) return F();
		src += n;
		lz.lit = o; lz.litSize = decodeCount;
		scratch += decodeCount;

		o = scratch;
		n = DecodeBytes( ref o, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, dstSize ), false, scratch, scratchEnd );
		if ( n < 0 ) return F();
		src += n;
		lz.cmd = o; lz.cmdSize = decodeCount;
		scratch += decodeCount;

		if ( srcEnd - src < 3 ) return F();

		int offsScaling = 0;
		int packedOffsExtra = 0;
		int packedOffs = scratch;
		if ( (m[src] & 0x80) != 0 )
		{
			offsScaling = m[src] - 127;
			src++;
			n = DecodeBytes( ref packedOffs, src, srcEnd, out lz.offsSize, Math.Min( scratchEnd - scratch, lz.cmdSize ), false, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			scratch += lz.offsSize;
			if ( offsScaling != 1 )
			{
				packedOffsExtra = scratch;
				n = DecodeBytes( ref packedOffsExtra, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, lz.offsSize ), false, scratch, scratchEnd );
				if ( n < 0 || decodeCount != lz.offsSize ) return F();
				src += n;
				scratch += decodeCount;
			}
		}
		else
		{
			n = DecodeBytes( ref packedOffs, src, srcEnd, out lz.offsSize, Math.Min( scratchEnd - scratch, lz.cmdSize ), false, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			scratch += lz.offsSize;
		}

		int packedLen = scratch;
		n = DecodeBytes( ref packedLen, src, srcEnd, out lz.lenSize, Math.Min( scratchEnd - scratch, dstSize >> 2 ), false, scratch, scratchEnd );
		if ( n < 0 ) return F();
		src += n;
		scratch += lz.lenSize;

		scratch = (scratch + 15) & ~15;
		scratch += lz.offsSize * 4;
		scratch = (scratch + 15) & ~15;
		scratch += lz.lenSize * 4;
		if ( scratch + 64 > scratchEnd ) return F();
		if ( lz.offsSize > offsArr.Length - 8 || lz.lenSize > lenArr.Length - 8 ) return F();

		return UnpackOffsets( src, srcEnd, packedOffs, packedOffsExtra, lz.offsSize, offsScaling, packedLen, lz.lenSize, offsArr, lenArr );
	}

	bool KrakenProcessLzRuns( int mode, int dst, int dstSize, int offset, KrakenLz lz )
	{
		int dstEnd = dst + dstSize;
		int dstStart = dst - offset;
		dst += offset == 0 ? 8 : 0;
		bool add = mode == 0;
		if ( mode > 1 ) return F();

		int cmdStream = lz.cmd, cmdEnd = lz.cmd + lz.cmdSize;
		int lenIdx = 0, lenEnd = lz.lenSize;
		int lit = lz.lit, litEnd = lz.lit + lz.litSize;
		int offsIdx = 0, offsEnd = lz.offsSize;
		var ro = recentOffs;
		ro[3] = ro[4] = ro[5] = -8;
		int lastOffset = -8;

		while ( cmdStream < cmdEnd )
		{
			uint f = m[cmdStream++];
			uint litlen = f & 3;
			int offsIndex = (int)(f >> 6);
			uint matchlen = (f >> 2) & 0xF;

			if ( litlen == 3 ) { litlen = (uint)lenArr[lenIdx]; lenIdx++; }
			ro[6] = offsArr[offsIdx];

			if ( add )
			{
				CopyAdd( dst, lit, dst + lastOffset );
				if ( litlen > 8 )
				{
					CopyAdd( dst + 8, lit + 8, dst + lastOffset + 8 );
					if ( litlen > 16 )
					{
						CopyAdd( dst + 16, lit + 16, dst + lastOffset + 16 );
						if ( litlen > 24 )
						{
							do
							{
								CopyAdd( dst + 24, lit + 24, dst + lastOffset + 24 );
								litlen -= 8; dst += 8; lit += 8;
							} while ( litlen > 24 );
						}
					}
				}
			}
			else
			{
				W64( dst, U64( lit ) );
				if ( litlen > 8 )
				{
					W64( dst + 8, U64( lit + 8 ) );
					if ( litlen > 16 )
					{
						W64( dst + 16, U64( lit + 16 ) );
						if ( litlen > 24 )
						{
							do
							{
								W64( dst + 24, U64( lit + 24 ) );
								litlen -= 8; dst += 8; lit += 8;
							} while ( litlen > 24 );
						}
					}
				}
			}
			dst += (int)litlen;
			lit += (int)litlen;

			int offset2 = ro[offsIndex + 3];
			ro[offsIndex + 3] = ro[offsIndex + 2];
			ro[offsIndex + 2] = ro[offsIndex + 1];
			ro[offsIndex + 1] = ro[offsIndex + 0];
			ro[3] = offset2;
			if ( add ) lastOffset = offset2;
			offsIdx += offsIndex == 3 ? 1 : 0;

			if ( (uint)offset2 < (uint)(dstStart - dst) ) return F();
			int copyfrom = dst + offset2;
			if ( matchlen != 15 )
			{
				W64( dst, U64( copyfrom ) );
				W64( dst + 8, U64( copyfrom + 8 ) );
				dst += (int)matchlen + 2;
			}
			else
			{
				if ( lenIdx >= lenArr.Length ) return F();
				matchlen = (uint)(14 + lenArr[lenIdx++]);
				if ( matchlen > (uint)(dstEnd - dst) ) return F();
				W64( dst, U64( copyfrom ) );
				W64( dst + 8, U64( copyfrom + 8 ) );
				W64( dst + 16, U64( copyfrom + 16 ) );
				do
				{
					W64( dst + 24, U64( copyfrom + 24 ) );
					matchlen -= 8; dst += 8; copyfrom += 8;
				} while ( matchlen > 24 );
				dst += (int)matchlen;
			}
		}

		if ( offsIdx != offsEnd || lenIdx != lenEnd ) return F();
		uint finalLen = (uint)(dstEnd - dst);
		if ( finalLen != (uint)(litEnd - lit) ) return F();

		if ( add )
		{
			while ( finalLen >= 8 ) { CopyAdd( dst, lit, dst + lastOffset ); dst += 8; lit += 8; finalLen -= 8; }
			while ( finalLen > 0 ) { m[dst] = (byte)(m[lit++] + m[dst + lastOffset]); dst++; finalLen--; }
		}
		else
		{
			Move( lit, dst, (int)finalLen );
		}
		return true;
	}

	int DecodeQuantumKraken( int dst, int dstEnd, int dstStart, int src, int srcEnd, int scratch, int scratchEnd )
	{
		int srcIn = src;
		while ( dstEnd - dst != 0 )
		{
			int dstCount = Math.Min( dstEnd - dst, 0x20000 );
			if ( srcEnd - src < 4 ) return FI();
			int chunkhdr = m[src + 2] | m[src + 1] << 8 | m[src] << 16;
			int srcUsed;
			if ( (chunkhdr & 0x800000) == 0 )
			{
				int o = dst;
				srcUsed = DecodeBytes( ref o, src, srcEnd, out int written, dstCount, false, scratch, scratchEnd );
				if ( srcUsed < 0 || written != dstCount ) return FI();
				if ( o != dst ) Move( o, dst, dstCount );
			}
			else
			{
				src += 3;
				srcUsed = chunkhdr & 0x7FFFF;
				int mode = (chunkhdr >> 19) & 0xF;
				if ( srcEnd - src < srcUsed ) return FI();
				if ( srcUsed < dstCount )
				{
					int usage = Math.Min( Math.Min( 3 * dstCount + 32 + 0xd000, 0x6C000 ), scratchEnd - scratch );
					if ( usage < KrakenTableSize ) return FI();
					var lz = new KrakenLz();
					if ( !KrakenReadLzTable( mode, src, src + srcUsed, dst, dstCount, dst - dstStart, scratch + KrakenTableSize, scratch + usage, lz ) ) return FI();
					if ( !KrakenProcessLzRuns( mode, dst, dstCount, dst - dstStart, lz ) ) return FI();
				}
				else if ( srcUsed > dstCount || mode != 0 ) return FI();
				else Move( src, dst, dstCount );
			}
			src += srcUsed;
			dst += dstCount;
		}
		return src - srcIn;
	}

	// =====================================================================================
	// Mermaid / Selkie (decoder type 10)
	// =====================================================================================
	sealed class MermaidLz
	{
		public int cmd, cmdEnd, length, lit, litEnd, off16, off16End, off32, off32End, off32_1, off32_2;
		public uint off32Size1, off32Size2, cmd2Offs, cmd2OffsEnd;
	}

	int MermaidDecodeFarOffsets( int src, int srcEnd, int output, uint outputSize, long offset )
	{
		int cur = src;
		if ( offset < 0xC00000 - 1 )
		{
			for ( uint i = 0; i != outputSize; i++ )
			{
				if ( srcEnd - cur < 3 ) return -1;
				uint off = (uint)(m[cur] | m[cur + 1] << 8 | m[cur + 2] << 16);
				cur += 3;
				W32( output + (int)i * 4, off );
				if ( off > offset ) return -1;
			}
			return cur - src;
		}
		for ( uint i = 0; i != outputSize; i++ )
		{
			if ( srcEnd - cur < 3 ) return -1;
			uint off = (uint)(m[cur] | m[cur + 1] << 8 | m[cur + 2] << 16);
			cur += 3;
			if ( off >= 0xc00000 )
			{
				if ( cur == srcEnd ) return -1;
				off += (uint)m[cur++] << 22;
			}
			W32( output + (int)i * 4, off );
			if ( off > offset ) return -1;
		}
		return cur - src;
	}

	bool MermaidReadLzTable( int mode, int src, int srcEnd, int dst, int dstSize, long offset, int scratch, int scratchEnd, MermaidLz lz )
	{
		int n, decodeCount;
		if ( mode > 1 ) return F();
		if ( srcEnd - src < 10 ) return F();
		if ( offset == 0 )
		{
			W64( dst, U64( src ) );
			dst += 8;
			src += 8;
		}

		int o = scratch;
		n = DecodeBytes( ref o, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, dstSize ), false, scratch, scratchEnd );
		if ( n < 0 ) return F();
		src += n;
		lz.lit = o; lz.litEnd = o + decodeCount;
		scratch += decodeCount;

		o = scratch;
		n = DecodeBytes( ref o, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, dstSize ), false, scratch, scratchEnd );
		if ( n < 0 ) return F();
		src += n;
		lz.cmd = o; lz.cmdEnd = o + decodeCount;
		scratch += decodeCount;

		lz.cmd2OffsEnd = (uint)decodeCount;
		if ( dstSize <= 0x10000 ) lz.cmd2Offs = (uint)decodeCount;
		else
		{
			if ( srcEnd - src < 2 ) return F();
			lz.cmd2Offs = U16( src );
			src += 2;
			if ( lz.cmd2Offs > lz.cmd2OffsEnd ) return F();
		}

		if ( srcEnd - src < 2 ) return F();
		int off16Count = (int)U16( src );
		if ( off16Count == 0xffff )
		{
			src += 2;
			int hi = scratch;
			n = DecodeBytes( ref hi, src, srcEnd, out int hiCount, Math.Min( scratchEnd - scratch, dstSize >> 1 ), false, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			scratch += hiCount;

			int lo = scratch;
			n = DecodeBytes( ref lo, src, srcEnd, out int loCount, Math.Min( scratchEnd - scratch, dstSize >> 1 ), false, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			scratch += loCount;

			if ( loCount != hiCount ) return F();
			scratch = (scratch + 1) & ~1;
			lz.off16 = scratch;
			if ( scratch + loCount * 2 > scratchEnd ) return F();
			scratch += loCount * 2;
			lz.off16End = scratch;
			for ( int i = 0; i != loCount; i++ )
			{
				m[lz.off16 + i * 2] = m[lo + i];
				m[lz.off16 + i * 2 + 1] = m[hi + i];
			}
		}
		else
		{
			lz.off16 = src + 2;
			src += 2 + off16Count * 2;
			lz.off16End = src;
		}

		if ( srcEnd - src < 3 ) return F();
		uint tmp = (uint)(m[src] | m[src + 1] << 8 | m[src + 2] << 16);
		src += 3;

		if ( tmp != 0 )
		{
			uint size1 = tmp >> 12, size2 = tmp & 0xFFF;
			if ( size1 == 4095 )
			{
				if ( srcEnd - src < 2 ) return F();
				size1 = U16( src ); src += 2;
			}
			if ( size2 == 4095 )
			{
				if ( srcEnd - src < 2 ) return F();
				size2 = U16( src ); src += 2;
			}
			lz.off32Size1 = size1; lz.off32Size2 = size2;
			if ( (long)scratch + 4L * (size2 + size1) + 64 > scratchEnd ) return F();
			scratch = (scratch + 3) & ~3;
			lz.off32_1 = scratch;
			scratch += (int)size1 * 4;
			FillM( scratch, 32, 0 );
			scratch += 32;
			lz.off32_2 = scratch;
			scratch += (int)size2 * 4;
			FillM( scratch, 32, 0 );
			scratch += 32;

			n = MermaidDecodeFarOffsets( src, srcEnd, lz.off32_1, lz.off32Size1, offset );
			if ( n < 0 ) return F();
			src += n;
			n = MermaidDecodeFarOffsets( src, srcEnd, lz.off32_2, lz.off32Size2, offset + 0x10000 );
			if ( n < 0 ) return F();
			src += n;
		}
		else
		{
			if ( scratchEnd - scratch < 32 ) return F();
			lz.off32Size1 = 0; lz.off32Size2 = 0;
			lz.off32_1 = scratch; lz.off32_2 = scratch;
			FillM( scratch, 32, 0 );
		}
		lz.length = src;
		return true;
	}

	/// <summary>Runs one Mermaid mode-0/1 sub-chunk. Returns the length-stream index on success, or -1.</summary>
	int MermaidMode( bool add, int dst, int dstSize, int srcEnd, MermaidLz lz, ref int savedDist, int startoff )
	{
		int dstEnd = dst + dstSize;
		int cmdStream = lz.cmd, cmdEnd = lz.cmdEnd;
		int lengthStream = lz.length;
		int lit = lz.lit, litEnd = lz.litEnd;
		int off16 = lz.off16, off16End = lz.off16End;
		int off32 = lz.off32, off32End = lz.off32End;
		long recent = savedDist;
		int dstBegin = dst;
		dst += startoff;

		while ( cmdStream < cmdEnd )
		{
			uint cmd = m[cmdStream++];
			if ( cmd >= 24 )
			{
				int newDist = (int)U16( off16 );
				uint litlen = cmd & 7;
				if ( add ) CopyAdd( dst, lit, dst + (int)recent ); else W64( dst, U64( lit ) );
				dst += (int)litlen;
				lit += (int)litlen;
				if ( (cmd & 0x80) == 0 ) { recent = -newDist; off16 += 2; }
				int match = dst + (int)recent;
				W64( dst, U64( match ) );
				W64( dst + 8, U64( match + 8 ) );
				dst += (int)((cmd >> 3) & 0xF);
			}
			else if ( cmd > 2 )
			{
				int length = (int)cmd + 5;
				if ( off32 == off32End ) return -1;
				int match = dstBegin - (int)U32( off32 );
				off32 += 4;
				recent = match - dst;
				if ( dstEnd - dst < length ) return -1;
				W64( dst, U64( match ) );
				W64( dst + 8, U64( match + 8 ) );
				W64( dst + 16, U64( match + 16 ) );
				W64( dst + 24, U64( match + 24 ) );
				dst += length;
			}
			else if ( cmd == 0 )
			{
				if ( srcEnd - lengthStream == 0 ) return -1;
				int length = m[lengthStream];
				if ( length > 251 )
				{
					if ( srcEnd - lengthStream < 3 ) return -1;
					length += (int)U16( lengthStream + 1 ) * 4;
					lengthStream += 2;
				}
				lengthStream += 1;
				length += 64;
				if ( dstEnd - dst < length || litEnd - lit < length ) return -1;
				do
				{
					if ( add )
					{
						CopyAdd( dst, lit, dst + (int)recent );
						CopyAdd( dst + 8, lit + 8, dst + (int)recent + 8 );
					}
					else
					{
						W64( dst, U64( lit ) );
						W64( dst + 8, U64( lit + 8 ) );
					}
					dst += 16; lit += 16; length -= 16;
				} while ( length > 0 );
				dst += length;
				lit += length;
			}
			else if ( cmd == 1 )
			{
				if ( srcEnd - lengthStream == 0 ) return -1;
				int length = m[lengthStream];
				if ( length > 251 )
				{
					if ( srcEnd - lengthStream < 3 ) return -1;
					length += (int)U16( lengthStream + 1 ) * 4;
					lengthStream += 2;
				}
				lengthStream += 1;
				length += 91;
				if ( off16 == off16End ) return -1;
				int match = dst - (int)U16( off16 );
				off16 += 2;
				recent = match - dst;
				do
				{
					W64( dst, U64( match ) );
					W64( dst + 8, U64( match + 8 ) );
					dst += 16; match += 16; length -= 16;
				} while ( length > 0 );
				dst += length;
			}
			else
			{
				if ( srcEnd - lengthStream == 0 ) return -1;
				int length = m[lengthStream];
				if ( length > 251 )
				{
					if ( srcEnd - lengthStream < 3 ) return -1;
					length += (int)U16( lengthStream + 1 ) * 4;
					lengthStream += 2;
				}
				lengthStream += 1;
				length += 29;
				if ( off32 == off32End ) return -1;
				int match = dstBegin - (int)U32( off32 );
				off32 += 4;
				recent = match - dst;
				do
				{
					W64( dst, U64( match ) );
					W64( dst + 8, U64( match + 8 ) );
					dst += 16; match += 16; length -= 16;
				} while ( length > 0 );
				dst += length;
			}
		}

		int rem = dstEnd - dst;
		if ( add )
		{
			while ( rem >= 8 ) { CopyAdd( dst, lit, dst + (int)recent ); dst += 8; lit += 8; rem -= 8; }
			while ( rem > 0 ) { m[dst] = (byte)(m[lit++] + m[dst + (int)recent]); dst++; rem--; }
		}
		else
		{
			while ( rem >= 8 ) { W64( dst, U64( lit ) ); dst += 8; lit += 8; rem -= 8; }
			while ( rem > 0 ) { m[dst++] = m[lit++]; rem--; }
		}

		savedDist = (int)recent;
		lz.length = lengthStream;
		lz.off16 = off16;
		lz.lit = lit;
		return lengthStream;
	}

	bool MermaidProcessLzRuns( int mode, int srcEnd, int dst, int dstSize, long offset, MermaidLz lz )
	{
		int savedDist = -8;
		int srcCur = -1;
		for ( int iteration = 0; iteration != 2; iteration++ )
		{
			int cur = Math.Min( dstSize, 0x10000 );
			if ( iteration == 0 )
			{
				lz.off32 = lz.off32_1;
				lz.off32End = lz.off32_1 + (int)lz.off32Size1 * 16;
				lz.cmdEnd = lz.cmd + (int)lz.cmd2Offs;
			}
			else
			{
				lz.off32 = lz.off32_2;
				lz.off32End = lz.off32_2 + (int)lz.off32Size2 * 16;
				lz.cmdEnd = lz.cmd + (int)lz.cmd2OffsEnd;
				lz.cmd += (int)lz.cmd2Offs;
			}
			srcCur = MermaidMode( mode == 0, dst, cur, srcEnd, lz, ref savedDist, offset == 0 && iteration == 0 ? 8 : 0 );
			if ( srcCur < 0 ) return F();
			dst += cur;
			dstSize -= cur;
			if ( dstSize == 0 ) break;
		}
		return srcCur == srcEnd ? true : F();
	}

	int DecodeQuantumMermaid( int dst, int dstEnd, int dstStart, int src, int srcEnd, int temp, int tempEnd )
	{
		int srcIn = src;
		while ( dstEnd - dst != 0 )
		{
			int dstCount = Math.Min( dstEnd - dst, 0x20000 );
			if ( srcEnd - src < 4 ) return FI();
			int chunkhdr = m[src + 2] | m[src + 1] << 8 | m[src] << 16;
			int srcUsed;
			if ( (chunkhdr & 0x800000) == 0 )
			{
				int o = dst;
				srcUsed = DecodeBytes( ref o, src, srcEnd, out int written, dstCount, false, temp, tempEnd );
				if ( srcUsed < 0 || written != dstCount ) return FI();
				if ( o != dst ) Move( o, dst, dstCount );
			}
			else
			{
				src += 3;
				srcUsed = chunkhdr & 0x7FFFF;
				int mode = (chunkhdr >> 19) & 0xF;
				if ( srcEnd - src < srcUsed ) return FI();
				if ( srcUsed < dstCount )
				{
					int usage = Math.Min( 2 * dstCount + 32, 0x40000 );
					var lz = new MermaidLz();
					if ( !MermaidReadLzTable( mode, src, src + srcUsed, dst, dstCount, dst - dstStart, temp + MermaidTableSize, temp + usage, lz ) ) return FI();
					if ( !MermaidProcessLzRuns( mode, src + srcUsed, dst, dstCount, dst - dstStart, lz ) ) return FI();
				}
				else if ( srcUsed > dstCount || mode != 0 ) return FI();
				else Move( src, dst, dstCount );
			}
			src += srcUsed;
			dst += dstCount;
		}
		return src - srcIn;
	}
}

// GPL-3.0-or-later. Safe-code (no pointers) port of the Leviathan path of ooz (https://github.com/powzix/ooz),
// Copyright (C) 2016 Powzix. All "pointers" are indices into one managed byte[] arena.
using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Apex.Oodle;

internal struct BitReader
{
	public byte[] m;
	public int p, pEnd;
	public uint bits;
	public int bitpos;

	public void Refill()
	{
		while ( bitpos > 0 )
		{
			bits |= (uint)(p < pEnd ? m[p] : 0) << bitpos;
			bitpos -= 8;
			p++;
		}
	}

	public void RefillBackwards()
	{
		while ( bitpos > 0 )
		{
			p--;
			bits |= (uint)(p >= pEnd ? m[p] : 0) << bitpos;
			bitpos -= 8;
		}
	}

	public int ReadBit() { Refill(); return ReadBitNoRefill(); }
	public int ReadBitNoRefill() { int r = (int)(bits >> 31); bits <<= 1; bitpos++; return r; }
	public int ReadBitsNoRefill( int n ) { int r = (int)(bits >> (32 - n)); bits <<= n; bitpos += n; return r; }
	public int ReadBitsNoRefillZero( int n ) { int r = (int)(bits >> 1 >> (31 - n)); bits <<= n; bitpos += n; return r; }

	public uint ReadMoreThan24Bits( int n )
	{
		uint rv;
		if ( n <= 24 ) rv = (uint)ReadBitsNoRefillZero( n );
		else
		{
			rv = (uint)ReadBitsNoRefill( 24 ) << (n - 24);
			Refill();
			rv += (uint)ReadBitsNoRefill( n - 24 );
		}
		Refill();
		return rv;
	}

	public uint ReadMoreThan24BitsB( int n )
	{
		uint rv;
		if ( n <= 24 ) rv = (uint)ReadBitsNoRefillZero( n );
		else
		{
			rv = (uint)ReadBitsNoRefill( 24 ) << (n - 24);
			RefillBackwards();
			rv += (uint)ReadBitsNoRefill( n - 24 );
		}
		RefillBackwards();
		return rv;
	}

	public uint ReadDistance( uint v )
	{
		uint w, mk, n, rv;
		if ( v < 0xF0 )
		{
			n = (v >> 4) + 4;
			w = BitOperations.RotateLeft( bits | 1, (int)n );
			bitpos += (int)n;
			mk = (2u << (int)n) - 1;
			bits = w & ~mk;
			rv = ((w & mk) << 4) + (v & 0xF) - 248;
		}
		else
		{
			n = v - 0xF0 + 4;
			w = BitOperations.RotateLeft( bits | 1, (int)n );
			bitpos += (int)n;
			mk = (2u << (int)n) - 1;
			bits = w & ~mk;
			rv = 8322816 + ((w & mk) << 12);
			Refill();
			rv += bits >> 20;
			bitpos += 12;
			bits <<= 12;
		}
		Refill();
		return rv;
	}

	public uint ReadDistanceB( uint v )
	{
		uint w, mk, n, rv;
		if ( v < 0xF0 )
		{
			n = (v >> 4) + 4;
			w = BitOperations.RotateLeft( bits | 1, (int)n );
			bitpos += (int)n;
			mk = (2u << (int)n) - 1;
			bits = w & ~mk;
			rv = ((w & mk) << 4) + (v & 0xF) - 248;
		}
		else
		{
			n = v - 0xF0 + 4;
			w = BitOperations.RotateLeft( bits | 1, (int)n );
			bitpos += (int)n;
			mk = (2u << (int)n) - 1;
			bits = w & ~mk;
			rv = 8322816 + ((w & mk) << 12);
			RefillBackwards();
			rv += bits >> (32 - 12);
			bitpos += 12;
			bits <<= 12;
		}
		RefillBackwards();
		return rv;
	}

	public bool ReadLength( out uint v )
	{
		v = 0;
		int n = BitOperations.LeadingZeroCount( bits );
		if ( n > 12 ) return false;
		bitpos += n; bits <<= n;
		Refill();
		n += 7;
		bitpos += n;
		v = (bits >> (32 - n)) - 64;
		bits <<= n;
		Refill();
		return true;
	}

	public bool ReadLengthB( out uint v )
	{
		v = 0;
		int n = BitOperations.LeadingZeroCount( bits );
		if ( n > 12 ) return false;
		bitpos += n; bits <<= n;
		RefillBackwards();
		n += 7;
		bitpos += n;
		v = (bits >> (32 - n)) - 64;
		bits <<= n;
		RefillBackwards();
		return true;
	}
}

internal static class OodleTables
{
	public static readonly uint[] Bitmasks = BuildBitmasks();
	static uint[] BuildBitmasks() { var r = new uint[32]; for ( int i = 0; i < 32; i++ ) r[i] = i == 31 ? 0xffffffffu : (1u << (i + 1)) - 1; return r; }

	public static readonly int[] Rev11 = BuildRev11();
	static int[] BuildRev11()
	{
		var r = new int[2048];
		for ( int i = 0; i < 2048; i++ )
		{
			int v = 0;
			for ( int b = 0; b < 11; b++ ) if ( (i & (1 << b)) != 0 ) v |= 1 << (10 - b);
			r[i] = v;
		}
		return r;
	}
}

/// <summary>One Leviathan decoder instance. Not thread safe; holds a reusable arena.</summary>
internal sealed partial class OodleDecoder
{
	public const int BlockSize = 0x1000000;
	const int ScratchSize = 0x6C000;
	const int LzTableSize = 376; // sizeof(LeviathanLzTable) in the reference build; keeps scratch limits identical
	const int Pad = 256;

	public static int LastFailLine;
	static bool F( [CallerLineNumber] int line = 0 ) { LastFailLine = line; return false; }
	static int FI( [CallerLineNumber] int line = 0 ) { LastFailLine = line; return -1; }

	byte[] m;
	int srcBase, outBase, scratchBase;
	int srcCap;

	// reusable work areas (the reference uses stack arrays)
	readonly byte[] revLen = new byte[2048], revSym = new byte[2048];
	readonly byte[] lenLut = new byte[2048 + 16], symLut = new byte[2048 + 16];
	readonly byte[] syms = new byte[1280];
	readonly uint[] codePrefix = new uint[12];
	static readonly uint[] CodePrefixOrg = { 0x0, 0x0, 0x2, 0x6, 0xE, 0x1E, 0x3E, 0x7E, 0xFE, 0x1FE, 0x2FE, 0x3FE };
	readonly byte[] codeLen = new byte[600];
	readonly byte[] rice = new byte[600];
	readonly HuffRange[] ranges = new HuffRange[140];
	readonly uint[] tansA_dummy = new uint[1];
	readonly byte[] tansA = new byte[256];
	readonly uint[] tansB = new uint[256];
	int tansAUsed, tansBUsed;
	readonly TansLutEnt[] lut = new TansLutEnt[4096 + 16];
	readonly int[] offsArr = new int[0x30000], lenArr = new int[0x30000];
	readonly uint[] u32LenBuf = new uint[516];
	readonly int[] recentOffs = new int[24];

	struct HuffRange { public ushort symbol, num; }
	struct TansLutEnt { public uint x; public byte bitsX; public byte symbol; public ushort w; }
	struct HuffReader
	{
		public int output, outputEnd;
		public int src, srcMid, srcEnd, srcMidOrg;
		public int srcBitpos, srcMidBitpos, srcEndBitpos;
		public uint srcBits, srcMidBits, srcEndBits;
	}
	sealed class LzTable
	{
		public int offsStreamSize, lenStreamSize, litStreamTotal, cmdStream = -1, cmdStreamSize;
		public readonly int[] lit = new int[16], litSize = new int[16];
		public readonly int[] multiCmdPtr = new int[8], multiCmdEnd = new int[8];
		public bool multi;
	}

	// ---- arena access ----
	uint U32( int i ) => BinaryPrimitives.ReadUInt32LittleEndian( m.AsSpan( i ) );
	uint U16( int i ) => BinaryPrimitives.ReadUInt16LittleEndian( m.AsSpan( i ) );
	ulong U64( int i ) => BinaryPrimitives.ReadUInt64LittleEndian( m.AsSpan( i ) );
	uint U32B( int i ) => BinaryPrimitives.ReadUInt32BigEndian( m.AsSpan( i ) );
	void W64( int i, ulong v ) => BinaryPrimitives.WriteUInt64LittleEndian( m.AsSpan( i ), v );
	void W32( int i, uint v ) => BinaryPrimitives.WriteUInt32LittleEndian( m.AsSpan( i ), v );
	void Move( int from, int to, int len ) { if ( len > 0 ) m.AsSpan( from, len ).CopyTo( m.AsSpan( to, len ) ); }
	void FillM( int at, int len, byte v ) { if ( len > 0 ) m.AsSpan( at, len ).Fill( v ); }
	static int Bsr( uint x ) => 31 - BitOperations.LeadingZeroCount( x );
	static ulong Add8( ulong a, ulong b ) => ((a & 0x7f7f7f7f7f7f7f7ful) + (b & 0x7f7f7f7f7f7f7f7ful)) ^ ((a ^ b) & 0x8080808080808080ul);
	void CopyAdd( int d, int s, int t ) => W64( d, Add8( U64( s ), U64( t ) ) );

	public OodleDecoder()
	{
		srcCap = BlockSize + 0x100000 + Pad;
		srcBase = 0;
		outBase = (srcCap + 15) & ~15;
		scratchBase = (outBase + BlockSize + Pad + 15) & ~15;
		m = new byte[scratchBase + ScratchSize + Pad];
	}

	// =====================================================================================
	// Huffman
	// =====================================================================================
	static int ReadFluff( ref BitReader bits, int numSymbols )
	{
		if ( numSymbols == 256 ) return 0;
		int x = 257 - numSymbols;
		if ( x > numSymbols ) x = numSymbols;
		x *= 2;
		int y = Bsr( (uint)(x - 1) ) + 1;
		uint v = bits.bits >> (32 - y);
		uint z = (uint)((1 << y) - x);
		if ( (v >> 1) >= z )
		{
			bits.bits <<= y; bits.bitpos += y;
			return (int)(v - z);
		}
		bits.bits <<= y - 1; bits.bitpos += y - 1;
		return (int)(v >> 1);
	}

	struct BitReader2 { public int p, pEnd; public uint bitpos; }

	bool DecodeGolombRiceLengths( byte[] dst, int size, ref BitReader2 br )
	{
		int dp = 0;
		int p = br.p, pEnd = br.pEnd;
		int dstEnd = size;
		if ( p >= pEnd ) return F();
		int count = -(int)br.bitpos;
		uint v = (uint)(m[p++] & (255 >> (int)br.bitpos));
		for ( ; ; )
		{
			if ( v == 0 ) count += 8;
			else
			{
				uint x = Tables.RiceValue[v];
				BinaryPrimitives.WriteUInt32LittleEndian( dst.AsSpan( dp ), (uint)count + (x & 0x0f0f0f0f) );
				BinaryPrimitives.WriteUInt32LittleEndian( dst.AsSpan( dp + 4 ), (x >> 4) & 0x0f0f0f0f );
				dp += Tables.RiceLen[v];
				if ( dp >= dstEnd ) break;
				count = (int)(x >> 28);
			}
			if ( p >= pEnd ) return F();
			v = m[p++];
		}
		if ( dp > dstEnd )
		{
			int n = dp - dstEnd;
			do v &= v - 1; while ( --n != 0 );
		}
		int bitpos = 0;
		if ( (v & 1) == 0 )
		{
			p--;
			int q = BitOperations.TrailingZeroCount( v );
			bitpos = 8 - q;
		}
		br.p = p;
		br.bitpos = (uint)bitpos;
		return true;
	}

	bool DecodeGolombRiceBits( byte[] dst, uint size, uint bitcount, ref BitReader2 br )
	{
		if ( bitcount == 0 ) return true;
		int dp = 0;
		int dstEnd = (int)size;
		int p = br.p;
		int bitpos = (int)br.bitpos;
		uint bitsRequired = (uint)bitpos + bitcount * size;
		uint bytesRequired = (bitsRequired + 7) >> 3;
		if ( bytesRequired > br.pEnd - p ) return F();
		br.p = p + (int)(bitsRequired >> 3);
		br.bitpos = bitsRequired & 7;

		ulong bak = BinaryPrimitives.ReadUInt64LittleEndian( dst.AsSpan( dstEnd ) );
		if ( bitcount < 2 )
		{
			do
			{
				ulong bits = (byte)(U32B( p ) >> (24 - bitpos));
				p += 1;
				bits = (bits | (bits << 28)) & 0xF0000000Ful;
				bits = (bits | (bits << 14)) & 0x3000300030003ul;
				bits = (bits | (bits << 7)) & 0x0101010101010101ul;
				BinaryPrimitives.WriteUInt64LittleEndian( dst.AsSpan( dp ), BinaryPrimitives.ReadUInt64LittleEndian( dst.AsSpan( dp ) ) * 2 + BinaryPrimitives.ReverseEndianness( bits ) );
				dp += 8;
			} while ( dp < dstEnd );
		}
		else if ( bitcount == 2 )
		{
			do
			{
				ulong bits = (ushort)(U32B( p ) >> (16 - bitpos));
				p += 2;
				bits = (bits | (bits << 24)) & 0xFF000000FFul;
				bits = (bits | (bits << 12)) & 0xF000F000F000Ful;
				bits = (bits | (bits << 6)) & 0x0303030303030303ul;
				BinaryPrimitives.WriteUInt64LittleEndian( dst.AsSpan( dp ), BinaryPrimitives.ReadUInt64LittleEndian( dst.AsSpan( dp ) ) * 4 + BinaryPrimitives.ReverseEndianness( bits ) );
				dp += 8;
			} while ( dp < dstEnd );
		}
		else
		{
			do
			{
				ulong bits = (U32B( p ) >> (8 - bitpos)) & 0xffffff;
				p += 3;
				bits = (bits | (bits << 20)) & 0xFFF00000FFFul;
				bits = (bits | (bits << 10)) & 0x3F003F003F003Ful;
				bits = (bits | (bits << 5)) & 0x0707070707070707ul;
				BinaryPrimitives.WriteUInt64LittleEndian( dst.AsSpan( dp ), BinaryPrimitives.ReadUInt64LittleEndian( dst.AsSpan( dp ) ) * 8 + BinaryPrimitives.ReverseEndianness( bits ) );
				dp += 8;
			} while ( dp < dstEnd );
		}
		BinaryPrimitives.WriteUInt64LittleEndian( dst.AsSpan( dstEnd ), bak );
		return true;
	}

	int HuffConvertToRanges( int numSymbols, int P, int symlen /*index into codeLen/rice array arg*/, byte[] symArr, ref BitReader bits )
	{
		int numRanges = P >> 1, v, symIdx = 0;
		if ( (P & 1) != 0 )
		{
			bits.Refill();
			v = symArr[symlen++];
			if ( v >= 8 ) return FI();
			symIdx = bits.ReadBitsNoRefill( v + 1 ) + (1 << (v + 1)) - 1;
		}
		int symsUsed = 0;
		for ( int i = 0; i < numRanges; i++ )
		{
			bits.Refill();
			v = symArr[symlen];
			if ( v >= 9 ) return FI();
			int num = bits.ReadBitsNoRefillZero( v ) + (1 << v);
			v = symArr[symlen + 1];
			if ( v >= 8 ) return FI();
			int space = bits.ReadBitsNoRefill( v + 1 ) + (1 << (v + 1)) - 1;
			ranges[i].symbol = (ushort)symIdx;
			ranges[i].num = (ushort)num;
			symsUsed += num;
			symIdx += num + space;
			symlen += 2;
		}
		if ( symIdx >= 256 || symsUsed >= numSymbols || symIdx + numSymbols - symsUsed > 256 ) return FI();
		ranges[numRanges].symbol = (ushort)symIdx;
		ranges[numRanges].num = (ushort)(numSymbols - symsUsed);
		return numRanges + 1;
	}

	int HuffReadCodeLengthsOld( ref BitReader bits )
	{
		if ( bits.ReadBitNoRefill() != 0 )
		{
			int n, sym = 0, codelen, numSymbols = 0;
			int avgBitsX4 = 32;
			int forcedBits = bits.ReadBitsNoRefill( 2 );
			uint thres = 1u << (31 - (int)(20u >> forcedBits));
			bool skipZeros = bits.ReadBit() != 0;
			do
			{
				if ( !skipZeros )
				{
					if ( (bits.bits & 0xff000000) == 0 ) return FI();
					sym += bits.ReadBitsNoRefill( 2 * (BitOperations.LeadingZeroCount( bits.bits ) + 1) ) - 2 + 1;
					if ( sym >= 256 ) break;
				}
				skipZeros = false;
				bits.Refill();
				if ( (bits.bits & 0xff000000) == 0 ) return FI();
				n = bits.ReadBitsNoRefill( 2 * (BitOperations.LeadingZeroCount( bits.bits ) + 1) ) - 2 + 1;
				if ( sym + n > 256 ) return FI();
				bits.Refill();
				numSymbols += n;
				do
				{
					if ( bits.bits < thres ) return FI();
					int lz = BitOperations.LeadingZeroCount( bits.bits );
					int v = bits.ReadBitsNoRefill( lz + forcedBits + 1 ) + ((lz - 1) << forcedBits);
					codelen = (-(v & 1) ^ (v >> 1)) + ((avgBitsX4 + 2) >> 2);
					if ( codelen < 1 || codelen > 11 ) return FI();
					avgBitsX4 = codelen + ((3 * avgBitsX4 + 2) >> 2);
					bits.Refill();
					syms[codePrefix[codelen]++] = (byte)sym++;
				} while ( --n != 0 );
			} while ( sym != 256 );
			return (sym == 256) && (numSymbols >= 2) ? numSymbols : FI();
		}
		else
		{
			int numSymbols = bits.ReadBitsNoRefill( 8 );
			if ( numSymbols == 0 ) return FI();
			if ( numSymbols == 1 ) syms[0] = (byte)bits.ReadBitsNoRefill( 8 );
			else
			{
				int codelenBits = bits.ReadBitsNoRefill( 3 );
				if ( codelenBits > 4 ) return FI();
				for ( int i = 0; i < numSymbols; i++ )
				{
					bits.Refill();
					int sym = bits.ReadBitsNoRefill( 8 );
					int codelen = bits.ReadBitsNoRefillZero( codelenBits ) + 1;
					if ( codelen > 11 ) return FI();
					syms[codePrefix[codelen]++] = (byte)sym;
				}
			}
			return numSymbols;
		}
	}

	int HuffReadCodeLengthsNew( ref BitReader bits )
	{
		int forcedBits = bits.ReadBitsNoRefill( 2 );
		int numSymbols = bits.ReadBitsNoRefill( 8 ) + 1;
		int fluff = ReadFluff( ref bits, numSymbols );

		BitReader2 br2;
		br2.bitpos = (uint)((bits.bitpos - 24) & 7);
		br2.pEnd = bits.pEnd;
		br2.p = bits.p - ((24 - bits.bitpos + 7) >> 3);

		if ( !DecodeGolombRiceLengths( codeLen, numSymbols + fluff, ref br2 ) ) return FI();
		Array.Clear( codeLen, numSymbols + fluff, 16 );
		if ( !DecodeGolombRiceBits( codeLen, (uint)numSymbols, (uint)forcedBits, ref br2 ) ) return FI();

		bits.bitpos = 24;
		bits.p = br2.p;
		bits.bits = 0;
		bits.Refill();
		bits.bits <<= (int)br2.bitpos;
		bits.bitpos += (int)br2.bitpos;

		uint runningSum = 0x1e;
		for ( int i = 0; i < numSymbols; i++ )
		{
			int v = codeLen[i];
			v = -(v & 1) ^ (v >> 1);
			codeLen[i] = (byte)(v + (int)(runningSum >> 2) + 1);
			if ( codeLen[i] < 1 || codeLen[i] > 11 ) return FI();
			runningSum += (uint)v;
		}

		int nr = HuffConvertToRanges( numSymbols, fluff, numSymbols, codeLen, ref bits );
		if ( nr <= 0 ) return FI();

		int cp = 0;
		for ( int i = 0; i < nr; i++ )
		{
			int sym = ranges[i].symbol;
			int n = ranges[i].num;
			do { syms[codePrefix[codeLen[cp++]]++] = (byte)sym++; } while ( --n != 0 );
		}
		return numSymbols;
	}

	bool HuffMakeLut()
	{
		uint currslot = 0;
		for ( uint i = 1; i < 11; i++ )
		{
			uint start = CodePrefixOrg[i];
			uint count = codePrefix[i] - start;
			if ( count != 0 )
			{
				uint stepsize = 1u << (int)(11 - i);
				uint numToSet = count << (int)(11 - i);
				if ( currslot + numToSet > 2048 ) return F();
				lenLut.AsSpan( (int)currslot, (int)numToSet ).Fill( (byte)i );
				int p = (int)currslot;
				for ( uint j = 0; j != count; j++, p += (int)stepsize )
					symLut.AsSpan( p, (int)stepsize ).Fill( syms[start + j] );
				currslot += numToSet;
			}
		}
		if ( codePrefix[11] - CodePrefixOrg[11] != 0 )
		{
			uint numToSet = codePrefix[11] - CodePrefixOrg[11];
			if ( currslot + numToSet > 2048 ) return F();
			lenLut.AsSpan( (int)currslot, (int)numToSet ).Fill( 11 );
			syms.AsSpan( (int)CodePrefixOrg[11], (int)numToSet ).CopyTo( symLut.AsSpan( (int)currslot ) );
			currslot += numToSet;
		}
		return currslot == 2048;
	}

	bool DecodeBytesCore( ref HuffReader hr )
	{
		int src = hr.src; uint srcBits = hr.srcBits; int srcBitpos = hr.srcBitpos;
		int srcMid = hr.srcMid; uint srcMidBits = hr.srcMidBits; int srcMidBitpos = hr.srcMidBitpos;
		int srcEnd = hr.srcEnd; uint srcEndBits = hr.srcEndBits; int srcEndBitpos = hr.srcEndBitpos;
		int k, n;
		int dst = hr.output; int dstEnd = hr.outputEnd;
		byte[] bl = revLen, bs = revSym;

		if ( src > srcMid ) return F();

		if ( hr.srcEnd - srcMid >= 4 && dstEnd - dst >= 6 )
		{
			dstEnd -= 5;
			srcEnd -= 4;
			while ( dst < dstEnd && src <= srcMid && srcMid <= srcEnd )
			{
				srcBits |= U32( src ) << srcBitpos;
				src += (31 - srcBitpos) >> 3;
				srcEndBits |= U32B( srcEnd ) << srcEndBitpos;
				srcEnd -= (31 - srcEndBitpos) >> 3;
				srcMidBits |= U32( srcMid ) << srcMidBitpos;
				srcMid += (31 - srcMidBitpos) >> 3;
				srcBitpos |= 0x18; srcEndBitpos |= 0x18; srcMidBitpos |= 0x18;

				k = (int)(srcBits & 0x7FF); n = bl[k]; srcBits >>= n; srcBitpos -= n; m[dst] = bs[k];
				k = (int)(srcEndBits & 0x7FF); n = bl[k]; srcEndBits >>= n; srcEndBitpos -= n; m[dst + 1] = bs[k];
				k = (int)(srcMidBits & 0x7FF); n = bl[k]; srcMidBits >>= n; srcMidBitpos -= n; m[dst + 2] = bs[k];
				k = (int)(srcBits & 0x7FF); n = bl[k]; srcBits >>= n; srcBitpos -= n; m[dst + 3] = bs[k];
				k = (int)(srcEndBits & 0x7FF); n = bl[k]; srcEndBits >>= n; srcEndBitpos -= n; m[dst + 4] = bs[k];
				k = (int)(srcMidBits & 0x7FF); n = bl[k]; srcMidBits >>= n; srcMidBitpos -= n; m[dst + 5] = bs[k];
				dst += 6;
			}
			dstEnd += 5;
			src -= srcBitpos >> 3; srcBitpos &= 7;
			srcEnd += 4 + (srcEndBitpos >> 3); srcEndBitpos &= 7;
			srcMid -= srcMidBitpos >> 3; srcMidBitpos &= 7;
		}
		for ( ; ; )
		{
			if ( dst >= dstEnd ) break;
			if ( srcMid - src <= 1 )
			{
				if ( srcMid - src == 1 ) srcBits |= (uint)m[src] << srcBitpos;
			}
			else srcBits |= U16( src ) << srcBitpos;
			k = (int)(srcBits & 0x7FF);
			n = bl[k];
			srcBitpos -= n;
			srcBits >>= n;
			m[dst++] = bs[k];
			src += (7 - srcBitpos) >> 3;
			srcBitpos &= 7;

			if ( dst < dstEnd )
			{
				if ( srcEnd - srcMid <= 1 )
				{
					if ( srcEnd - srcMid == 1 )
					{
						srcEndBits |= (uint)m[srcMid] << srcEndBitpos;
						srcMidBits |= (uint)m[srcMid] << srcMidBitpos;
					}
				}
				else
				{
					uint v = U16( srcEnd - 2 );
					srcEndBits |= (((v >> 8) | (v << 8)) & 0xffff) << srcEndBitpos;
					srcMidBits |= U16( srcMid ) << srcMidBitpos;
				}
				n = bl[srcEndBits & 0x7FF];
				m[dst++] = bs[srcEndBits & 0x7FF];
				srcEndBitpos -= n;
				srcEndBits >>= n;
				srcEnd -= (7 - srcEndBitpos) >> 3;
				srcEndBitpos &= 7;
				if ( dst < dstEnd )
				{
					n = bl[srcMidBits & 0x7FF];
					m[dst++] = bs[srcMidBits & 0x7FF];
					srcMidBitpos -= n;
					srcMidBits >>= n;
					srcMid += (7 - srcMidBitpos) >> 3;
					srcMidBitpos &= 7;
				}
			}
			if ( src > srcMid || srcMid > srcEnd ) return F();
		}
		return src == hr.srcMidOrg && srcEnd == srcMid;
	}

	int DecodeBytesType12( int src, int srcSize, int output, int outputSize, int type )
	{
		BitReader bits;
		int srcEnd = src + srcSize;
		bits.m = m;
		bits.bitpos = 24; bits.bits = 0; bits.p = src; bits.pEnd = srcEnd;
		bits.Refill();

		Array.Copy( CodePrefixOrg, codePrefix, 12 );
		int numSyms;
		if ( bits.ReadBitNoRefill() == 0 ) numSyms = HuffReadCodeLengthsOld( ref bits );
		else if ( bits.ReadBitNoRefill() == 0 ) numSyms = HuffReadCodeLengthsNew( ref bits );
		else return FI();

		if ( numSyms < 1 ) return FI();
		src = bits.p - ((24 - bits.bitpos) / 8);

		if ( numSyms == 1 )
		{
			FillM( output, outputSize, syms[0] );
			return src - srcEnd;
		}

		if ( !HuffMakeLut() ) return FI();
		var rev = OodleTables.Rev11;
		for ( int i = 0; i < 2048; i++ ) { revLen[rev[i]] = lenLut[i]; revSym[rev[i]] = symLut[i]; }

		HuffReader hr = default;
		if ( type == 1 )
		{
			if ( src + 3 > srcEnd ) return FI();
			int splitMid = (int)U16( src );
			src += 2;
			hr.output = output; hr.outputEnd = output + outputSize;
			hr.src = src; hr.srcEnd = srcEnd;
			hr.srcMidOrg = hr.srcMid = src + splitMid;
			if ( !DecodeBytesCore( ref hr ) ) return FI();
		}
		else
		{
			if ( src + 6 > srcEnd ) return FI();
			int halfOutputSize = (outputSize + 1) >> 1;
			int splitMid = (int)(U32( src ) & 0xFFFFFF);
			src += 3;
			if ( splitMid > (srcEnd - src) ) return FI();
			int srcMid = src + splitMid;
			int splitLeft = (int)U16( src );
			src += 2;
			if ( srcMid - src < splitLeft + 2 || srcEnd - srcMid < 3 ) return FI();
			int splitRight = (int)U16( srcMid );
			if ( srcEnd - (srcMid + 2) < splitRight + 2 ) return FI();

			hr = default;
			hr.output = output; hr.outputEnd = output + halfOutputSize;
			hr.src = src; hr.srcEnd = srcMid;
			hr.srcMidOrg = hr.srcMid = src + splitLeft;
			if ( !DecodeBytesCore( ref hr ) ) return FI();

			hr = default;
			hr.output = output + halfOutputSize; hr.outputEnd = output + outputSize;
			hr.src = srcMid + 2; hr.srcEnd = srcEnd;
			hr.srcMidOrg = hr.srcMid = srcMid + 2 + splitRight;
			if ( !DecodeBytesCore( ref hr ) ) return FI();
		}
		return srcSize;
	}

	// =====================================================================================
	// chunk framing
	// =====================================================================================
	int GetBlockSize( int src, int srcEnd, out int destSize, int destCapacity )
	{
		destSize = 0;
		int srcOrg = src;
		int srcSize, dstSize;
		if ( srcEnd - src < 2 ) return FI();
		int chunkType = (m[src] >> 4) & 0x7;
		if ( chunkType == 0 )
		{
			if ( m[src] >= 0x80 ) { srcSize = ((m[src] << 8) | m[src + 1]) & 0xFFF; src += 2; }
			else
			{
				if ( srcEnd - src < 3 ) return FI();
				srcSize = (m[src] << 16) | (m[src + 1] << 8) | m[src + 2];
				if ( (srcSize & ~0x3ffff) != 0 ) return FI();
				src += 3;
			}
			if ( srcSize > destCapacity || srcEnd - src < srcSize ) return FI();
			destSize = srcSize;
			return src + srcSize - srcOrg;
		}
		if ( chunkType >= 6 ) return FI();
		if ( m[src] >= 0x80 )
		{
			if ( srcEnd - src < 3 ) return FI();
			uint bits = (uint)((m[src] << 16) | (m[src + 1] << 8) | m[src + 2]);
			srcSize = (int)(bits & 0x3ff);
			dstSize = srcSize + (int)((bits >> 10) & 0x3ff) + 1;
			src += 3;
		}
		else
		{
			if ( srcEnd - src < 5 ) return FI();
			uint bits = ((uint)m[src + 1] << 24) | ((uint)m[src + 2] << 16) | ((uint)m[src + 3] << 8) | m[src + 4];
			srcSize = (int)(bits & 0x3ffff);
			dstSize = (int)((((bits >> 18) | ((uint)m[src] << 14)) & 0x3FFFF) + 1);
			if ( srcSize >= dstSize ) return FI();
			src += 5;
		}
		if ( srcEnd - src < srcSize || dstSize > destCapacity ) return FI();
		destSize = dstSize;
		return srcSize;
	}

	int DecodeBytes( ref int output, int src, int srcEnd, out int decodedSize, int outputSize, bool forceMemmove, int scratch, int scratchEnd )
	{
		decodedSize = 0;
		int srcOrg = src;
		int srcSize, dstSize;
		if ( srcEnd - src < 2 ) return FI();
		int chunkType = (m[src] >> 4) & 0x7;
		if ( chunkType == 0 )
		{
			if ( m[src] >= 0x80 ) { srcSize = ((m[src] << 8) | m[src + 1]) & 0xFFF; src += 2; }
			else
			{
				if ( srcEnd - src < 3 ) return FI();
				srcSize = (m[src] << 16) | (m[src + 1] << 8) | m[src + 2];
				if ( (srcSize & ~0x3ffff) != 0 ) return FI();
				src += 3;
			}
			if ( srcSize > outputSize || srcEnd - src < srcSize ) return FI();
			decodedSize = srcSize;
			if ( forceMemmove ) Move( src, output, srcSize );
			else output = src;
			return src + srcSize - srcOrg;
		}
		if ( m[src] >= 0x80 )
		{
			if ( srcEnd - src < 3 ) return FI();
			uint bits = (uint)((m[src] << 16) | (m[src + 1] << 8) | m[src + 2]);
			srcSize = (int)(bits & 0x3ff);
			dstSize = srcSize + (int)((bits >> 10) & 0x3ff) + 1;
			src += 3;
		}
		else
		{
			if ( srcEnd - src < 5 ) return FI();
			uint bits = ((uint)m[src + 1] << 24) | ((uint)m[src + 2] << 16) | ((uint)m[src + 3] << 8) | m[src + 4];
			srcSize = (int)(bits & 0x3ffff);
			dstSize = (int)((((bits >> 18) | ((uint)m[src] << 14)) & 0x3FFFF) + 1);
			if ( srcSize >= dstSize ) return FI();
			src += 5;
		}
		if ( srcEnd - src < srcSize || dstSize > outputSize ) return FI();

		int dst = output;
		if ( dst == scratch )
		{
			if ( scratchEnd - scratch < dstSize ) return FI();
			scratch += dstSize;
		}
		int srcUsed = -1;
		switch ( chunkType )
		{
			case 2:
			case 4: srcUsed = DecodeBytesType12( src, srcSize, dst, dstSize, chunkType >> 1 ); break;
			case 5: srcUsed = DecodeRecursive( src, srcSize, dst, dstSize, scratch, scratchEnd ); break;
			case 3: srcUsed = DecodeRLE( src, srcSize, dst, dstSize, scratch, scratchEnd ); break;
			case 1: srcUsed = DecodeTans( src, srcSize, dst, dstSize, scratch, scratchEnd ); break;
		}
		if ( srcUsed != srcSize ) return FI();
		decodedSize = dstSize;
		return src + srcSize - srcOrg;
	}

	int DecodeMultiArray( int src, int srcEnd, int dst, int dstEnd, int[] arrayData, int[] arrayLens, int arrayCount,
		out int totalSizeOut, bool forceMemmove, int scratch, int scratchEnd )
	{
		totalSizeOut = 0;
		int srcOrg = src;
		if ( srcEnd - src < 4 ) return FI();
		int decodedSize;
		int numArraysInFile = m[src++];
		if ( (numArraysInFile & 0x80) == 0 ) return FI();
		numArraysInFile &= 0x3f;

		if ( dst == scratch )
		{
			scratch += (scratchEnd - scratch - 0xc000) >> 1;
			dstEnd = scratch;
		}
		int totalSize = 0;

		if ( numArraysInFile == 0 )
		{
			for ( int i = 0; i < arrayCount; i++ )
			{
				int chunkDst = dst;
				int dec = DecodeBytes( ref chunkDst, src, srcEnd, out decodedSize, dstEnd - dst, forceMemmove, scratch, scratchEnd );
				if ( dec < 0 ) return FI();
				dst += decodedSize;
				arrayLens[i] = decodedSize;
				arrayData[i] = chunkDst;
				src += dec;
				totalSize += decodedSize;
			}
			totalSizeOut = totalSize;
			return src - srcOrg;
		}

		var entropyArrayData = new int[32];
		var entropyArraySize = new int[32];
		int scratchCur = scratch;
		for ( int i = 0; i < numArraysInFile; i++ )
		{
			int chunkDst = scratchCur;
			int dec = DecodeBytes( ref chunkDst, src, srcEnd, out decodedSize, scratchEnd - scratchCur, forceMemmove, scratchCur, scratchEnd );
			if ( dec < 0 ) return FI();
			entropyArrayData[i] = chunkDst;
			entropyArraySize[i] = decodedSize;
			scratchCur += decodedSize;
			totalSize += decodedSize;
			src += dec;
		}
		totalSizeOut = totalSize;

		if ( srcEnd - src < 3 ) return FI();
		int Q = (int)U16( src );
		src += 2;

		int outSize;
		if ( GetBlockSize( src, srcEnd, out outSize, totalSize ) < 0 ) return FI();
		int numIndexes = outSize;
		int numLens = numIndexes - arrayCount;
		if ( numLens < 1 ) return FI();

		if ( scratchEnd - scratchCur < numIndexes ) return FI();
		int intervalLenlog2 = scratchCur; scratchCur += numIndexes;
		if ( scratchEnd - scratchCur < numIndexes ) return FI();
		int intervalIndexes = scratchCur; scratchCur += numIndexes;

		if ( (Q & 0x8000) != 0 )
		{
			int sizeOut;
			int n = DecodeBytes( ref intervalIndexes, src, srcEnd, out sizeOut, numIndexes, false, scratchCur, scratchEnd );
			if ( n < 0 || sizeOut != numIndexes ) return FI();
			src += n;
			for ( int i = 0; i < numIndexes; i++ )
			{
				int t = m[intervalIndexes + i];
				m[intervalLenlog2 + i] = (byte)(t >> 4);
				m[intervalIndexes + i] = (byte)(t & 0xF);
			}
			numLens = numIndexes;
		}
		else
		{
			int lenlog2Chunksize = numIndexes - arrayCount;
			int sizeOut;
			int n = DecodeBytes( ref intervalIndexes, src, srcEnd, out sizeOut, numIndexes, false, scratchCur, scratchEnd );
			if ( n < 0 || sizeOut != numIndexes ) return FI();
			src += n;
			n = DecodeBytes( ref intervalLenlog2, src, srcEnd, out sizeOut, lenlog2Chunksize, false, scratchCur, scratchEnd );
			if ( n < 0 || sizeOut != lenlog2Chunksize ) return FI();
			src += n;
			for ( int i = 0; i < lenlog2Chunksize; i++ ) if ( m[intervalLenlog2 + i] > 16 ) return FI();
		}

		if ( scratchEnd - scratchCur < 4 ) return FI();
		scratchCur = (scratchCur + 3) & ~3;
		if ( scratchEnd - scratchCur < numLens * 4 ) return FI();
		int decodedIntervals = scratchCur;

		int varbitsComplen = Q & 0x3FFF;
		if ( srcEnd - src < varbitsComplen ) return FI();

		int f = src;
		uint bitsF = 0; int bitposF = 24;
		int srcEndActual = src + varbitsComplen;
		int b = srcEndActual;
		uint bitsB = 0; int bitposB = 24;

		int idx;
		var masks = OodleTables.Bitmasks;
		for ( idx = 0; idx + 2 <= numLens; idx += 2 )
		{
			bitsF |= U32B( f ) >> (24 - bitposF);
			f += (bitposF + 7) >> 3;
			bitsB |= U32( b - 4 ) >> (24 - bitposB);
			b -= (bitposB + 7) >> 3;

			int numbitsF = m[intervalLenlog2 + idx + 0];
			int numbitsB = m[intervalLenlog2 + idx + 1];

			bitsF = BitOperations.RotateLeft( bitsF | 1, numbitsF );
			bitposF += numbitsF - 8 * ((bitposF + 7) >> 3);
			bitsB = BitOperations.RotateLeft( bitsB | 1, numbitsB );
			bitposB += numbitsB - 8 * ((bitposB + 7) >> 3);

			uint valueF = bitsF & masks[numbitsF];
			bitsF &= ~masks[numbitsF];
			uint valueB = bitsB & masks[numbitsB];
			bitsB &= ~masks[numbitsB];

			W32( decodedIntervals + (idx + 0) * 4, valueF );
			W32( decodedIntervals + (idx + 1) * 4, valueB );
		}
		if ( idx < numLens )
		{
			bitsF |= U32B( f ) >> (24 - bitposF);
			int numbitsF = m[intervalLenlog2 + idx];
			bitsF = BitOperations.RotateLeft( bitsF | 1, numbitsF );
			W32( decodedIntervals + idx * 4, bitsF & masks[numbitsF] );
		}

		if ( m[intervalIndexes + numIndexes - 1] != 0 ) return FI();

		int indi = 0, leni = 0, source;
		int incrementLeni = (Q & 0x8000) != 0 ? 1 : 0;
		for ( int arri = 0; arri < arrayCount; arri++ )
		{
			arrayData[arri] = dst;
			if ( indi >= numIndexes ) return FI();
			while ( (source = m[intervalIndexes + indi++]) != 0 )
			{
				if ( source > numArraysInFile ) return FI();
				if ( leni >= numLens ) return FI();
				int curLen = (int)U32( decodedIntervals + (leni++) * 4 );
				int bytesLeft = entropyArraySize[source - 1];
				if ( curLen < 0 || curLen > bytesLeft || curLen > dstEnd - dst ) return FI();
				int blksrc = entropyArrayData[source - 1];
				entropyArraySize[source - 1] -= curLen;
				entropyArrayData[source - 1] += curLen;
				int dstx = dst;
				dst += curLen;
				Move( blksrc, dstx, curLen );
			}
			leni += incrementLeni;
			arrayLens[arri] = dst - arrayData[arri];
		}
		if ( indi != numIndexes || leni != numLens ) return FI();
		for ( int i = 0; i < numArraysInFile; i++ ) if ( entropyArraySize[i] != 0 ) return FI();
		return srcEndActual - srcOrg;
	}

	int DecodeRecursive( int src, int srcSize, int output, int outputSize, int scratch, int scratchEnd )
	{
		int srcOrg = src;
		int outputEnd = output + outputSize;
		int srcEnd = src + srcSize;
		if ( srcSize < 6 ) return FI();
		int n = m[src] & 0x7f;
		if ( n < 2 ) return FI();
		if ( (m[src] & 0x80) == 0 )
		{
			src++;
			do
			{
				int decodedSize;
				int dec = DecodeBytes( ref output, src, srcEnd, out decodedSize, outputEnd - output, true, scratch, scratchEnd );
				if ( dec < 0 ) return FI();
				output += decodedSize;
				src += dec;
			} while ( --n != 0 );
			if ( output != outputEnd ) return FI();
			return src - srcOrg;
		}
		else
		{
			var arrayData = new int[1]; var arrayLen = new int[1];
			int dec = DecodeMultiArray( src, srcEnd, output, outputEnd, arrayData, arrayLen, 1, out int decodedSize, true, scratch, scratchEnd );
			if ( dec < 0 ) return FI();
			output += decodedSize;
			if ( output != outputEnd ) return FI();
			return dec;
		}
	}

	int DecodeRLE( int src, int srcSize, int dst, int dstSize, int scratch, int scratchEnd )
	{
		if ( srcSize <= 1 )
		{
			if ( srcSize != 1 ) return FI();
			FillM( dst, dstSize, m[src] );
			return 1;
		}
		int dstEnd = dst + dstSize;
		int cmdPtr = src + 1, cmdPtrEnd = src + srcSize;
		if ( m[src] != 0 )
		{
			int dstPtr = scratch;
			int n = DecodeBytes( ref dstPtr, src, src + srcSize, out int decSize, scratchEnd - scratch, true, scratch, scratchEnd );
			if ( n <= 0 ) return FI();
			int cmdLen = srcSize - n + decSize;
			if ( cmdLen > scratchEnd - scratch ) return FI();
			Move( src + n, dstPtr + decSize, srcSize - n );
			cmdPtr = dstPtr;
			cmdPtrEnd = dstPtr + cmdLen;
		}
		int rleByte = 0;
		while ( cmdPtr < cmdPtrEnd )
		{
			uint cmd = m[cmdPtrEnd - 1];
			if ( cmd - 1 >= 0x2f )
			{
				cmdPtrEnd--;
				int bytesToCopy = (int)((uint)(-1 - (int)cmd) & 0xF);
				int bytesToRle = (int)(cmd >> 4);
				if ( dstEnd - dst < bytesToCopy + bytesToRle || cmdPtrEnd - cmdPtr < bytesToCopy ) return FI();
				Move( cmdPtr, dst, bytesToCopy );
				cmdPtr += bytesToCopy; dst += bytesToCopy;
				FillM( dst, bytesToRle, (byte)rleByte );
				dst += bytesToRle;
			}
			else if ( cmd >= 0x10 )
			{
				uint data = U16( cmdPtrEnd - 2 ) - 4096;
				cmdPtrEnd -= 2;
				int bytesToCopy = (int)(data & 0x3F);
				int bytesToRle = (int)(data >> 6);
				if ( dstEnd - dst < bytesToCopy + bytesToRle || cmdPtrEnd - cmdPtr < bytesToCopy ) return FI();
				Move( cmdPtr, dst, bytesToCopy );
				cmdPtr += bytesToCopy; dst += bytesToCopy;
				FillM( dst, bytesToRle, (byte)rleByte );
				dst += bytesToRle;
			}
			else if ( cmd == 1 )
			{
				rleByte = m[cmdPtr++];
				cmdPtrEnd--;
			}
			else if ( cmd >= 9 )
			{
				int bytesToRle = (int)((U16( cmdPtrEnd - 2 ) - 0x8ff) * 128);
				cmdPtrEnd -= 2;
				if ( bytesToRle < 0 || dstEnd - dst < bytesToRle ) return FI();
				FillM( dst, bytesToRle, (byte)rleByte );
				dst += bytesToRle;
			}
			else
			{
				int bytesToCopy = (int)((U16( cmdPtrEnd - 2 ) - 511) * 64);
				cmdPtrEnd -= 2;
				if ( bytesToCopy < 0 || cmdPtrEnd - cmdPtr < bytesToCopy || dstEnd - dst < bytesToCopy ) return FI();
				Move( cmdPtr, dst, bytesToCopy );
				dst += bytesToCopy; cmdPtr += bytesToCopy;
			}
		}
		if ( cmdPtrEnd != cmdPtr ) return FI();
		if ( dst != dstEnd ) return FI();
		return srcSize;
	}

	// =====================================================================================
	// tANS
	// =====================================================================================
	static void SortRange<T>( T[] a, int count ) where T : IComparable<T>
	{
		for ( int lp = 1; lp < count; lp++ )
		{
			T t = a[lp];
			int rp;
			for ( rp = lp; rp > 0 && t.CompareTo( a[rp - 1] ) < 0; rp-- ) a[rp] = a[rp - 1];
			a[rp] = t;
		}
	}

	bool TansDecodeTable( ref BitReader bits, int Lbits )
	{
		bits.Refill();
		if ( bits.ReadBitNoRefill() != 0 )
		{
			int Q = bits.ReadBitsNoRefill( 3 );
			int numSymbols = bits.ReadBitsNoRefill( 8 ) + 1;
			if ( numSymbols < 2 ) return F();
			int fluff = ReadFluff( ref bits, numSymbols );
			int totalRiceValues = fluff + numSymbols;
			BitReader2 br2;
			br2.p = bits.p - ((24 - bits.bitpos + 7) >> 3);
			br2.pEnd = bits.pEnd;
			br2.bitpos = (uint)((bits.bitpos - 24) & 7);
			if ( !DecodeGolombRiceLengths( rice, totalRiceValues, ref br2 ) ) return F();
			Array.Clear( rice, totalRiceValues, 16 );

			bits.bitpos = 24; bits.p = br2.p; bits.bits = 0;
			bits.Refill();
			bits.bits <<= (int)br2.bitpos;
			bits.bitpos += (int)br2.bitpos;

			fluff = HuffConvertToRanges( numSymbols, fluff, numSymbols, rice, ref bits );
			if ( fluff < 0 ) return F();
			bits.Refill();

			uint L = 1u << Lbits;
			int curRicePtr = 0;
			int average = 6;
			int somesum = 0;
			int ia = 0, ib = 0;

			for ( int ri = 0; ri < fluff; ri++ )
			{
				int symbol = ranges[ri].symbol;
				int num = ranges[ri].num;
				do
				{
					bits.Refill();
					int nextra = Q + rice[curRicePtr++];
					if ( nextra > 15 ) return F();
					int v = bits.ReadBitsNoRefillZero( nextra ) + (1 << nextra) - (1 << Q);
					int averageDiv4 = average >> 2;
					int limit = 2 * averageDiv4;
					if ( v <= limit ) v = averageDiv4 + (-(v & 1) ^ (int)((uint)v >> 1));
					if ( limit > v ) limit = v;
					v += 1;
					average += limit - averageDiv4;
					tansA[ia] = (byte)symbol;
					tansB[ib] = (uint)((symbol << 16) + v);
					ia += v == 1 ? 1 : 0;
					ib += v >= 2 ? 1 : 0;
					somesum += v;
					symbol += 1;
				} while ( --num != 0 );
			}
			tansAUsed = ia;
			tansBUsed = ib;
			return somesum == (int)L;
		}
		else
		{
			var seen = new bool[256];
			uint L = 1u << Lbits;
			int count = bits.ReadBitsNoRefill( 3 ) + 1;
			int bitsPerSym = Bsr( (uint)Lbits ) + 1;
			int maxDeltaBits = bits.ReadBitsNoRefill( bitsPerSym );
			if ( maxDeltaBits == 0 || maxDeltaBits > Lbits ) return F();

			int ia = 0, ib = 0;
			int weight = 0;
			int totalWeights = 0;
			do
			{
				bits.Refill();
				int sym = bits.ReadBitsNoRefill( 8 );
				if ( seen[sym] ) return F();
				int delta = bits.ReadBitsNoRefill( maxDeltaBits );
				weight += delta;
				if ( weight == 0 ) return F();
				seen[sym] = true;
				if ( weight == 1 ) tansA[ia++] = (byte)sym;
				else tansB[ib++] = (uint)((sym << 16) + weight);
				totalWeights += weight;
			} while ( --count != 0 );

			bits.Refill();
			int sym2 = bits.ReadBitsNoRefill( 8 );
			if ( seen[sym2] ) return F();
			if ( L - totalWeights < weight || L - totalWeights <= 1 ) return F();
			tansB[ib++] = (uint)((sym2 << 16) + (int)(L - totalWeights));

			tansAUsed = ia;
			tansBUsed = ib;
			SortRange( tansA, ia );
			SortRange( tansB, ib );
			return true;
		}
	}

	void TansInitLut( int Lbits )
	{
		var pointers = new int[4];
		int L = 1 << Lbits;
		int aUsed = tansAUsed;
		uint slotsLeftToAlloc = (uint)(L - aUsed);
		uint sa = slotsLeftToAlloc >> 2;
		pointers[0] = 0;
		uint sb = sa + ((slotsLeftToAlloc & 3) > 0 ? 1u : 0u);
		pointers[1] = (int)sb;
		sb += sa + ((slotsLeftToAlloc & 3) > 1 ? 1u : 0u);
		pointers[2] = (int)sb;
		sb += sa + ((slotsLeftToAlloc & 3) > 2 ? 1u : 0u);
		pointers[3] = (int)sb;

		{
			int lutSingles = (int)slotsLeftToAlloc;
			TansLutEnt le = default;
			le.w = 0;
			le.bitsX = (byte)Lbits;
			le.x = (1u << Lbits) - 1;
			for ( int i = 0; i < aUsed; i++ )
			{
				lut[lutSingles + i] = le;
				lut[lutSingles + i].symbol = tansA[i];
			}
		}

		int weightsSum = 0;
		for ( int i = 0; i < tansBUsed; i++ )
		{
			int weight = (int)(tansB[i] & 0xffff);
			int symbol = (int)(tansB[i] >> 16);
			if ( weight > 4 )
			{
				uint symBits = (uint)Bsr( (uint)weight );
				int Z = Lbits - (int)symBits;
				TansLutEnt le = default;
				le.symbol = (byte)symbol;
				le.bitsX = (byte)Z;
				le.x = (1u << Z) - 1;
				le.w = (ushort)((L - 1) & (weight << Z));
				int whatToAdd = 1 << Z;
				int X = (1 << (int)(symBits + 1)) - weight;

				for ( int j = 0; j < 4; j++ )
				{
					int dst = pointers[j];
					int Y = (weight + ((weightsSum - j - 1) & 3)) >> 2;
					if ( X >= Y )
					{
						for ( int n = Y; n != 0; n-- ) { lut[dst++] = le; le.w += (ushort)whatToAdd; }
						X -= Y;
					}
					else
					{
						for ( int n = X; n != 0; n-- ) { lut[dst++] = le; le.w += (ushort)whatToAdd; }
						Z--;
						whatToAdd >>= 1;
						le.bitsX = (byte)Z;
						le.w = 0;
						le.x >>= 1;
						for ( int n = Y - X; n != 0; n-- ) { lut[dst++] = le; le.w += (ushort)whatToAdd; }
						X = weight;
					}
					pointers[j] = dst;
				}
			}
			else
			{
				uint bits = ((1u << weight) - 1) << (weightsSum & 3);
				bits |= bits >> 4;
				int n = weight, ww = weight;
				do
				{
					int idx = BitOperations.TrailingZeroCount( bits );
					bits &= bits - 1;
					int dst = pointers[idx]++;
					lut[dst].symbol = (byte)symbol;
					int weightBits = Bsr( (uint)ww );
					lut[dst].bitsX = (byte)(Lbits - weightBits);
					lut[dst].x = (1u << (Lbits - weightBits)) - 1;
					lut[dst].w = (ushort)((L - 1) & (ww++ << (Lbits - weightBits)));
				} while ( --n != 0 );
			}
			weightsSum += weight;
		}
	}

	int DecodeTans( int src, int srcSize, int dst, int dstSize, int scratch, int scratchEnd )
	{
		if ( srcSize < 8 || dstSize < 5 ) return FI();
		int srcEnd = src + srcSize;
		BitReader br;
		br.m = m;
		br.bitpos = 24; br.bits = 0; br.p = src; br.pEnd = srcEnd;
		br.Refill();
		if ( br.ReadBitNoRefill() != 0 ) return FI();
		int Lbits = br.ReadBitsNoRefill( 2 ) + 8;
		if ( !TansDecodeTable( ref br, Lbits ) ) return FI();
		src = br.p - (24 - br.bitpos) / 8;
		if ( src >= srcEnd ) return FI();

		int lutSpaceRequired = ((8 << Lbits) + 15) & ~15;
		if ( lutSpaceRequired > (scratchEnd - scratch) ) return FI();

		int dstEndP = dst + dstSize - 5;
		TansInitLut( Lbits );

		uint Lmask = (1u << Lbits) - 1;
		uint bitsF = U32( src );
		src += 4;
		uint bitsB = U32B( srcEnd - 4 );
		srcEnd -= 4;
		int bitposF = 32, bitposB = 32;

		uint state0 = bitsF & Lmask;
		uint state1 = bitsB & Lmask;
		bitsF >>= Lbits; bitposF -= Lbits;
		bitsB >>= Lbits; bitposB -= Lbits;
		uint state2 = bitsF & Lmask;
		uint state3 = bitsB & Lmask;
		bitsF >>= Lbits; bitposF -= Lbits;
		bitsB >>= Lbits; bitposB -= Lbits;

		bitsF |= U32( src ) << bitposF;
		src += (31 - bitposF) >> 3;
		bitposF |= 24;

		uint state4 = bitsF & Lmask;
		bitsF >>= Lbits; bitposF -= Lbits;

		int ptrF = src - (bitposF >> 3);
		bitposF &= 7;
		int ptrB = srcEnd + (bitposB >> 3);
		bitposB &= 7;

		if ( ptrF > ptrB ) return FI();

		var lt = lut;
		if ( dst < dstEndP )
		{
			for ( ; ; )
			{
				bitsF |= U32( ptrF ) << bitposF; ptrF += (31 - bitposF) >> 3; bitposF |= 24;
				{ var e = lt[state0]; m[dst++] = e.symbol; bitposF -= e.bitsX; state0 = (bitsF & e.x) + e.w; bitsF >>= e.bitsX; if ( dst >= dstEndP ) break; }
				{ var e = lt[state1]; m[dst++] = e.symbol; bitposF -= e.bitsX; state1 = (bitsF & e.x) + e.w; bitsF >>= e.bitsX; if ( dst >= dstEndP ) break; }
				bitsF |= U32( ptrF ) << bitposF; ptrF += (31 - bitposF) >> 3; bitposF |= 24;
				{ var e = lt[state2]; m[dst++] = e.symbol; bitposF -= e.bitsX; state2 = (bitsF & e.x) + e.w; bitsF >>= e.bitsX; if ( dst >= dstEndP ) break; }
				{ var e = lt[state3]; m[dst++] = e.symbol; bitposF -= e.bitsX; state3 = (bitsF & e.x) + e.w; bitsF >>= e.bitsX; if ( dst >= dstEndP ) break; }
				bitsF |= U32( ptrF ) << bitposF; ptrF += (31 - bitposF) >> 3; bitposF |= 24;
				{ var e = lt[state4]; m[dst++] = e.symbol; bitposF -= e.bitsX; state4 = (bitsF & e.x) + e.w; bitsF >>= e.bitsX; if ( dst >= dstEndP ) break; }
				bitsB |= U32B( ptrB - 4 ) << bitposB; ptrB -= (31 - bitposB) >> 3; bitposB |= 24;
				{ var e = lt[state0]; m[dst++] = e.symbol; bitposB -= e.bitsX; state0 = (bitsB & e.x) + e.w; bitsB >>= e.bitsX; if ( dst >= dstEndP ) break; }
				{ var e = lt[state1]; m[dst++] = e.symbol; bitposB -= e.bitsX; state1 = (bitsB & e.x) + e.w; bitsB >>= e.bitsX; if ( dst >= dstEndP ) break; }
				bitsB |= U32B( ptrB - 4 ) << bitposB; ptrB -= (31 - bitposB) >> 3; bitposB |= 24;
				{ var e = lt[state2]; m[dst++] = e.symbol; bitposB -= e.bitsX; state2 = (bitsB & e.x) + e.w; bitsB >>= e.bitsX; if ( dst >= dstEndP ) break; }
				{ var e = lt[state3]; m[dst++] = e.symbol; bitposB -= e.bitsX; state3 = (bitsB & e.x) + e.w; bitsB >>= e.bitsX; if ( dst >= dstEndP ) break; }
				bitsB |= U32B( ptrB - 4 ) << bitposB; ptrB -= (31 - bitposB) >> 3; bitposB |= 24;
				{ var e = lt[state4]; m[dst++] = e.symbol; bitposB -= e.bitsX; state4 = (bitsB & e.x) + e.w; bitsB >>= e.bitsX; if ( dst >= dstEndP ) break; }
			}
		}

		if ( ptrB - ptrF + (bitposF >> 3) + (bitposB >> 3) != 0 ) return FI();
		uint statesOr = state0 | state1 | state2 | state3 | state4;
		if ( (statesOr & ~0xFFu) != 0 ) return FI();
		m[dstEndP] = (byte)state0; m[dstEndP + 1] = (byte)state1; m[dstEndP + 2] = (byte)state2; m[dstEndP + 3] = (byte)state3; m[dstEndP + 4] = (byte)state4;
		return srcSize;
	}

	// =====================================================================================
	// LZ tables and match copying
	// =====================================================================================
	bool UnpackOffsets( int src, int srcEnd, int packedOffsStream, int packedOffsStreamExtra, int packedOffsStreamSize,
		int multiDistScale, int packedLitlenStream, int packedLitlenStreamSize, int[] offsStream, int[] lenStream )
	{
		BitReader bitsA, bitsB;
		int n, i;
		int u32LenStreamSize = 0;

		bitsA.m = m; bitsB.m = m;
		bitsA.bitpos = 24; bitsA.bits = 0; bitsA.p = src; bitsA.pEnd = srcEnd;
		bitsA.Refill();
		bitsB.bitpos = 24; bitsB.bits = 0; bitsB.p = srcEnd; bitsB.pEnd = src;
		bitsB.RefillBackwards();

		if ( bitsB.bits < 0x2000 ) return F();
		n = 31 - Bsr( bitsB.bits );
		bitsB.bitpos += n;
		bitsB.bits <<= n;
		bitsB.RefillBackwards();
		n++;
		u32LenStreamSize = (int)((bitsB.bits >> (32 - n)) - 1);
		bitsB.bitpos += n;
		bitsB.bits <<= n;
		bitsB.RefillBackwards();

		int oi = 0;
		if ( multiDistScale == 0 )
		{
			int end = packedOffsStream + packedOffsStreamSize;
			while ( packedOffsStream != end )
			{
				offsStream[oi++] = -(int)bitsA.ReadDistance( m[packedOffsStream++] );
				if ( packedOffsStream == end ) break;
				offsStream[oi++] = -(int)bitsB.ReadDistanceB( m[packedOffsStream++] );
			}
		}
		else
		{
			int end = packedOffsStream + packedOffsStreamSize;
			uint cmd, offs;
			while ( packedOffsStream != end )
			{
				cmd = m[packedOffsStream++];
				if ( (cmd >> 3) > 26 ) return F();
				offs = ((8 + (cmd & 7)) << (int)(cmd >> 3)) | bitsA.ReadMoreThan24Bits( (int)(cmd >> 3) );
				offsStream[oi++] = 8 - (int)offs;
				if ( packedOffsStream == end ) break;
				cmd = m[packedOffsStream++];
				if ( (cmd >> 3) > 26 ) return F();
				offs = ((8 + (cmd & 7)) << (int)(cmd >> 3)) | bitsB.ReadMoreThan24BitsB( (int)(cmd >> 3) );
				offsStream[oi++] = 8 - (int)offs;
			}
			if ( multiDistScale != 1 )
			{
				for ( int k = 0; k != oi; k++ ) offsStream[k] = multiDistScale * offsStream[k] - m[packedOffsStreamExtra + k];
			}
		}

		if ( u32LenStreamSize > 512 ) return F();
		int u32Pos = 0;
		for ( i = 0; i + 1 < u32LenStreamSize; i += 2 )
		{
			if ( !bitsA.ReadLength( out u32LenBuf[i + 0] ) ) return F();
			if ( !bitsB.ReadLengthB( out u32LenBuf[i + 1] ) ) return F();
		}
		if ( i < u32LenStreamSize )
		{
			if ( !bitsA.ReadLength( out u32LenBuf[i + 0] ) ) return F();
		}

		bitsA.p -= (24 - bitsA.bitpos) >> 3;
		bitsB.p += (24 - bitsB.bitpos) >> 3;
		if ( bitsA.p != bitsB.p ) return F();

		for ( i = 0; i < packedLitlenStreamSize; i++ )
		{
			uint v = m[packedLitlenStream + i];
			if ( v == 255 ) v = u32LenBuf[u32Pos++] + 255;
			lenStream[i] = (int)(v + 3);
		}
		if ( u32Pos != u32LenStreamSize ) return F();
		return true;
	}

	bool ReadLzTable( int chunkType, int src, int srcEnd, int dst, int dstSize, int offset, int scratch, int scratchEnd, LzTable lz )
	{
		int packedOffsStream, packedLenStream, o;
		int decodeCount, n;

		if ( chunkType > 5 ) return F();
		if ( srcEnd - src < 13 ) return F();

		if ( offset == 0 )
		{
			W64( dst, U64( src ) );
			dst += 8;
			src += 8;
		}

		int offsScaling = 0;
		int packedOffsStreamExtra = 0;
		int offsStreamLimit = dstSize / 3;

		if ( (m[src] & 0x80) == 0 )
		{
			packedOffsStream = scratch;
			n = DecodeBytes( ref packedOffsStream, src, srcEnd, out lz.offsStreamSize, Math.Min( scratchEnd - scratch, offsStreamLimit ), false, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			scratch += lz.offsStreamSize;
		}
		else
		{
			offsScaling = m[src] - 127;
			src++;
			packedOffsStream = scratch;
			n = DecodeBytes( ref packedOffsStream, src, srcEnd, out lz.offsStreamSize, Math.Min( scratchEnd - scratch, offsStreamLimit ), false, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			scratch += lz.offsStreamSize;

			if ( offsScaling != 1 )
			{
				packedOffsStreamExtra = scratch;
				n = DecodeBytes( ref packedOffsStreamExtra, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, offsStreamLimit ), false, scratch, scratchEnd );
				if ( n < 0 || decodeCount != lz.offsStreamSize ) return F();
				src += n;
				scratch += decodeCount;
			}
		}

		packedLenStream = scratch;
		n = DecodeBytes( ref packedLenStream, src, srcEnd, out lz.lenStreamSize, Math.Min( scratchEnd - scratch, dstSize / 5 ), false, scratch, scratchEnd );
		if ( n < 0 ) return F();
		src += n;
		scratch += lz.lenStreamSize;

		// reserve the final distance / length streams (kept in separate int arrays, but the scratch accounting is the reference's)
		scratch = (scratch + 15) & ~15;
		scratch += lz.offsStreamSize * 4;
		scratch = (scratch + 15) & ~15;
		scratch += lz.lenStreamSize * 4;
		if ( scratch > scratchEnd ) return F();
		if ( lz.offsStreamSize > offsArr.Length - 8 || lz.lenStreamSize > lenArr.Length - 8 ) return F();

		if ( chunkType <= 1 )
		{
			o = scratch;
			n = DecodeBytes( ref o, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, dstSize ), true, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			lz.lit[0] = o;
			lz.litSize[0] = decodeCount;
		}
		else
		{
			int arrayCount = chunkType == 2 ? 2 : chunkType == 3 ? 4 : 16;
			var ptrs = new int[16]; var lens = new int[16];
			n = DecodeMultiArray( src, srcEnd, scratch, scratchEnd, ptrs, lens, arrayCount, out decodeCount, true, scratch, scratchEnd );
			if ( n < 0 ) return F();
			for ( int i = 0; i < arrayCount; i++ ) { lz.lit[i] = ptrs[i]; lz.litSize[i] = lens[i]; }
			src += n;
		}
		scratch += decodeCount;
		lz.litStreamTotal = decodeCount;

		if ( src >= srcEnd ) return F();

		if ( (m[src] & 0x80) == 0 )
		{
			o = scratch;
			n = DecodeBytes( ref o, src, srcEnd, out decodeCount, Math.Min( scratchEnd - scratch, dstSize ), true, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			lz.cmdStream = o;
			lz.cmdStreamSize = decodeCount;
			lz.multi = false;
			scratch += decodeCount;
		}
		else
		{
			if ( m[src] != 0x83 ) return F();
			src++;
			var ptrs = new int[8]; var lens = new int[8];
			n = DecodeMultiArray( src, srcEnd, scratch, scratchEnd, ptrs, lens, 8, out decodeCount, true, scratch, scratchEnd );
			if ( n < 0 ) return F();
			src += n;
			for ( int i = 0; i < 8; i++ ) { lz.multiCmdPtr[i] = ptrs[i]; lz.multiCmdEnd[i] = ptrs[i] + lens[i]; }
			lz.multi = true;
			lz.cmdStream = -1;
			lz.cmdStreamSize = decodeCount;
			scratch += decodeCount;
		}

		if ( dstSize > scratchEnd - scratch ) return F();

		return UnpackOffsets( src, srcEnd, packedOffsStream, packedOffsStreamExtra, lz.offsStreamSize, offsScaling,
			packedLenStream, lz.lenStreamSize, offsArr, lenArr );
	}

	// literal-mode state: 0 Sub, 1 Raw, 2 LamSub, 3 SubAnd3, 4 O1, 5 SubAndF
	int lmMode, lmLit, lmLam, lmChunkStart;
	readonly int[] lmLits = new int[16];     // current pointer per stream (SubAnd3/SubAndF/O1)
	readonly byte[] lmNextLit = new byte[16]; // O1

	void InitMode( int chunkType, LzTable lz, int chunkStart )
	{
		lmMode = chunkType; lmChunkStart = chunkStart;
		switch ( chunkType )
		{
			case 0: case 1: lmLit = lz.lit[0]; break;
			case 2: lmLit = lz.lit[0]; lmLam = lz.lit[1]; break;
			case 3: for ( int i = 0; i != 4; i++ ) lmLits[i] = lz.lit[i]; break;
			case 5: for ( int i = 0; i != 16; i++ ) lmLits[i] = lz.lit[i]; break;
			case 4:
				for ( int i = 0; i != 16; i++ ) { int p = lz.lit[i]; lmNextLit[i] = m[p]; lmLits[i] = p + 1; }
				break;
		}
	}

	bool CopyLiterals( uint cmd, ref int dst, ref int lenIdx, int matchZoneEnd, int lastOffset )
	{
		switch ( lmMode )
		{
			case 1:
			{
				uint litlen = (cmd >> 3) & 3;
				uint lenStreamValue = (uint)lenArr[lenIdx] & 0xffffff;
				if ( litlen == 3 ) { litlen = lenStreamValue; lenIdx++; }
				W64( dst, U64( lmLit ) );
				if ( litlen > 8 )
				{
					W64( dst + 8, U64( lmLit + 8 ) );
					if ( litlen > 16 )
					{
						W64( dst + 16, U64( lmLit + 16 ) );
						if ( litlen > 24 )
						{
							if ( litlen > matchZoneEnd - dst ) return F();
							do
							{
								W64( dst + 24, U64( lmLit + 24 ) );
								litlen -= 8; dst += 8; lmLit += 8;
							} while ( litlen > 24 );
						}
					}
				}
				dst += (int)litlen;
				lmLit += (int)litlen;
				return true;
			}
			case 0:
			{
				uint litlen = (cmd >> 3) & 3;
				uint lenStreamValue = (uint)lenArr[lenIdx] & 0xffffff;
				if ( litlen == 3 ) { litlen = lenStreamValue; lenIdx++; }
				CopyAdd( dst, lmLit, dst + lastOffset );
				if ( litlen > 8 )
				{
					CopyAdd( dst + 8, lmLit + 8, dst + lastOffset + 8 );
					if ( litlen > 16 )
					{
						CopyAdd( dst + 16, lmLit + 16, dst + lastOffset + 16 );
						if ( litlen > 24 )
						{
							if ( litlen > matchZoneEnd - dst ) return F();
							do
							{
								CopyAdd( dst + 24, lmLit + 24, dst + lastOffset + 24 );
								litlen -= 8; dst += 8; lmLit += 8;
							} while ( litlen > 24 );
						}
					}
				}
				dst += (int)litlen;
				lmLit += (int)litlen;
				return true;
			}
			case 2:
			{
				uint litCmd = cmd & 0x18;
				if ( litCmd == 0 ) return true;
				uint litlen = litCmd >> 3;
				uint lenStreamValue = (uint)lenArr[lenIdx] & 0xffffff;
				if ( litlen == 3 ) { litlen = lenStreamValue; lenIdx++; }
				if ( litlen-- == 0 ) return F();
				m[dst] = (byte)(m[lmLam++] + m[dst + lastOffset]); dst++;
				CopyAdd( dst, lmLit, dst + lastOffset );
				if ( litlen > 8 )
				{
					CopyAdd( dst + 8, lmLit + 8, dst + lastOffset + 8 );
					if ( litlen > 16 )
					{
						CopyAdd( dst + 16, lmLit + 16, dst + lastOffset + 16 );
						if ( litlen > 24 )
						{
							if ( litlen > matchZoneEnd - dst ) return F();
							do
							{
								CopyAdd( dst + 24, lmLit + 24, dst + lastOffset + 24 );
								litlen -= 8; dst += 8; lmLit += 8;
							} while ( litlen > 24 );
						}
					}
				}
				dst += (int)litlen;
				lmLit += (int)litlen;
				return true;
			}
			case 3:
			case 5:
			{
				int mask = lmMode == 3 ? 3 : 15;
				uint litCmd = cmd & 0x18;
				if ( litCmd == 0x18 )
				{
					uint litlen = (uint)lenArr[lenIdx++] & 0xffffff;
					if ( litlen > matchZoneEnd - dst ) return F();
					while ( litlen != 0 )
					{
						int s = (dst - lmChunkStart) & mask;
						m[dst] = (byte)(m[lmLits[s]++] + m[dst + lastOffset]);
						dst++; litlen--;
					}
				}
				else if ( litCmd != 0 )
				{
					int s = (dst - lmChunkStart) & mask;
					m[dst] = (byte)(m[lmLits[s]++] + m[dst + lastOffset]);
					dst++;
					if ( litCmd == 0x10 )
					{
						s = (dst - lmChunkStart) & mask;
						m[dst] = (byte)(m[lmLits[s]++] + m[dst + lastOffset]);
						dst++;
					}
				}
				return true;
			}
			case 4:
			{
				uint litCmd = cmd & 0x18;
				if ( litCmd == 0x18 )
				{
					uint litlen = (uint)lenArr[lenIdx++];
					if ( (int)litlen <= 0 ) return F();
					uint context = m[dst - 1];
					do
					{
						int slot = (int)(context >> 4);
						m[dst++] = (byte)(context = lmNextLit[slot]);
						lmNextLit[slot] = m[lmLits[slot]++];
					} while ( --litlen != 0 );
				}
				else if ( litCmd != 0 )
				{
					uint context = m[dst - 1];
					int slot = (int)(context >> 4);
					m[dst++] = (byte)(context = lmNextLit[slot]);
					lmNextLit[slot] = m[lmLits[slot]++];
					if ( litCmd == 0x10 )
					{
						slot = (int)(context >> 4);
						m[dst++] = (byte)(context = lmNextLit[slot]);
						lmNextLit[slot] = m[lmLits[slot]++];
					}
				}
				return true;
			}
		}
		return F();
	}

	void CopyFinalLiterals( uint finalLen, ref int dst, int lastOffset )
	{
		switch ( lmMode )
		{
			case 1:
				if ( finalLen >= 64 )
				{
					do { Move( lmLit, dst, 64 ); dst += 64; lmLit += 64; finalLen -= 64; } while ( finalLen >= 64 );
				}
				if ( finalLen >= 8 )
				{
					do { W64( dst, U64( lmLit ) ); dst += 8; lmLit += 8; finalLen -= 8; } while ( finalLen >= 8 );
				}
				while ( finalLen > 0 ) { m[dst++] = m[lmLit++]; finalLen--; }
				break;
			case 0:
				if ( finalLen >= 8 )
				{
					do { CopyAdd( dst, lmLit, dst + lastOffset ); dst += 8; lmLit += 8; finalLen -= 8; } while ( finalLen >= 8 );
				}
				while ( finalLen > 0 ) { m[dst] = (byte)(m[lmLit++] + m[dst + lastOffset]); dst++; finalLen--; }
				break;
			case 2:
				m[dst] = (byte)(m[lmLam++] + m[dst + lastOffset]); dst++;
				finalLen -= 1;
				if ( finalLen >= 8 )
				{
					do { CopyAdd( dst, lmLit, dst + lastOffset ); dst += 8; lmLit += 8; finalLen -= 8; } while ( finalLen >= 8 );
				}
				while ( finalLen > 0 ) { m[dst] = (byte)(m[lmLit++] + m[dst + lastOffset]); dst++; finalLen--; }
				break;
			case 3:
			case 5:
			{
				int mask = lmMode == 3 ? 3 : 15;
				while ( finalLen > 0 )
				{
					int s = (dst - lmChunkStart) & mask;
					m[dst] = (byte)(m[lmLits[s]++] + m[dst + lastOffset]);
					dst++; finalLen--;
				}
				break;
			}
			case 4:
			{
				uint context = m[dst - 1];
				while ( finalLen != 0 )
				{
					int slot = (int)(context >> 4);
					m[dst++] = (byte)(context = lmNextLit[slot]);
					lmNextLit[slot] = m[lmLits[slot]++];
					finalLen--;
				}
				break;
			}
		}
	}

	bool ProcessLz( int chunkType, LzTable lz, int dst, int dstStart, int dstEnd, int windowBase )
	{
		bool multi = lz.multi;
		int cmdStream = lz.cmdStream;
		int cmdStreamEnd = cmdStream + lz.cmdStreamSize;
		int lenIdx = 0;
		int lenStreamEnd = lz.lenStreamSize;
		int offsIdx = 0;
		int offsStreamEnd = lz.offsStreamSize;
		int copyfrom;
		int matchZoneEnd = (dstEnd - dstStart >= 16) ? dstEnd - 16 : dstStart;

		var ro = recentOffs;
		ro[8] = ro[9] = ro[10] = ro[11] = -8;
		ro[12] = ro[13] = ro[14] = -8;
		int offset = -8;

		InitMode( chunkType, lz, dstStart );

		uint cmdStreamLeft = 0;
		var multiCmdStream = new int[8];
		int cmdSlot = 0;
		if ( multi )
		{
			for ( int i = 0; i != 8; i++ ) multiCmdStream[i] = lz.multiCmdPtr[(i - dstStart) & 7];
			cmdStreamLeft = (uint)lz.cmdStreamSize;
			cmdSlot = (dst - dstStart) & 7;
			cmdStream = multiCmdStream[cmdSlot];
		}

		for ( ; ; )
		{
			uint cmd;
			if ( !multi )
			{
				if ( cmdStream >= cmdStreamEnd ) break;
				cmd = m[cmdStream++];
			}
			else
			{
				if ( cmdStreamLeft == 0 ) break;
				cmdStreamLeft--;
				cmd = m[cmdStream];
				multiCmdStream[cmdSlot] = cmdStream + 1;
			}

			int offsIndex = (int)(cmd >> 5);
			uint matchlen = (cmd & 7) + 2;

			ro[15] = offsArr[offsIdx];

			if ( !CopyLiterals( cmd, ref dst, ref lenIdx, matchZoneEnd, offset ) ) return F();

			offset = ro[offsIndex + 8];

			// permute the recent offsets table (all four source values are read before any are written)
			int t0 = ro[offsIndex + 4], t1 = ro[offsIndex + 5], t2 = ro[offsIndex + 6], t3 = ro[offsIndex + 7];
			int c0 = ro[offsIndex], c1 = ro[offsIndex + 1], c2 = ro[offsIndex + 2], c3 = ro[offsIndex + 3];
			ro[offsIndex + 1] = c0; ro[offsIndex + 2] = c1; ro[offsIndex + 3] = c2; ro[offsIndex + 4] = c3;
			ro[offsIndex + 5] = t0; ro[offsIndex + 6] = t1; ro[offsIndex + 7] = t2; ro[offsIndex + 8] = t3;
			ro[8] = offset;
			offsIdx += offsIndex == 7 ? 1 : 0;

			if ( (uint)offset < (uint)(windowBase - dst) ) return F();
			copyfrom = dst + offset;

			if ( matchlen == 9 )
			{
				if ( lenIdx >= lenStreamEnd ) return F();
				matchlen = (uint)(lenArr[--lenStreamEnd] + 6);
				W64( dst, U64( copyfrom ) );
				W64( dst + 8, U64( copyfrom + 8 ) );
				int nextDst = dst + (int)matchlen;
				if ( multi ) { cmdSlot = (nextDst - dstStart) & 7; cmdStream = multiCmdStream[cmdSlot]; }
				if ( matchlen > 16 )
				{
					if ( matchlen > (uint)(dstEnd - 8 - dst) ) return F();
					W64( dst + 16, U64( copyfrom + 16 ) );
					do
					{
						W64( dst + 24, U64( copyfrom + 24 ) );
						matchlen -= 8;
						dst += 8;
						copyfrom += 8;
					} while ( matchlen > 24 );
				}
				dst = nextDst;
			}
			else
			{
				W64( dst, U64( copyfrom ) );
				dst += (int)matchlen;
				if ( multi ) { cmdSlot = (dst - dstStart) & 7; cmdStream = multiCmdStream[cmdSlot]; }
			}
		}

		if ( offsIdx != offsStreamEnd || lenIdx != lenStreamEnd ) return F();

		if ( dst < dstEnd ) CopyFinalLiterals( (uint)(dstEnd - dst), ref dst, offset );
		else if ( dst != dstEnd ) return F();
		return true;
	}

	int DecodeQuantum( int dst, int dstEnd, int dstStart, int src, int srcEnd, int scratch, int scratchEnd )
	{
		int srcIn = src;
		int mode, chunkhdr, dstCount, srcUsed, writtenBytes;

		while ( dstEnd - dst != 0 )
		{
			dstCount = dstEnd - dst;
			if ( dstCount > 0x20000 ) dstCount = 0x20000;
			if ( srcEnd - src < 4 ) return FI();
			chunkhdr = m[src + 2] | m[src + 1] << 8 | m[src] << 16;
			if ( (chunkhdr & 0x800000) == 0 )
			{
				int o = dst;
				srcUsed = DecodeBytes( ref o, src, srcEnd, out writtenBytes, dstCount, false, scratch, scratchEnd );
				if ( srcUsed < 0 || writtenBytes != dstCount ) return FI();
				if ( o != dst ) Move( o, dst, dstCount );
			}
			else
			{
				src += 3;
				srcUsed = chunkhdr & 0x7FFFF;
				mode = (chunkhdr >> 19) & 0xF;
				if ( srcEnd - src < srcUsed ) return FI();
				if ( srcUsed < dstCount )
				{
					int scratchUsage = Math.Min( Math.Min( 3 * dstCount + 32 + 0xd000, 0x6C000 ), scratchEnd - scratch );
					if ( scratchUsage < LzTableSize ) return FI();
					var lz = new LzTable();
					if ( !ReadLzTable( mode, src, src + srcUsed, dst, dstCount, dst - dstStart, scratch + LzTableSize, scratch + scratchUsage, lz ) ) return FI();
					if ( mode > 5 ) return FI();
					if ( !ProcessLz( mode, lz, dst + (dst - dstStart == 0 ? 8 : 0), dst, dst + dstCount, dstStart ) ) return FI();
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
	// stream framing
	// =====================================================================================
	/// <summary>
	/// Decompresses <paramref name="dstLen"/> bytes of an RPak body: a sequence of independent 16 MiB Oodle Leviathan blocks.
	/// </summary>
	public bool Decompress( ReadOnlySpan<byte> src, Span<byte> dst, bool exactInput = true ) => Decompress( src, dst, exactInput, out _ );

	/// <summary>As above; <paramref name="consumed"/> receives how many input bytes the stream used.</summary>
	public bool Decompress( ReadOnlySpan<byte> src, Span<byte> dst, bool exactInput, out int consumed )
	{
		consumed = 0;
		try { return DecompressCore( src, dst, exactInput, out consumed ); }
		catch ( IndexOutOfRangeException ) { return F(); }
		catch ( ArgumentException ) { return F(); }
	}

	bool DecompressCore( ReadOnlySpan<byte> src, Span<byte> dst, bool exactInput, out int consumedOut )
	{
		consumedOut = 0;
		int srcPos = 0;
		int dstPos = 0;
		while ( dstPos < dst.Length )
		{
			int blockLen = Math.Min( BlockSize, dst.Length - dstPos );
			int window = Math.Min( src.Length - srcPos, srcCap - Pad );
			src.Slice( srcPos, window ).CopyTo( m.AsSpan( srcBase, window ) );
			m.AsSpan( srcBase + window, Pad ).Clear();

			int s = srcBase;
			int srcEnd = srcBase + window;
			int rel = 0;
			var hdrType = 0; bool hdrUncompressed = false, hdrChecksums = false;
			while ( rel < blockLen )
			{
				int stepStart = s;
				if ( (rel & 0x3FFFF) == 0 )
				{
					int b = m[s];
					if ( (b & 0xF) != 0xC || ((b >> 4) & 3) != 0 ) return F();
					hdrUncompressed = ((b >> 6) & 1) != 0;
					b = m[s + 1];
					hdrType = b & 0x7F;
					hdrChecksums = (b >> 7) != 0;
					if ( hdrType != 6 && hdrType != 10 && hdrType != 12 ) return F(); // Kraken, Mermaid, Leviathan
					s += 2;
				}
				int dstBytesLeft = Math.Min( 0x40000, blockLen - rel );
				int outAt = outBase + rel;

				if ( hdrUncompressed )
				{
					if ( srcEnd - s < dstBytesLeft ) return F();
					Move( s, outAt, dstBytesLeft );
					s += dstBytesLeft;
				}
				else
				{
					uint v = (uint)((m[s] << 16) | (m[s + 1] << 8) | m[s + 2]);
					uint size = v & 0x3FFFF;
					uint compressedSize; uint checksum = 0;
					if ( size != 0x3ffff )
					{
						compressedSize = size + 1;
						if ( hdrChecksums ) { checksum = (uint)((m[s + 3] << 16) | (m[s + 4] << 8) | m[s + 5]); s += 6; }
						else s += 3;
					}
					else
					{
						if ( (v >> 18) == 1 ) { checksum = m[s + 3]; compressedSize = 0; s += 4; }
						else return F();
					}
					if ( s > srcEnd ) return F();
					if ( (uint)(srcEnd - s) < compressedSize ) return F();
					if ( compressedSize > (uint)dstBytesLeft ) return F();

					if ( compressedSize == 0 ) FillM( outAt, dstBytesLeft, (byte)checksum );
					else if ( compressedSize == (uint)dstBytesLeft )
					{
						Move( s, outAt, dstBytesLeft );
						s += dstBytesLeft;
					}
					else
					{
						int n = hdrType == 12 ? DecodeQuantum( outAt, outAt + dstBytesLeft, outBase, s, s + (int)compressedSize, scratchBase, scratchBase + ScratchSize )
						: hdrType == 6 ? DecodeQuantumKraken( outAt, outAt + dstBytesLeft, outBase, s, s + (int)compressedSize, scratchBase, scratchBase + ScratchSize )
						: DecodeQuantumMermaid( outAt, outAt + dstBytesLeft, outBase, s, s + (int)compressedSize, scratchBase, scratchBase + ScratchSize );
						if ( n != compressedSize ) return F();
						s += n;
					}
				}
				rel += dstBytesLeft;
			}
			m.AsSpan( outBase, blockLen ).CopyTo( dst.Slice( dstPos, blockLen ) );
			srcPos += s - srcBase;
			dstPos += blockLen;
		}
		consumedOut = srcPos;
		return !exactInput || srcPos == src.Length;
	}
}

/// <summary>Public entry point.</summary>
public static class Oodle
{
	/// <summary>
	/// For a stream whose raw size is not recorded anywhere: tries sizes from <paramref name="min"/> to <paramref name="max"/> and returns the first
	/// that decodes cleanly (corrupt sizes fail the stream's internal consistency checks), or -1.
	/// </summary>
	public static int ProbeRawSize( ReadOnlySpan<byte> src, int min, int max )
	{
		var d = new OodleDecoder();
		var buf = new byte[max];
		for ( int n = min; n <= max; n++ )
			if ( d.Decompress( src, buf.AsSpan( 0, n ), false, out _ ) ) return n;
		return -1;
	}

	/// <summary>Decompresses an Oodle stream made of Kraken, Mermaid or Leviathan blocks (the type is read from the stream header).</summary>
	public static bool TryDecompress( ReadOnlySpan<byte> src, Span<byte> dst ) => new OodleDecoder().Decompress( src, dst, false, out _ );

	/// <summary>As <see cref="TryDecompress(ReadOnlySpan{byte}, Span{byte})"/>, also reporting how many input bytes the stream used (so back-to-back streams can be read in turn).</summary>
	public static bool TryDecompress( ReadOnlySpan<byte> src, Span<byte> dst, out int consumed ) => new OodleDecoder().Decompress( src, dst, false, out consumed );

	/// <summary>
	/// Decompresses an Apex Legends RPak (v8) body: <c>file[0x80 .. compressedSize]</c> into <c>decompressedSize - 0x80</c> bytes.
	/// </summary>
	public static bool TryDecompressLeviathan( ReadOnlySpan<byte> src, Span<byte> dst ) => new OodleDecoder().Decompress( src, dst );
}

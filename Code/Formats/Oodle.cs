using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// Unpacks Oodle Kraken, which Death Stranding's archives are compressed with. s&amp;box's mounts can't call the game's own
	/// oo2core DLL, hence this one. Worked out from Powzix's "ooz" (GPL-3.0).
	/// <para>
	/// Data comes in blocks of 256 KB, each of two halves. A half holds four streams (literals, commands, offsets, lengths),
	/// each packed by whichever coder did best (none, Huffman, tANS, run lengths, or pieces of those joined), and is rebuilt by
	/// following the commands: so many literals, then a match so far back.
	/// </para>
	/// </summary>
	public static class Oodle
	{
		const int BlockSize = 0x40000, HalfSize = 0x20000;

		/// <summary>Unpacks all of <paramref name="source"/>, which must fill <paramref name="target"/> exactly.</summary>
		public static void Decompress( byte[] source, byte[] target )
		{
			Workspace work = null;
			lock ( Idle ) if ( Idle.Count > 0 ) work = Idle.Pop();
			work ??= new Workspace();
			try
			{
				work.Run( source, target );
			}
			catch ( Exception e ) when ( e is IndexOutOfRangeException or ArgumentException )
			{
				throw new InvalidDataException( "Broken Kraken data", e );
			}
			finally
			{
				lock ( Idle ) if ( Idle.Count < 16 ) Idle.Push( work );
			}
		}

		static readonly Stack<Workspace> Idle = new Stack<Workspace>();

		static Exception Bad( string what ) => new InvalidDataException( $"Broken Kraken data: {what}" );

		/// <summary>Bytes somewhere in a larger array.</summary>
		struct Slice
		{
			public byte[] Data;
			public int At, Count;
		}

		/// <summary>Reads bits from the top of each byte down, going forwards from a place or backwards from an end. Reads zeros beyond the data.</summary>
		struct Bits
		{
			readonly byte[] data;
			readonly int start, end;
			readonly bool backwards;
			public int Position;

			public Bits( byte[] data, int start, int end, bool backwards = false )
			{
				this.data = data;
				this.start = start;
				this.end = end;
				this.backwards = backwards;
				Position = 0;
			}

			/// <summary>Whole bytes used so far.</summary>
			public readonly int BytesUsed => (Position + 7) >> 3;

			public readonly uint Peek()
			{
				int at = Position >> 3;
				ulong value = 0;
				if ( !backwards )
				{
					int from = start + at;
					if ( from + 8 <= data.Length && from + 8 <= end ) value = BinaryPrimitives.ReadUInt64BigEndian( data.AsSpan( from ) );
					else for ( int i = 0; i < 8; i++ ) value = value << 8 | (from + i < end ? data[from + i] : 0u);
				}
				else
				{
					int from = end - at - 8;
					if ( from >= start ) value = BinaryPrimitives.ReadUInt64LittleEndian( data.AsSpan( from ) );
					else for ( int i = 7; i >= 0; i-- ) value = value << 8 | (from + i >= start ? data[from + i] : 0u);
				}
				return (uint)(value << (Position & 7) >> 32);
			}

			public int Read( int count )
			{
				if ( count == 0 ) return 0;
				uint value = Peek() >> 32 - count;
				Position += count;
				return (int)value;
			}
		}

		struct TansEntry
		{
			public ushort Mask, Next;
			public byte Bits, Symbol;
		}

		sealed class Workspace
		{
			readonly byte[] scratch = new byte[0x100000];
			int used;

			readonly ushort[] huffman = new ushort[2048];
			readonly byte[] symbols = new byte[1280];
			readonly int[] prefix = new int[12];
			readonly byte[] rice = new byte[1024];
			readonly TansEntry[] tans = new TansEntry[2048];
			int[] offsets = new int[0x8000], lengths = new int[0x8000];

			static readonly int[] PrefixStart = { 0x0, 0x0, 0x2, 0x6, 0xE, 0x1E, 0x3E, 0x7E, 0xFE, 0x1FE, 0x2FE, 0x3FE };
			static readonly ushort[] Reversed = MakeReversed();

			static ushort[] MakeReversed()
			{
				var result = new ushort[2048];
				for ( int i = 0; i < 2048; i++ )
					for ( int bit = 0; bit < 11; bit++ )
						if ( (i >> bit & 1) != 0 ) result[i] |= (ushort)(1 << 10 - bit);
				return result;
			}

			public void Run( byte[] src, byte[] dst )
			{
				int at = 0, to = 0, codec = 0;
				bool stored = false, checksums = false;
				while ( to < dst.Length )
				{
					if ( (to & BlockSize - 1) == 0 )
					{
						int first = src[at], second = src[at + 1];
						if ( (first & 0x3F) != 0x0C ) throw Bad( "no block header" );
						stored = (first & 0x40) != 0;
						codec = second & 0x7F;
						checksums = (second & 0x80) != 0;
						at += 2;
					}
					int size = Math.Min( BlockSize, dst.Length - to );
					if ( stored )
					{
						Buffer.BlockCopy( src, at, dst, to, size );
						at += size;
						to += size;
						continue;
					}
					if ( codec != 6 ) throw new NotSupportedException( $"Oodle codec {codec} isn't Kraken" );

					int head = src[at] << 16 | src[at + 1] << 8 | src[at + 2];
					int packed = (head & 0x3FFFF) + 1;
					at += 3;
					if ( packed == 0x40000 )
					{
						if ( head >> 18 != 1 ) throw Bad( "unknown block" );
						dst.AsSpan( to, size ).Fill( src[at++] );
						to += size;
						continue;
					}
					if ( checksums ) at += 3;
					if ( packed > size || at + packed > src.Length ) throw Bad( "block too long" );
					if ( packed == size ) Buffer.BlockCopy( src, at, dst, to, size );
					else Block( src, at, at + packed, dst, to, to + size );
					at += packed;
					to += size;
				}
				if ( at != src.Length ) throw Bad( "data left over" );
			}

			void Block( byte[] src, int at, int end, byte[] dst, int to, int toEnd )
			{
				while ( to < toEnd )
				{
					used = 0;
					int size = Math.Min( HalfSize, toEnd - to );
					if ( end - at < 4 ) throw Bad( "half too short" );
					int head = src[at] << 16 | src[at + 1] << 8 | src[at + 2];
					if ( (head & 0x800000) == 0 )
					{
						// Packed, but with nothing repeated
						if ( UnpackInto( src, ref at, end, dst, to, size ) != size ) throw Bad( "half of the wrong size" );
					}
					else
					{
						at += 3;
						int packed = head & 0x7FFFF, mode = head >> 19 & 15;
						if ( end - at < packed || packed > size ) throw Bad( "half too long" );
						if ( packed == size )
						{
							if ( mode != 0 ) throw Bad( "stored half with a mode" );
							Buffer.BlockCopy( src, at, dst, to, size );
						}
						else Rebuild( mode, src, at, at + packed, dst, to, to + size );
						at += packed;
					}
					to += size;
				}
				if ( at != end ) throw Bad( "block left over" );
			}

			// ---- The four streams and following the commands

			void Rebuild( int mode, byte[] src, int at, int end, byte[] dst, int to, int toEnd )
			{
				if ( mode > 1 ) throw Bad( $"mode {mode}" );
				if ( end - at < 13 ) throw Bad( "half without tables" );
				int size = toEnd - to;
				if ( to == 0 )
				{
					Buffer.BlockCopy( src, at, dst, 0, 8 );
					at += 8;
					to = 8;
				}
				if ( (src[at] & 0x80) != 0 ) throw Bad( "excess bytes" );

				var literals = Unpack( src, ref at, end, size );
				var commands = Unpack( src, ref at, end, size );
				int scale = 0;
				if ( end - at < 3 ) throw Bad( "no offsets" );
				if ( (src[at] & 0x80) != 0 ) scale = src[at++] - 127;
				var packedOffsets = Unpack( src, ref at, end, commands.Count );
				Slice low = default;
				if ( scale > 1 )
				{
					low = Unpack( src, ref at, end, packedOffsets.Count );
					if ( low.Count != packedOffsets.Count ) throw Bad( "offsets without their low part" );
				}
				var packedLengths = Unpack( src, ref at, end, size >> 2 );
				if ( offsets.Length < packedOffsets.Count + 1 ) offsets = new int[packedOffsets.Count + 1];
				if ( lengths.Length < packedLengths.Count + 1 ) lengths = new int[packedLengths.Count + 1];
				ReadNumbers( src, at, end, packedOffsets, low, scale, packedLengths );
				Follow( mode == 0, literals, commands, packedOffsets.Count, packedLengths.Count, dst, to, toEnd );
			}

			/// <summary>The offsets' and long lengths' extra bits, dealt in turn to a reader from each end of what is left.</summary>
			void ReadNumbers( byte[] src, int at, int end, Slice packedOffsets, Slice low, int scale, Slice packedLengths )
			{
				var front = new Bits( src, at, end );
				var back = new Bits( src, at, end, backwards: true );

				uint next = back.Peek();
				if ( next < 0x2000 ) throw Bad( "count of long lengths" );
				int zeros = BitOperations.LeadingZeroCount( next );
				back.Position += zeros;
				int longCount = back.Read( zeros + 1 ) - 1;
				if ( longCount > 512 ) throw Bad( "too many long lengths" );

				for ( int i = 0; i < packedOffsets.Count; i++ )
				{
					int code = packedOffsets.Data[packedOffsets.At + i];
					offsets[i] = (i & 1) == 0 ? ReadOffset( ref front, code, scale ) : ReadOffset( ref back, code, scale );
				}
				if ( scale > 1 )
					for ( int i = 0; i < packedOffsets.Count; i++ ) offsets[i] = offsets[i] * scale - low.Data[low.At + i];

				Span<int> longs = stackalloc int[longCount];
				for ( int i = 0; i < longCount; i++ ) longs[i] = (i & 1) == 0 ? ReadLong( ref front ) : ReadLong( ref back );
				if ( front.BytesUsed + back.BytesUsed != end - at ) throw Bad( "offsets of the wrong size" );

				int taken = 0;
				for ( int i = 0; i < packedLengths.Count; i++ )
				{
					int length = packedLengths.Data[packedLengths.At + i];
					if ( length == 255 ) length += longs[taken++];
					lengths[i] = length + 3;
				}
				if ( taken != longCount ) throw Bad( "long lengths left over" );
			}

			static int ReadOffset( ref Bits bits, int code, int scale )
			{
				if ( scale != 0 )
				{
					int extra = code >> 3;
					if ( extra > 26 ) throw Bad( "offset too long" );
					return 8 - ((8 + (code & 7)) << extra | bits.Read( extra ));
				}
				if ( code < 0xF0 )
				{
					int count = (code >> 4) + 4;
					return 248 - (code & 15) - ((1 << count | bits.Read( count )) << 4);
				}
				else
				{
					int count = code - 0xF0 + 4;
					int high = 1 << count | bits.Read( count );
					return -(8322816 + (high << 12) + bits.Read( 12 ));
				}
			}

			static int ReadLong( ref Bits bits )
			{
				int zeros = BitOperations.LeadingZeroCount( bits.Peek() );
				if ( zeros > 12 ) throw Bad( "long length" );
				bits.Position += zeros;
				return bits.Read( zeros + 7 ) - 64;
			}

			void Follow( bool difference, Slice literals, Slice commands, int offsetCount, int lengthCount, byte[] dst, int to, int toEnd )
			{
				byte[] lit = literals.Data;
				int from = literals.At, litEnd = literals.At + literals.Count;
				int offsetAt = 0, lengthAt = 0;
				int recent0 = -8, recent1 = -8, recent2 = -8;
				var cmds = commands.Data.AsSpan( commands.At, commands.Count );
				foreach ( byte command in cmds )
				{
					int run = command & 3;
					if ( run == 3 ) run = lengths[lengthAt++];
					if ( run > litEnd - from || run > toEnd - to ) throw Bad( "literals run out" );
					// Literals can be stored as the difference to what lies at the last offset
					if ( difference ) Add( dst, to, lit, from, recent0, run );
					else Copy( dst, to, lit, from, run );
					to += run;
					from += run;

					switch ( command >> 6 )
					{
						case 1: (recent0, recent1) = (recent1, recent0); break;
						case 2: (recent0, recent1, recent2) = (recent2, recent0, recent1); break;
						case 3: (recent0, recent1, recent2) = (offsets[offsetAt++], recent0, recent1); break;
					}

					int match = command >> 2 & 15;
					match = match == 15 ? 14 + lengths[lengthAt++] : match + 2;
					if ( to + recent0 < 0 || recent0 > -8 || match > toEnd - to ) throw Bad( "match out of bounds" );
					Copy( dst, to, dst, to + recent0, match );
					to += match;
				}
				if ( offsetAt != offsetCount || lengthAt != lengthCount ) throw Bad( "offsets or lengths left over" );
				int rest = toEnd - to;
				if ( rest != litEnd - from ) throw Bad( "literals left over" );
				if ( difference ) Add( dst, to, lit, from, recent0, rest );
				else Copy( dst, to, lit, from, rest );
			}

			/// <summary>Copies eight bytes at a time, which is right for a match too: none starts less than eight back. May write up to seven more, where there is room.</summary>
			static void Copy( byte[] dst, int to, byte[] src, int from, int count )
			{
				int whole = count + 7 & ~7;
				if ( to + whole <= dst.Length && from + whole <= src.Length )
				{
					var d = dst.AsSpan( to, whole );
					var s = src.AsSpan( from, whole );
					for ( int i = 0; i < whole; i += 8 )
						BinaryPrimitives.WriteUInt64LittleEndian( d.Slice( i ), BinaryPrimitives.ReadUInt64LittleEndian( s.Slice( i ) ) );
				}
				else for ( int i = 0; i < count; i++ ) dst[to + i] = src[from + i];
			}

			static void Add( byte[] dst, int to, byte[] src, int from, int back, int count )
			{
				if ( count > 0 && to + back < 0 ) throw Bad( "difference out of bounds" );
				for ( int i = 0; i < count; i++ ) dst[to + i] = (byte)(src[from + i] + dst[to + back + i]);
			}

			// ---- One packed stream

			Slice Take( int count )
			{
				if ( scratch.Length - used < count ) return new Slice { Data = new byte[count], Count = count };
				var slice = new Slice { Data = scratch, At = used, Count = count };
				used += count;
				return slice;
			}

			static void ReadHead( byte[] src, ref int at, int end, out int kind, out int packed, out int size )
			{
				if ( end - at < 2 ) throw Bad( "stream without a header" );
				kind = src[at] >> 4 & 7;
				bool brief = src[at] >= 0x80;
				if ( kind == 0 )
				{
					if ( brief )
					{
						packed = (src[at] << 8 | src[at + 1]) & 0xFFF;
						at += 2;
					}
					else
					{
						packed = src[at] << 16 | src[at + 1] << 8 | src[at + 2];
						at += 3;
					}
					size = packed;
				}
				else if ( brief )
				{
					int bits = src[at] << 16 | src[at + 1] << 8 | src[at + 2];
					packed = bits & 0x3FF;
					size = packed + (bits >> 10 & 0x3FF) + 1;
					at += 3;
				}
				else
				{
					uint bits = BinaryPrimitives.ReadUInt32BigEndian( src.AsSpan( at + 1 ) );
					packed = (int)(bits & 0x3FFFF);
					size = (int)((bits >> 18 | (uint)src[at] << 14) & 0x3FFFF) + 1;
					at += 5;
				}
				if ( packed > end - at ) throw Bad( "stream too long" );
			}

			/// <summary>Unpacks the stream at <paramref name="at"/> and moves past it. A stored one is given where it lies.</summary>
			Slice Unpack( byte[] src, ref int at, int end, int most )
			{
				int body = at;
				ReadHead( src, ref body, end, out int kind, out int packed, out int size );
				if ( size > most ) throw Bad( "stream unpacks to too much" );
				if ( kind == 0 )
				{
					at = body + packed;
					return new Slice { Data = src, At = body, Count = size };
				}
				var slice = Take( size );
				UnpackInto( src, ref at, end, slice.Data, slice.At, size );
				return slice;
			}

			int UnpackInto( byte[] src, ref int at, int end, byte[] dst, int to, int most )
			{
				ReadHead( src, ref at, end, out int kind, out int packed, out int size );
				if ( size > most ) throw Bad( "stream unpacks to too much" );
				int stop = at + packed;
				switch ( kind )
				{
					case 0: Buffer.BlockCopy( src, at, dst, to, size ); break;
					case 1: Tans( src, at, stop, dst, to, size ); break;
					case 2: Huffman( src, at, stop, dst, to, size, false ); break;
					case 3: RunLengths( src, at, stop, dst, to, size ); break;
					case 4: Huffman( src, at, stop, dst, to, size, true ); break;
					case 5: Joined( src, at, stop, dst, to, size ); break;
					default: throw Bad( $"stream of kind {kind}" );
				}
				at = stop;
				return size;
			}

			// ---- Huffman: codes of up to 11 bits, in three interleaved runs, one of them backwards

			void Huffman( byte[] src, int at, int end, byte[] dst, int to, int size, bool halves )
			{
				var bits = new Bits( src, at, end );
				PrefixStart.AsSpan().CopyTo( prefix );
				int count;
				if ( bits.Read( 1 ) == 0 ) count = CodeLengthsOld( ref bits );
				else if ( bits.Read( 1 ) == 0 ) count = CodeLengthsNew( ref bits );
				else throw Bad( "Huffman table" );
				at += bits.BytesUsed;
				if ( count == 1 )
				{
					dst.AsSpan( to, size ).Fill( symbols[0] );
					return;
				}

				int slot = 0;
				for ( int length = 1; length <= 11; length++ )
				{
					int step = 1 << 11 - length;
					for ( int i = PrefixStart[length]; i < prefix[length]; i++ )
					{
						if ( slot + step > 2048 ) throw Bad( "Huffman codes overlap" );
						ushort entry = (ushort)(length << 8 | symbols[i]);
						for ( int k = 0; k < step; k++ ) huffman[Reversed[slot++]] = entry;
					}
				}
				if ( slot != 2048 ) throw Bad( "Huffman codes missing" );

				if ( !halves )
				{
					int split = src[at] | src[at + 1] << 8;
					Huffman3( src, at + 2, at + 2 + split, end, dst, to, size );
					return;
				}
				int half = size + 1 >> 1;
				int first = src[at] | src[at + 1] << 8 | src[at + 2] << 16;
				at += 3;
				int middle = at + first;
				if ( middle > end - 3 ) throw Bad( "Huffman halves" );
				int left = src[at] | src[at + 1] << 8, right = src[middle] | src[middle + 1] << 8;
				Huffman3( src, at + 2, at + 2 + left, middle, dst, to, half );
				Huffman3( src, middle + 2, middle + 2 + right, end, dst, to + half, size - half );
			}

			void Huffman3( byte[] src, int a, int middle, int end, byte[] dst, int to, int size )
			{
				if ( middle > end ) throw Bad( "Huffman runs" );
				int b = middle, c = end;
				ulong bitsA = 0, bitsB = 0, bitsC = 0;
				int haveA = 0, haveB = 0, haveC = 0;
				var table = huffman;
				int stop = to + size;

				// Five codes from each run at a time, while eight bytes can be read
				while ( stop - to >= 15 && a + 8 <= src.Length && b + 8 <= src.Length && c >= 8 )
				{
					bitsA |= BinaryPrimitives.ReadUInt64LittleEndian( src.AsSpan( a ) ) << haveA;
					a += 63 - haveA >> 3;
					haveA |= 56;
					bitsB |= BinaryPrimitives.ReadUInt64LittleEndian( src.AsSpan( b ) ) << haveB;
					b += 63 - haveB >> 3;
					haveB |= 56;
					bitsC |= BinaryPrimitives.ReadUInt64BigEndian( src.AsSpan( c - 8 ) ) << haveC;
					c -= 63 - haveC >> 3;
					haveC |= 56;
					var o = dst.AsSpan( to, 15 );
					for ( int i = 0; i < 15; i += 3 )
					{
						int entry = table[(int)bitsA & 2047];
						bitsA >>= entry >> 8;
						haveA -= entry >> 8;
						o[i] = (byte)entry;
						entry = table[(int)bitsC & 2047];
						bitsC >>= entry >> 8;
						haveC -= entry >> 8;
						o[i + 1] = (byte)entry;
						entry = table[(int)bitsB & 2047];
						bitsB >>= entry >> 8;
						haveB -= entry >> 8;
						o[i + 2] = (byte)entry;
					}
					to += 15;
				}
				// Bits above what is counted were read ahead, and are read again
				bitsA &= (1UL << haveA) - 1;
				bitsB &= (1UL << haveB) - 1;
				bitsC &= (1UL << haveC) - 1;

				for ( int turn = 0; to < stop; turn = turn == 2 ? 0 : turn + 1 )
				{
					int entry;
					if ( turn == 0 )
					{
						for ( ; haveA < 11; haveA += 8, a++ ) if ( a < src.Length ) bitsA |= (ulong)src[a] << haveA;
						entry = table[(int)bitsA & 2047];
						bitsA >>= entry >> 8;
						haveA -= entry >> 8;
					}
					else if ( turn == 1 )
					{
						for ( ; haveC < 11; haveC += 8 ) if ( --c >= 0 ) bitsC |= (ulong)src[c] << haveC;
						entry = table[(int)bitsC & 2047];
						bitsC >>= entry >> 8;
						haveC -= entry >> 8;
					}
					else
					{
						for ( ; haveB < 11; haveB += 8, b++ ) if ( b < src.Length ) bitsB |= (ulong)src[b] << haveB;
						entry = table[(int)bitsB & 2047];
						bitsB >>= entry >> 8;
						haveB -= entry >> 8;
					}
					dst[to++] = (byte)entry;
				}
				if ( a - (haveA >> 3) != middle || b - (haveB >> 3) != c + (haveC >> 3) ) throw Bad( "Huffman runs don't meet" );
			}

			int CodeLengthsOld( ref Bits bits )
			{
				if ( bits.Read( 1 ) == 0 )
				{
					// Only the few symbols there are
					int few = bits.Read( 8 );
					if ( few == 0 ) throw Bad( "no symbols" );
					if ( few == 1 )
					{
						symbols[0] = (byte)bits.Read( 8 );
						return 1;
					}
					int width = bits.Read( 3 );
					if ( width > 4 ) throw Bad( "symbol lengths" );
					for ( int i = 0; i < few; i++ )
					{
						byte symbol = (byte)bits.Read( 8 );
						int length = bits.Read( width ) + 1;
						if ( length > 11 ) throw Bad( "code too long" );
						symbols[prefix[length]++] = symbol;
					}
					return few;
				}

				int average = 32, next = 0, count = 0;
				int forced = bits.Read( 2 );
				uint least = 1u << 31 - (20 >> forced);
				bool skip = bits.Read( 1 ) == 0;
				do
				{
					if ( skip )
					{
						next += Gamma( ref bits );
						if ( next >= 256 ) break;
					}
					skip = true;
					int run = Gamma( ref bits );
					if ( next + run > 256 ) throw Bad( "too many symbols" );
					count += run;
					for ( ; run > 0; run-- )
					{
						uint peek = bits.Peek();
						if ( peek < least ) throw Bad( "code length" );
						int zeros = BitOperations.LeadingZeroCount( peek );
						int value = bits.Read( zeros + forced + 1 ) + (zeros - 1 << forced);
						int length = (-(value & 1) ^ value >> 1) + (average + 2 >> 2);
						if ( length < 1 || length > 11 ) throw Bad( "code too long" );
						average = length + (3 * average + 2 >> 2);
						symbols[prefix[length]++] = (byte)next++;
					}
				}
				while ( next != 256 );
				if ( next != 256 || count < 2 ) throw Bad( "symbols" );
				return count;
			}

			static int Gamma( ref Bits bits )
			{
				int zeros = BitOperations.LeadingZeroCount( bits.Peek() );
				if ( zeros > 7 ) throw Bad( "number too long" );
				return bits.Read( 2 * (zeros + 1) ) - 1;
			}

			int CodeLengthsNew( ref Bits bits )
			{
				int forced = bits.Read( 2 );
				int count = bits.Read( 8 ) + 1;
				int gaps = ReadGaps( ref bits, count );
				ReadUnary( ref bits, count + gaps );
				if ( forced > 0 )
					for ( int i = 0; i < count; i++ ) rice[i] = (byte)(rice[i] << forced | bits.Read( forced ));

				int sum = 0x1E;
				Span<byte> lengths = stackalloc byte[count];
				for ( int i = 0; i < count; i++ )
				{
					int value = -(rice[i] & 1) ^ rice[i] >> 1;
					int length = value + (sum >> 2) + 1;
					if ( length < 1 || length > 11 ) throw Bad( "code too long" );
					lengths[i] = (byte)length;
					sum += value;
				}

				Span<(int First, int Count)> ranges = stackalloc (int, int)[134];
				int rangeCount = ReadRanges( ref bits, ranges, count, gaps );
				int at = 0;
				for ( int r = 0; r < rangeCount; r++ )
					for ( int i = 0; i < ranges[r].Count; i++ )
						symbols[prefix[lengths[at++]]++] = (byte)(ranges[r].First + i);
				return count;
			}

			/// <summary>How many numbers describe the gaps between the symbols in use.</summary>
			static int ReadGaps( ref Bits bits, int count )
			{
				if ( count == 256 ) return 0;
				int most = Math.Min( 257 - count, count ) * 2;
				int width = 32 - BitOperations.LeadingZeroCount( (uint)(most - 1) );
				int value = (int)(bits.Peek() >> 32 - width), spare = (1 << width) - most;
				if ( value >> 1 >= spare )
				{
					bits.Position += width;
					return value - spare;
				}
				bits.Position += width - 1;
				return value >> 1;
			}

			/// <summary>Numbers written as that many zeros and a one, into <see cref="rice"/>.</summary>
			void ReadUnary( ref Bits bits, int count )
			{
				for ( int i = 0; i < count; i++ )
				{
					int total = 0;
					for ( ; ; )
					{
						uint peek = bits.Peek();
						if ( peek != 0 )
						{
							int zeros = BitOperations.LeadingZeroCount( peek );
							bits.Position += zeros + 1;
							total += zeros;
							break;
						}
						bits.Position += 32;
						if ( (total += 32) > 255 ) throw Bad( "unary number" );
					}
					rice[i] = (byte)total;
				}
			}

			int ReadRanges( ref Bits bits, Span<(int First, int Count)> ranges, int count, int gaps )
			{
				int at = count, symbol = 0, done = 0;
				if ( (gaps & 1) != 0 )
				{
					int width = rice[at++];
					if ( width >= 8 ) throw Bad( "symbol gap" );
					symbol = bits.Read( width + 1 ) + (1 << width + 1) - 1;
				}
				int pairs = gaps >> 1;
				for ( int i = 0; i < pairs; i++ )
				{
					int width = rice[at++];
					if ( width >= 9 ) throw Bad( "symbol run" );
					int run = bits.Read( width ) + (1 << width);
					width = rice[at++];
					if ( width >= 8 ) throw Bad( "symbol gap" );
					int gap = bits.Read( width + 1 ) + (1 << width + 1) - 1;
					ranges[i] = (symbol, run);
					done += run;
					symbol += run + gap;
				}
				if ( symbol >= 256 || done >= count || symbol + count - done > 256 ) throw Bad( "symbol runs" );
				ranges[pairs] = (symbol, count - done);
				return pairs + 1;
			}

			// ---- tANS: five states taking turns, reading from both ends

			void Tans( byte[] src, int at, int end, byte[] dst, int to, int size )
			{
				if ( end - at < 8 || size < 5 ) throw Bad( "tANS stream too short" );
				var bits = new Bits( src, at, end );
				if ( bits.Read( 1 ) != 0 ) throw Bad( "tANS header" );
				int log = bits.Read( 2 ) + 8;
				ReadTans( ref bits, log );
				at += bits.BytesUsed;

				ulong front = 0, back = 0;
				int haveFront = 0, haveBack = 0, b = end;
				void Refill()
				{
					if ( at + 8 <= src.Length )
					{
						front |= BinaryPrimitives.ReadUInt64LittleEndian( src.AsSpan( at ) ) << haveFront;
						at += 63 - haveFront >> 3;
						haveFront |= 56;
					}
					else
					{
						front &= (1UL << haveFront) - 1;
						for ( ; haveFront < 56; haveFront += 8, at++ ) if ( at < src.Length ) front |= (ulong)src[at] << haveFront;
					}
					if ( b >= 8 )
					{
						back |= BinaryPrimitives.ReadUInt64BigEndian( src.AsSpan( b - 8 ) ) << haveBack;
						b -= 63 - haveBack >> 3;
						haveBack |= 56;
					}
					else
					{
						back &= (1UL << haveBack) - 1;
						for ( ; haveBack < 56; haveBack += 8 ) if ( --b >= 0 ) back |= (ulong)src[b] << haveBack;
					}
				}

				uint mask = (1u << log) - 1;
				Span<uint> states = stackalloc uint[5];
				Refill();
				for ( int i = 0; i < 5; i++ )
				{
					if ( (i & 1) == 0 )
					{
						states[i] = (uint)front & mask;
						front >>= log;
						haveFront -= log;
					}
					else
					{
						states[i] = (uint)back & mask;
						back >>= log;
						haveBack -= log;
					}
				}

				int stop = to + size - 5;
				while ( to < stop )
				{
					Refill();
					for ( int i = 0; i < 5 && to < stop; i++ )
					{
						ref var entry = ref tans[states[i]];
						dst[to++] = entry.Symbol;
						states[i] = ((uint)front & entry.Mask) + entry.Next;
						front >>= entry.Bits;
						haveFront -= entry.Bits;
					}
					for ( int i = 0; i < 5 && to < stop; i++ )
					{
						ref var entry = ref tans[states[i]];
						dst[to++] = entry.Symbol;
						states[i] = ((uint)back & entry.Mask) + entry.Next;
						back >>= entry.Bits;
						haveBack -= entry.Bits;
					}
				}
				if ( at - (haveFront >> 3) != b + (haveBack >> 3) ) throw Bad( "tANS ends don't meet" );
				// What the states end on are the last five bytes
				for ( int i = 0; i < 5; i++ )
				{
					if ( states[i] > 255 ) throw Bad( "tANS states" );
					dst[stop + i] = (byte)states[i];
				}
			}

			void ReadTans( ref Bits bits, int log )
			{
				Span<byte> ones = stackalloc byte[256];
				Span<int> others = stackalloc int[256];
				int oneCount = 0, otherCount = 0, total = 1 << log;

				if ( bits.Read( 1 ) != 0 )
				{
					int low = bits.Read( 3 );
					int count = bits.Read( 8 ) + 1;
					if ( count < 2 ) throw Bad( "tANS symbols" );
					int gaps = ReadGaps( ref bits, count );
					ReadUnary( ref bits, count + gaps );
					Span<(int First, int Count)> ranges = stackalloc (int, int)[134];
					int rangeCount = ReadRanges( ref bits, ranges, count, gaps );
					int average = 6, sum = 0, at = 0;
					for ( int r = 0; r < rangeCount; r++ )
						for ( int i = 0; i < ranges[r].Count; i++ )
						{
							int extra = low + rice[at++];
							if ( extra > 15 ) throw Bad( "tANS weight" );
							int value = bits.Read( extra ) + (1 << extra) - (1 << low);
							int quarter = average >> 2, limit = 2 * quarter;
							if ( value <= limit ) value = quarter + (-(value & 1) ^ value >> 1);
							if ( limit > value ) limit = value;
							value++;
							average += limit - quarter;
							sum += value;
							int symbol = ranges[r].First + i;
							if ( value == 1 ) ones[oneCount++] = (byte)symbol;
							else if ( value >= 2 ) others[otherCount++] = symbol << 16 | value;
						}
					if ( sum != total ) throw Bad( "tANS weights" );
				}
				else
				{
					Span<bool> seen = stackalloc bool[256];
					seen.Clear();
					int count = bits.Read( 3 ) + 1;
					int width = bits.Read( 32 - BitOperations.LeadingZeroCount( (uint)log ) );
					if ( width == 0 || width > log ) throw Bad( "tANS weights" );
					int weight = 0, sum = 0;
					for ( ; count > 0; count-- )
					{
						int symbol = bits.Read( 8 );
						weight += bits.Read( width );
						if ( weight == 0 || seen[symbol] ) throw Bad( "tANS weights" );
						seen[symbol] = true;
						if ( weight == 1 ) ones[oneCount++] = (byte)symbol;
						else others[otherCount++] = symbol << 16 | weight;
						sum += weight;
					}
					int last = bits.Read( 8 );
					if ( seen[last] || total - sum < weight || total - sum <= 1 ) throw Bad( "tANS weights" );
					others[otherCount++] = last << 16 | total - sum;
					ones.Slice( 0, oneCount ).Sort();
					others.Slice( 0, otherCount ).Sort();
				}

				// Entries are dealt to four parts of the table in turn, and those of weight one go at its end
				int slots = total - oneCount;
				Span<int> parts = stackalloc int[4];
				for ( int i = 0, start = 0; i < 4; i++ )
				{
					parts[i] = start;
					start += (slots >> 2) + ((slots & 3) > i ? 1 : 0);
				}
				for ( int i = 0; i < oneCount; i++ )
					tans[slots + i] = new TansEntry { Bits = (byte)log, Mask = (ushort)(total - 1), Symbol = ones[i] };

				int before = 0;
				for ( int i = 0; i < otherCount; i++ )
				{
					int weight = others[i] & 0xFFFF;
					byte symbol = (byte)(others[i] >> 16);
					// The k-th entry of a symbol stands for weight + k. Which part gets the next goes on from the symbol before
					int number = weight;
					if ( weight > 4 )
					{
						for ( int j = 0; j < 4; j++ )
							for ( int n = weight + (before - j - 1 & 3) >> 2; n > 0; n-- )
								tans[parts[j]++] = Entry( number++, symbol, log );
					}
					else
					{
						for ( int j = 0; j < 4; j++ )
							if ( (j - before & 3) < weight ) tans[parts[j]++] = Entry( number++, symbol, log );
					}
					before += weight;
				}
			}

			static TansEntry Entry( int number, byte symbol, int log )
			{
				int bits = log - (31 - BitOperations.LeadingZeroCount( (uint)number ));
				return new TansEntry { Symbol = symbol, Bits = (byte)bits, Mask = (ushort)((1 << bits) - 1), Next = (ushort)((1 << log) - 1 & number << bits) };
			}

			// ---- Run lengths: commands read from the end, bytes to copy from the start

			void RunLengths( byte[] src, int at, int end, byte[] dst, int to, int size )
			{
				if ( end - at == 1 )
				{
					dst.AsSpan( to, size ).Fill( src[at] );
					return;
				}
				byte[] data = src;
				int from = at + 1;
				if ( src[at] != 0 )
				{
					// Its first part is packed itself
					var first = Unpack( src, ref at, end, HalfSize * 2 );
					var whole = Take( first.Count + end - at );
					Buffer.BlockCopy( first.Data, first.At, whole.Data, whole.At, first.Count );
					Buffer.BlockCopy( src, at, whole.Data, whole.At + first.Count, end - at );
					data = whole.Data;
					from = whole.At;
					end = from + whole.Count;
				}

				int stop = to + size;
				byte fill = 0;
				while ( from < end )
				{
					int command = data[end - 1], copy = 0, run = 0;
					if ( command == 0 || command >= 0x30 )
					{
						end--;
						copy = ~command & 15;
						run = command >> 4;
					}
					else if ( command == 1 )
					{
						fill = data[from++];
						end--;
						continue;
					}
					else
					{
						int value = data[end - 2] | command << 8;
						end -= 2;
						if ( command >= 0x10 )
						{
							copy = value - 4096 & 0x3F;
							run = value - 4096 >> 6;
						}
						else if ( command >= 9 ) run = (value - 0x8FF) * 128;
						else copy = (value - 511) * 64;
					}
					if ( copy > end - from || copy + run > stop - to ) throw Bad( "run too long" );
					Buffer.BlockCopy( data, from, dst, to, copy );
					from += copy;
					to += copy;
					dst.AsSpan( to, run ).Fill( fill );
					to += run;
				}
				if ( from != end || to != stop ) throw Bad( "runs of the wrong size" );
			}

			// ---- Several streams joined, one after another or in pieces taken from each

			void Joined( byte[] src, int at, int end, byte[] dst, int to, int size )
			{
				int stop = to + size, kept = used;
				if ( end - at < 6 ) throw Bad( "joined stream too short" );
				int count = src[at] & 0x7F;
				if ( (src[at++] & 0x80) == 0 )
				{
					if ( count < 2 ) throw Bad( "joined stream of one" );
					for ( ; count > 0; count-- )
					{
						to += UnpackInto( src, ref at, end, dst, to, stop - to );
						used = kept;
					}
					if ( to != stop || at != end ) throw Bad( "joined streams of the wrong size" );
					return;
				}

				count &= 0x3F;
				if ( count == 0 )
				{
					if ( UnpackInto( src, ref at, end, dst, to, size ) != size || at != end ) throw Bad( "joined streams of the wrong size" );
					return;
				}
				var streams = new Slice[count];
				int total = 0;
				for ( int i = 0; i < count; i++ )
				{
					streams[i] = Unpack( src, ref at, end, HalfSize * 2 );
					total += streams[i].Count;
				}

				int flags = src[at] | src[at + 1] << 8;
				at += 2;
				var which = Unpack( src, ref at, end, total );
				int pieces = which.Count, sizes = pieces - 1;
				if ( sizes < 1 ) throw Bad( "no pieces" );
				bool together = (flags & 0x8000) != 0;
				var sources = new byte[pieces];
				var widths = new byte[pieces];
				if ( together )
				{
					for ( int i = 0; i < pieces; i++ )
					{
						byte both = which.Data[which.At + i];
						widths[i] = (byte)(both >> 4);
						sources[i] = (byte)(both & 15);
					}
					sizes = pieces;
				}
				else
				{
					Buffer.BlockCopy( which.Data, which.At, sources, 0, pieces );
					var logs = Unpack( src, ref at, end, sizes );
					if ( logs.Count != sizes ) throw Bad( "piece sizes" );
					Buffer.BlockCopy( logs.Data, logs.At, widths, 0, sizes );
				}

				int numbers = flags & 0x3FFF;
				if ( end - at < numbers ) throw Bad( "piece sizes" );
				var front = new Bits( src, at, at + numbers );
				var back = new Bits( src, at, at + numbers, backwards: true );
				var lengthOf = new int[sizes];
				for ( int i = 0; i < sizes; i++ )
				{
					if ( widths[i] > 16 ) throw Bad( "piece too long" );
					lengthOf[i] = 1 << widths[i] | ((i & 1) == 0 ? front.Read( widths[i] ) : back.Read( widths[i] ));
				}
				at += numbers;

				if ( sources[pieces - 1] != 0 ) throw Bad( "pieces don't end" );
				for ( int i = 0; i < pieces - 1; i++ )
				{
					int source = sources[i];
					if ( source == 0 || source > count ) throw Bad( "piece from nowhere" );
					ref var stream = ref streams[source - 1];
					int length = lengthOf[i];
					if ( length > stream.Count || length > stop - to ) throw Bad( "piece too long" );
					Buffer.BlockCopy( stream.Data, stream.At, dst, to, length );
					stream.At += length;
					stream.Count -= length;
					to += length;
				}
				foreach ( var stream in streams ) if ( stream.Count != 0 ) throw Bad( "pieces left over" );
				if ( to != stop || at != end ) throw Bad( "joined streams of the wrong size" );
			}
		}
	}
}

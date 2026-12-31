using System;
using System.Buffers.Binary;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// MD5 of a short message (up to 55 bytes, one block). Death Stranding derives each archive chunk's key with it; s&amp;box's
	/// mounts can't use the framework's own.
	/// </summary>
	public static class Md5
	{
		static readonly uint[] Sines = MakeSines();
		static readonly int[] Turns = { 7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21 };

		static uint[] MakeSines()
		{
			var result = new uint[64];
			for ( int i = 0; i < 64; i++ ) result[i] = (uint)(long)Math.Floor( Math.Abs( Math.Sin( i + 1 ) ) * 4294967296.0 );
			return result;
		}

		/// <summary>Writes the 16-byte digest of <paramref name="message"/> to <paramref name="digest"/>.</summary>
		public static void HashShort( ReadOnlySpan<byte> message, Span<byte> digest )
		{
			if ( message.Length > 55 ) throw new ArgumentException( "Only messages of one block" );
			Span<byte> block = stackalloc byte[64];
			block.Clear();
			message.CopyTo( block );
			block[message.Length] = 0x80;
			BinaryPrimitives.WriteUInt64LittleEndian( block.Slice( 56 ), (ulong)message.Length * 8 );

			Span<uint> words = stackalloc uint[16];
			for ( int i = 0; i < 16; i++ ) words[i] = BinaryPrimitives.ReadUInt32LittleEndian( block.Slice( i * 4 ) );

			uint a = 0x67452301, b = 0xefcdab89, c = 0x98badcfe, d = 0x10325476;
			for ( int i = 0; i < 64; i++ )
			{
				uint f;
				int g;
				switch ( i >> 4 )
				{
					case 0: f = b & c | ~b & d; g = i; break;
					case 1: f = d & b | ~d & c; g = 5 * i + 1 & 15; break;
					case 2: f = b ^ c ^ d; g = 3 * i + 5 & 15; break;
					default: f = c ^ (b | ~d); g = 7 * i & 15; break;
				}
				uint sum = a + f + Sines[i] + words[g];
				int turn = Turns[(i >> 4) * 4 + (i & 3)];
				a = d;
				d = c;
				c = b;
				b += sum << turn | sum >> 32 - turn;
			}

			BinaryPrimitives.WriteUInt32LittleEndian( digest, a + 0x67452301 );
			BinaryPrimitives.WriteUInt32LittleEndian( digest.Slice( 4 ), b + 0xefcdab89 );
			BinaryPrimitives.WriteUInt32LittleEndian( digest.Slice( 8 ), c + 0x98badcfe );
			BinaryPrimitives.WriteUInt32LittleEndian( digest.Slice( 12 ), d + 0x10325476 );
		}
	}
}

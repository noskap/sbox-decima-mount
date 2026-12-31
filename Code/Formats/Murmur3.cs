using System;
using System.Buffers.Binary;
using System.Text;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// MurmurHash3 (x64, 128 bits; Austin Appleby, public domain) with the seed Decima uses. The engine names files, types
	/// and archive keys with it.
	/// </summary>
	public static class Murmur3
	{
		const ulong Seed = 42;
		const ulong C1 = 0x87c37b91114253d5, C2 = 0x4cf5ad432745937f;

		public static (ulong Low, ulong High) Hash( ReadOnlySpan<byte> data )
		{
			ulong h1 = Seed, h2 = Seed;
			int length = data.Length;
			while ( data.Length >= 16 )
			{
				h1 ^= Mix1( BinaryPrimitives.ReadUInt64LittleEndian( data ) );
				h1 = (Turn( h1, 27 ) + h2) * 5 + 0x52dce729;
				h2 ^= Mix2( BinaryPrimitives.ReadUInt64LittleEndian( data.Slice( 8 ) ) );
				h2 = (Turn( h2, 31 ) + h1) * 5 + 0x38495ab5;
				data = data.Slice( 16 );
			}

			ulong k1 = 0, k2 = 0;
			for ( int i = data.Length - 1; i >= 8; i-- ) k2 = k2 << 8 | data[i];
			for ( int i = Math.Min( data.Length, 8 ) - 1; i >= 0; i-- ) k1 = k1 << 8 | data[i];
			if ( data.Length > 8 ) h2 ^= Mix2( k2 );
			if ( data.Length > 0 ) h1 ^= Mix1( k1 );

			h1 ^= (ulong)length;
			h2 ^= (ulong)length;
			h1 += h2;
			h2 += h1;
			h1 = Finish( h1 );
			h2 = Finish( h2 );
			h1 += h2;
			h2 += h1;
			return (h1, h2);
		}

		/// <summary>An archive's name for a file: its path in lower case with forward slashes and extension, null-terminated.</summary>
		public static ulong HashPath( string path )
		{
			var bytes = new byte[Encoding.UTF8.GetByteCount( path ) + 1];
			Encoding.UTF8.GetBytes( path, 0, path.Length, bytes, 0 );
			return Hash( bytes ).Low;
		}

		static ulong Mix1( ulong k ) => Turn( k * C1, 31 ) * C2;
		static ulong Mix2( ulong k ) => Turn( k * C2, 33 ) * C1;
		static ulong Turn( ulong x, int by ) => x << by | x >> 64 - by;

		static ulong Finish( ulong x )
		{
			x ^= x >> 33;
			x *= 0xff51afd7ed558ccd;
			x ^= x >> 33;
			x *= 0xc4ceb9fe1a85ec53;
			return x ^ x >> 33;
		}
	}
}

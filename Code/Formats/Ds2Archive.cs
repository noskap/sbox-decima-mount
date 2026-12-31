using System;
using System.Collections.Generic;
using System.IO;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// One of Death Stranding 2's packages: one long run of bytes cut into chunks, each packed with LZ4 ("DSAR", made for
	/// DirectStorage). A few files aren't packed and are read as they are. Safe to read from several threads.
	/// </summary>
	public sealed class Ds2Archive : IDisposable
	{
		struct Chunk
		{
			public long Offset, Packed;
			public int Size, PackedSize;
			public byte Kind;
		}

		readonly Stream stream;
		readonly Chunk[] chunks;
		public long Length { get; }

		readonly Dictionary<int, byte[]> recent = new Dictionary<int, byte[]>();
		readonly Queue<int> order = new Queue<int>();

		public Ds2Archive( Stream stream )
		{
			this.stream = stream;
			Length = stream.Length;
			if ( stream.Length < 32 ) return;
			var header = Raw( 0, 32 );
			if ( BitConverter.ToUInt32( header, 0 ) != 0x52415344 ) return; // "DSAR"
			int count = BitConverter.ToInt32( header, 8 );
			Length = BitConverter.ToInt64( header, 16 );
			if ( count < 0 || 32 + count * 32L > stream.Length ) throw new InvalidDataException( "A package's chunk table doesn't fit in it" );
			var table = Raw( 32, count * 32 );
			chunks = new Chunk[count];
			for ( int i = 0; i < count; i++ )
				chunks[i] = new Chunk
				{
					Offset = BitConverter.ToInt64( table, i * 32 ), Packed = BitConverter.ToInt64( table, i * 32 + 8 ),
					Size = BitConverter.ToInt32( table, i * 32 + 16 ), PackedSize = BitConverter.ToInt32( table, i * 32 + 20 ), Kind = table[i * 32 + 24],
				};
		}

		byte[] Raw( long offset, int count )
		{
			var data = new byte[count];
			lock ( stream )
			{
				stream.Position = offset;
				stream.ReadExactly( data, 0, count );
			}
			return data;
		}

		public byte[] Read( long offset, int count )
		{
			if ( count < 0 || offset < 0 || offset + count > Length ) throw new InvalidDataException( $"{count} bytes at {offset} of a package of {Length}" );
			if ( chunks is null ) return Raw( offset, count );

			int low = 0, high = chunks.Length - 1;
			while ( low < high )
			{
				int middle = (low + high + 1) / 2;
				if ( chunks[middle].Offset <= offset ) low = middle; else high = middle - 1;
			}
			var result = new byte[count];
			for ( int done = 0, at = low; done < count; at++ )
			{
				var data = Unpacked( at );
				int from = (int)(offset + done - chunks[at].Offset), take = Math.Min( data.Length - from, count - done );
				if ( take <= 0 ) throw new InvalidDataException( "A package's chunks don't follow each other" );
				Array.Copy( data, from, result, done, take );
				done += take;
			}
			return result;
		}

		byte[] Unpacked( int index )
		{
			lock ( recent ) if ( recent.TryGetValue( index, out var known ) ) return known;
			var chunk = chunks[index];
			var packed = Raw( chunk.Packed, chunk.PackedSize );
			byte[] data;
			if ( chunk.Kind == 0 && chunk.PackedSize == chunk.Size ) data = packed;
			else
			{
				data = new byte[chunk.Size];
				Lz4( packed, data );
			}
			lock ( recent )
			{
				if ( recent.TryAdd( index, data ) ) order.Enqueue( index );
				while ( order.Count > 6 ) recent.Remove( order.Dequeue() );
			}
			return data;
		}

		/// <summary>Unpacks an LZ4 block: runs of plain bytes, each followed by a copy of something before it.</summary>
		public static void Lz4( byte[] from, byte[] to )
		{
			int at = 0, done = 0;
			while ( at < from.Length )
			{
				int token = from[at++];
				int plain = token >> 4;
				if ( plain == 15 )
				{
					int more;
					do { more = from[at++]; plain += more; } while ( more == 255 );
				}
				Array.Copy( from, at, to, done, plain );
				at += plain;
				done += plain;
				if ( at >= from.Length ) break;

				int back = from[at] | from[at + 1] << 8;
				at += 2;
				int length = token & 15;
				if ( length == 15 )
				{
					int more;
					do { more = from[at++]; length += more; } while ( more == 255 );
				}
				length += 4;
				if ( back == 0 || back > done || length > to.Length - done ) throw new InvalidDataException( "A package's chunk is damaged" );
				if ( back >= length ) Array.Copy( to, done - back, to, done, length );
				else for ( int i = 0; i < length; i++ ) to[done + i] = to[done + i - back];
				done += length;
			}
			if ( done != to.Length ) throw new InvalidDataException( $"A package's chunk unpacks to {done} bytes, not {to.Length}" );
		}

		public void Dispose() => stream.Dispose();
	}
}

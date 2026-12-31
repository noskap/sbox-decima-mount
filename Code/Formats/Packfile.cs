using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// One of Death Stranding's archives ("data/&lt;hash&gt;.bin"). Its files lie one after another in a stream cut into chunks of
	/// 256 KB, each compressed with Oodle and, in the shipped game, encrypted. The header, the file table and the chunk
	/// table are encrypted with keys made from a fixed one and a number stored beside them; a chunk's key comes from where it
	/// belongs in the stream. Files are known by a hash of their path (<see cref="Murmur3.HashPath"/>).
	/// Safe to read from several threads.
	/// </summary>
	public sealed class Packfile : IDisposable
	{
		const uint Plain = 0x20304050, Encrypted = 0x21304050;
		const int HeaderSize = 40, RecordSize = 32;
		const ulong HeaderKeyLow = 0xF41CAB62FA3A9443, HeaderKeyHigh = 0xD2A89E3EF376811C;
		const ulong DataKeyLow = 0x7E159D956C084A37, DataKeyHigh = 0x18AA7D3F3D5AF7E8;

		public readonly struct Entry
		{
			public readonly ulong Hash;
			public readonly long Offset;
			public readonly int Size;
			public Entry( ulong hash, long offset, int size ) => (Hash, Offset, Size) = (hash, offset, size);
		}

		struct Chunk
		{
			public long Offset, Packed;
			public int Size, PackedSize;
			public uint Key;
		}

		public string Name { get; }
		public IReadOnlyList<Entry> Entries => entries;

		readonly Stream stream;
		readonly bool encrypted;
		readonly Entry[] entries;
		readonly Chunk[] chunks;

		public Packfile( Stream stream, string name )
		{
			this.stream = stream;
			Name = name;
			var header = ReadAt( 0, HeaderSize );
			uint magic = U32( header, 0 ), key = U32( header, 4 );
			if ( magic != Plain && magic != Encrypted ) throw new InvalidDataException( $"{name} isn't a Decima archive" );
			encrypted = magic == Encrypted;
			if ( encrypted ) Unlock( header.AsSpan( 8, 32 ), key, key + 1 );

			long fileCount = I64( header, 24 );
			int chunkCount = (int)U32( header, 32 );
			if ( fileCount < 0 || chunkCount < 0 || HeaderSize + (fileCount + chunkCount) * RecordSize > stream.Length )
				throw new InvalidDataException( $"{name}: its tables don't fit in the file" );

			var table = ReadAt( HeaderSize, (int)(fileCount + chunkCount) * RecordSize );
			entries = new Entry[fileCount];
			for ( int i = 0; i < entries.Length; i++ )
			{
				var record = table.AsSpan( i * RecordSize, RecordSize );
				if ( encrypted ) Unlock( record, U32( record, 4 ), U32( record, 28 ) );
				entries[i] = new Entry( BinaryPrimitives.ReadUInt64LittleEndian( record.Slice( 8 ) ), I64( record, 16 ), (int)U32( record, 24 ) );
			}

			chunks = new Chunk[chunkCount];
			for ( int i = 0; i < chunkCount; i++ )
			{
				var record = table.AsSpan( (entries.Length + i) * RecordSize, RecordSize );
				uint first = U32( record, 12 ), second = U32( record, 28 );
				if ( encrypted ) Unlock( record, first, second );
				// The keys lie inside what is encrypted, but aren't themselves
				chunks[i] = new Chunk { Offset = I64( record, 0 ), Size = (int)U32( record, 8 ), Key = first, Packed = I64( record, 16 ), PackedSize = (int)U32( record, 24 ) };
			}
			Array.Sort( chunks, ( a, b ) => a.Offset.CompareTo( b.Offset ) );
		}

		public byte[] Read( Entry entry ) => Read( entry, 0, entry.Size );

		/// <summary>Up to <paramref name="count"/> bytes of a file from <paramref name="start"/> (fewer at its end).</summary>
		public byte[] Read( Entry entry, int start, int count )
		{
			if ( start < 0 || start > entry.Size ) throw new ArgumentOutOfRangeException( nameof( start ) );
			var result = new byte[Math.Clamp( count, 0, entry.Size - start )];
			long from = entry.Offset + start;
			int done = 0;
			for ( int i = ChunkAt( from ); done < result.Length; i++ )
			{
				if ( i < 0 || i >= chunks.Length ) throw new InvalidDataException( $"{Name}: a file reaches past the archive's last chunk" );
				var data = ReadChunk( chunks[i] );
				int skip = (int)(from + done - chunks[i].Offset);
				int take = Math.Min( data.Length - skip, result.Length - done );
				if ( skip < 0 || take <= 0 ) throw new InvalidDataException( $"{Name}: its chunks leave a gap" );
				Buffer.BlockCopy( data, skip, result, done, take );
				done += take;
			}
			return result;
		}

		/// <summary>The compressed, decrypted bytes and unpacked size of the chunk a file starts in, for checking the decoder.</summary>
		public (byte[] Packed, int Size) RawChunk( Entry entry )
		{
			var chunk = chunks[ChunkAt( entry.Offset )];
			return (ReadPacked( chunk ), chunk.Size);
		}

		int ChunkAt( long offset )
		{
			int low = 0, high = chunks.Length - 1;
			while ( low < high )
			{
				int middle = (low + high + 1) / 2;
				if ( chunks[middle].Offset <= offset ) low = middle;
				else high = middle - 1;
			}
			return low;
		}

		byte[] ReadPacked( Chunk chunk )
		{
			var packed = ReadAt( chunk.Packed, chunk.PackedSize );
			if ( encrypted ) Unlock( packed, chunk );
			return packed;
		}

		// The last chunks read: small files share them, and a model reads its parts one after another
		readonly Dictionary<long, byte[]> recent = new Dictionary<long, byte[]>();
		readonly Queue<long> order = new Queue<long>();
		const int Kept = 8;

		byte[] ReadChunk( Chunk chunk )
		{
			lock ( recent ) if ( recent.TryGetValue( chunk.Offset, out var known ) ) return known;
			var data = new byte[chunk.Size];
			Oodle.Decompress( ReadPacked( chunk ), data );
			lock ( recent )
			{
				if ( recent.TryAdd( chunk.Offset, data ) ) order.Enqueue( chunk.Offset );
				while ( order.Count > Kept ) recent.Remove( order.Dequeue() );
			}
			return data;
		}

		byte[] ReadAt( long offset, int count )
		{
			var data = new byte[count];
			lock ( stream )
			{
				stream.Position = offset;
				int done = 0;
				while ( done < count )
				{
					int read = stream.Read( data, done, count - done );
					if ( read <= 0 ) throw new EndOfStreamException( $"{Name} ends early" );
					done += read;
				}
			}
			return data;
		}

		/// <summary>Decrypts a 32-byte record, each half with a key made from one of its numbers.</summary>
		static void Unlock( Span<byte> record, uint first, uint second )
		{
			Span<byte> key = stackalloc byte[16];
			for ( int half = 0; half < 2; half++ )
			{
				BinaryPrimitives.WriteUInt64LittleEndian( key, HeaderKeyLow );
				BinaryPrimitives.WriteUInt64LittleEndian( key.Slice( 8 ), HeaderKeyHigh );
				BinaryPrimitives.WriteUInt32LittleEndian( key, half == 0 ? first : second );
				var (low, high) = Murmur3.Hash( key );
				Flip( record.Slice( half * 16 ), low );
				Flip( record.Slice( half * 16 + 8 ), high );
			}
		}

		static void Unlock( Span<byte> data, Chunk chunk )
		{
			Span<byte> key = stackalloc byte[16];
			BinaryPrimitives.WriteInt64LittleEndian( key, chunk.Offset );
			BinaryPrimitives.WriteInt32LittleEndian( key.Slice( 8 ), chunk.Size );
			BinaryPrimitives.WriteUInt32LittleEndian( key.Slice( 12 ), chunk.Key );
			var (low, high) = Murmur3.Hash( key );
			BinaryPrimitives.WriteUInt64LittleEndian( key, low ^ DataKeyLow );
			BinaryPrimitives.WriteUInt64LittleEndian( key.Slice( 8 ), high ^ DataKeyHigh );
			Span<byte> digest = stackalloc byte[16];
			Md5.HashShort( key, digest );
			ulong even = BinaryPrimitives.ReadUInt64LittleEndian( digest ), odd = BinaryPrimitives.ReadUInt64LittleEndian( digest.Slice( 8 ) );
			int i = 0;
			for ( ; i + 16 <= data.Length; i += 16 )
			{
				Flip( data.Slice( i ), even );
				Flip( data.Slice( i + 8 ), odd );
			}
			for ( ; i < data.Length; i++ ) data[i] ^= digest[i & 15];
		}

		static void Flip( Span<byte> at, ulong with ) => BinaryPrimitives.WriteUInt64LittleEndian( at, BinaryPrimitives.ReadUInt64LittleEndian( at ) ^ with );
		static uint U32( ReadOnlySpan<byte> data, int at ) => BinaryPrimitives.ReadUInt32LittleEndian( data.Slice( at ) );
		static long I64( ReadOnlySpan<byte> data, int at ) => BinaryPrimitives.ReadInt64LittleEndian( data.Slice( at ) );

		public void Dispose() => stream.Dispose();
	}
}

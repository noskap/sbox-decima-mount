using System;
using System.IO;

namespace DecimaEngine.Formats
{
	/// <summary>Bytes kept apart from the object they belong to, so they can be loaded when wanted.</summary>
	public sealed class DataSource
	{
		/// <summary>The first game: the file they are in.</summary>
		public string Path;
		/// <summary>The second game: the number of the file they are in.</summary>
		public int File = -1;
		public long Offset;
		public int Length;
	}

	public sealed class VertexElement
	{
		public int Offset, Storage, Slots, Use;
	}

	public sealed class VertexStream
	{
		public int Stride;
		public VertexElement[] Elements;
		/// <summary>Null when the data is the mesh's, read with it.</summary>
		public byte[] Data;
	}

	/// <summary>What a VertexArrayResource holds.</summary>
	public sealed class VertexArray
	{
		public int Count;
		public bool Streaming;
		public VertexStream[] Streams;

		internal static VertexArray Read( ObjectReader reader )
		{
			var result = new VertexArray { Count = reader.I32() };
			int streams = reader.I32();
			result.Streaming = reader.U8() != 0;
			if ( streams < 0 || streams > 64 ) throw new InvalidDataException( $"A vertex array of {streams} streams" );
			result.Streams = new VertexStream[streams];
			for ( int i = 0; i < streams; i++ )
			{
				reader.Skip( 4 ); // flags
				var stream = result.Streams[i] = new VertexStream { Stride = reader.I32() };
				int elements = reader.I32();
				if ( elements < 0 || elements > 64 ) throw new InvalidDataException( $"A vertex of {elements} elements" );
				stream.Elements = new VertexElement[elements];
				for ( int k = 0; k < elements; k++ )
					stream.Elements[k] = new VertexElement { Offset = reader.U8(), Storage = reader.U8(), Slots = reader.U8(), Use = reader.U8() };
				reader.Skip( 16 ); // checksum
				if ( !result.Streaming ) stream.Data = reader.Bytes( checked( stream.Stride * result.Count ) );
			}
			return result;
		}
	}

	/// <summary>What an IndexArrayResource holds.</summary>
	public sealed class IndexArray
	{
		public int Count, Stride;
		public bool Streaming;
		public byte[] Data;

		internal static IndexArray Read( ObjectReader reader )
		{
			var result = new IndexArray { Count = reader.I32() };
			// An empty one ends here in neither game: the rest follows all the same
			reader.Skip( 4 ); // flags
			result.Stride = reader.I32() == 0 ? 2 : 4;
			result.Streaming = reader.I32() != 0;
			reader.Skip( 16 ); // checksum
			if ( !result.Streaming ) result.Data = reader.Bytes( checked( result.Count * result.Stride ) );
			return result;
		}
	}

	/// <summary>
	/// A picture as the games store it: every mip, largest first, the largest ones perhaps in a <see cref="DataSource"/> and
	/// the rest here.
	/// </summary>
	public sealed class TextureData
	{
		public int Kind, Width, Height, Depth, Mips, Format;
		public int ColorSpace;
		/// <summary>Mips in <see cref="Source"/>, whose bytes come before <see cref="Data"/>.</summary>
		public int OutsideMips;
		public DataSource Source;
		public byte[] Data;
		/// <summary>The second game: where each outside mip starts in the source, when it is shared by a texture set.</summary>
		public int[] MipOffsets;

		internal static TextureData ReadHeader( ObjectReader reader, bool second )
		{
			var result = new TextureData
			{
				Kind = reader.U16(), Width = reader.U16() & 0x3FFF, Height = reader.U16() & 0x3FFF, Depth = reader.U16(), Mips = reader.U8(), Format = reader.U8(),
			};
			reader.Skip( 1 );
			result.ColorSpace = reader.U8();
			reader.Skip( 4 + 16 );
			return result;
		}

		/// <summary>The bytes of a mip, and of how many blocks across and down it is.</summary>
		public (int Bytes, int Across, int Down) MipSize( int mip )
		{
			int width = Math.Max( 1, Width >> mip ), height = Math.Max( 1, Height >> mip );
			if ( PixelFormat.BlockBytes( Format ) is > 0 and var block )
			{
				int across = (width + 3) / 4, down = (height + 3) / 4;
				return (across * down * block, across, down);
			}
			return (width * height * PixelFormat.PixelBytes( Format ), width, height);
		}
	}

	public static class PixelFormat
	{
		public const int Rgba8 = 12, Bgra8 = 13, R32Float = 18, RgbaFloat16 = 19, Rgba8Unorm = 29, Rg8 = 30, R8 = 31, R16 = 28, Bc1 = 66, Bc2 = 67, Bc3 = 68, Bc4 = 69, Bc4S = 70, Bc5 = 71, Bc5S = 72, Bc6U = 73, Bc6S = 74, Bc7 = 75;

		/// <summary>Bytes of a block of 4 by 4 pixels, or 0 for a format without blocks.</summary>
		public static int BlockBytes( int format ) => format switch { Bc1 or Bc4 or Bc4S => 8, Bc2 or Bc3 or Bc5 or Bc5S or Bc6U or Bc6S or Bc7 => 16, _ => 0 };

		public static int PixelBytes( int format ) => format switch
		{
			Rgba8 or Bgra8 or Rgba8Unorm => 4, RgbaFloat16 => 8, Rg8 => 2, R8 => 1, R16 or 22 => 2, 18 or 21 or 27 => 4, 15 or 23 => 16, 26 => 8, _ => 0,
		};
	}
}

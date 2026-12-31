using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DecimaEngine.Formats
{
	/// <summary>Wraps a game's picture as a DDS file, which s&amp;box loads as it is.</summary>
	public static class Dds
	{
		const int HeaderSize = 148;

		static int Dxgi( int format ) => format switch
		{
			PixelFormat.Rgba8 or PixelFormat.Rgba8Unorm => 28, PixelFormat.Bgra8 => 87, PixelFormat.RgbaFloat16 => 10, PixelFormat.Rg8 => 49, PixelFormat.R8 => 61, PixelFormat.R16 => 56,
			PixelFormat.Bc1 => 71, PixelFormat.Bc2 => 74, PixelFormat.Bc3 => 77, PixelFormat.Bc4 => 80, PixelFormat.Bc4S => 81, PixelFormat.Bc5 => 83, PixelFormat.Bc5S => 84,
			PixelFormat.Bc6U => 95, PixelFormat.Bc6S => 96, PixelFormat.Bc7 => 98, _ => 0,
		};

		/// <summary>
		/// The picture with its mips from the first at most <paramref name="largest"/> across, or null when it is of a kind or
		/// format this can't carry. Only the mips wanted are read.
		/// </summary>
		public static byte[] From( TextureData texture, Func<DataSource, byte[]> read, int largest )
		{
			int dxgi = Dxgi( texture.Format );
			if ( dxgi == 0 || texture.Kind != 0 || texture.Width < 1 || texture.Height < 1 ) return null;
			int mips = Math.Max( 1, texture.Mips );
			int first = 0;
			while ( first < mips - 1 && Math.Max( texture.Width, texture.Height ) >> first > largest ) first++;

			var parts = new List<byte[]>();
			int total = 0, outside = Math.Min( texture.OutsideMips, mips );
			if ( first < outside && texture.Source is { } source )
			{
				if ( texture.MipOffsets is { } offsets )
				{
					for ( int m = first; m < outside && m < offsets.Length; m++ ) parts.Add( read( Part( source, offsets[m], texture.MipSize( m ).Bytes ) ) );
				}
				else
				{
					int skip = 0, length = 0;
					for ( int m = 0; m < outside; m++ )
						if ( m < first ) skip += texture.MipSize( m ).Bytes; else length += texture.MipSize( m ).Bytes;
					parts.Add( read( Part( source, skip, Math.Min( length, source.Length - skip ) ) ) );
				}
			}
			int at = 0;
			for ( int m = outside; m < first; m++ ) at += texture.MipSize( m ).Bytes;
			int inside = 0, kept = Math.Max( 0, outside - first );
			for ( int m = Math.Max( first, outside ); m < mips; m++ )
			{
				int bytes = texture.MipSize( m ).Bytes;
				if ( texture.Data is null || at + inside + bytes > texture.Data.Length ) break;
				inside += bytes;
				kept++;
			}
			if ( inside > 0 ) parts.Add( texture.Data.AsSpan( at, inside ).ToArray() );
			if ( kept == 0 ) return null;
			foreach ( var part in parts ) total += part.Length;

			var file = new byte[HeaderSize + total];
			int width = Math.Max( 1, texture.Width >> first ), height = Math.Max( 1, texture.Height >> first );
			void Put( int offset, int value ) => BinaryPrimitives.WriteInt32LittleEndian( file.AsSpan( offset ), value );
			Put( 0, 0x20534444 );
			Put( 4, 124 );
			Put( 8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000 );
			Put( 12, height );
			Put( 16, width );
			Put( 20, texture.MipSize( first ).Bytes );
			Put( 28, kept );
			Put( 76, 32 );
			Put( 80, 4 );
			Put( 84, 0x30315844 ); // "DX10"
			Put( 108, 0x1000 | 0x8 | 0x400000 );
			Put( 128, dxgi );
			Put( 132, 3 ); // a flat picture
			Put( 140, 1 );
			int to = HeaderSize;
			foreach ( var part in parts ) { part.CopyTo( file, to ); to += part.Length; }
			return file;
		}

		static DataSource Part( DataSource source, int skip, int length ) => new DataSource { Path = source.Path, File = source.File, Offset = source.Offset + skip, Length = length };
	}
}
using System;
using System.Collections.Generic;
using System.IO;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// One of Death Stranding's ".core" files: objects one after another, each with the hash of its type and its size.
	/// Those of a type we have no layout for are stepped over.
	/// </summary>
	public sealed class CoreFile
	{
		public string Path;
		public readonly List<DecimaObject> Objects = new List<DecimaObject>();
		public readonly Dictionary<ObjectId, DecimaObject> ById = new Dictionary<ObjectId, DecimaObject>();
		/// <summary>What couldn't be read, by type.</summary>
		public readonly List<string> Problems = new List<string>();

		public static CoreFile Read( string path, byte[] data, TypeSet types, Predicate<TypeInfo> wanted = null )
		{
			var file = new CoreFile { Path = path };
			for ( int at = 0; at + 12 <= data.Length; )
			{
				ulong hash = BitConverter.ToUInt64( data, at );
				int size = BitConverter.ToInt32( data, at + 8 );
				at += 12;
				if ( size < 0 || size > data.Length - at ) throw new InvalidDataException( $"{path}: an object runs past the file's end" );
				var type = types.Find( hash );
				if ( type is not null && ( wanted is null || wanted( type ) ) )
				{
					try
					{
						var reader = new Reader( data, at, at + size );
						var item = reader.Read( type );
						if ( reader.Left != 0 ) throw new InvalidDataException( $"{reader.Left} of {size} bytes left over" );
						item.File = file;
						file.Objects.Add( item );
						file.ById[item.Id] = item;
					}
					catch ( Exception e ) when ( e is InvalidDataException or OverflowException or ArgumentException )
					{
						file.Problems.Add( $"{type.Name}: {e.Message}" );
					}
				}
				at += size;
			}
			return file;
		}

		sealed class Reader : ObjectReader
		{
			public Reader( byte[] data, int at, int end ) : base( data, at, end ) { }

			protected override object ReadPointer( FieldKind kind )
			{
				int how = U8();
				switch ( how )
				{
					case 0: return null;
					case 1 or 5: return new Link { Id = Id() };
					case 2 or 3: return new Link { Id = Id(), Path = String() };
					default: throw new InvalidDataException( $"A pointer of kind {how}" );
				}
			}

			protected override void ReadExtra( DecimaObject target )
			{
				switch ( target.Type.Name )
				{
					case "VertexArrayResource": target.Extra = VertexArray.Read( this ); break;
					case "IndexArrayResource": target.Extra = IndexArray.Read( this ); break;
					case "StaticMeshResource" or "RegularSkinnedMeshResource": target.Extra = Source(); break;
					case "Texture": target.Extra = Texture(); break;
					case "TextureList":
					{
						var list = new TextureData[I32()];
						for ( int i = 0; i < list.Length; i++ ) list[i] = Texture();
						target.Extra = list;
						break;
					}
					default: Skip( Left ); break;
				}
			}

			DataSource Source()
			{
				int length = I32();
				string path = System.Text.Encoding.UTF8.GetString( Bytes( length ) );
				Skip( 16 + 4 ); // name, channel
				return new DataSource { Path = path, Offset = (uint)I32(), Length = I32() };
			}

			TextureData Texture()
			{
				var texture = TextureData.ReadHeader( this, false );
				Skip( 4 ); // size of what follows
				int inside = I32(), outside = I32(), outsideMips = I32();
				Skip( 8 );
				if ( outside > 0 )
				{
					texture.OutsideMips = outsideMips;
					texture.Source = Source();
				}
				// What it says is inside can be more than there is
				texture.Data = Bytes( Math.Min( inside, Left ) );
				return texture;
			}
		}
	}
}

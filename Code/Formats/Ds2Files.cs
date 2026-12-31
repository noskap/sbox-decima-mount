using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// Death Stranding 2's files. The game has no files as such any more: its objects are in about a hundred thousand
	/// numbered groups, and "streaming_graph.core" says which types of object each holds, where its bytes are, which other
	/// groups it uses and what its pointers lead to. The objects follow each other with nothing between them, so every type
	/// in a group has to be read exactly to find the next. Safe to use from several threads once opened.
	/// </summary>
	public sealed class Ds2Files : IDecimaFiles, IDisposable
	{
		public const string GraphPath = "LocalCacheWinGame/package/streaming_graph.core";

		public struct Group
		{
			public int Id, Objects;
			public int SubGroupStart, SubGroupCount, RootStart, RootCount, SpanStart, SpanCount, TypeStart, TypeCount, LinkStart, LinkSize, LocatorStart, LocatorCount;
		}

		struct Span
		{
			public int File, Length;
			public uint Offset;
		}

		public readonly TypeSet Types = new TypeSet( TypeTables.DeathStranding2 );
		public Group[] Groups { get; private set; } = Array.Empty<Group>();
		public string[] Files { get; private set; } = Array.Empty<string>();
		public ulong[] TypeHashes { get; private set; } = Array.Empty<ulong>();
		/// <summary>The type of every object of every group, as a place in <see cref="TypeHashes"/>.</summary>
		public ushort[] ObjectTypes { get; private set; } = Array.Empty<ushort>();

		readonly Ds2Archive[] archives;
		readonly Dictionary<int, int> places = new Dictionary<int, int>();
		ulong[] locators;
		Span[] spans;
		int[] subGroups, rootIndices;
		readonly byte[] links;

		/// <summary>Opens the packages; <paramref name="open"/> gives null for a file that isn't there.</summary>
		public Ds2Files( Func<string, Stream> open )
		{
			byte[] graph;
			using ( var archive = new Ds2Archive( open( GraphPath ) ?? throw new FileNotFoundException( GraphPath ) ) ) graph = archive.Read( 0, checked( (int)archive.Length ) );
			var (linkFile, linkSize) = ReadGraph( new Plain( graph ) );
			for ( int i = 0; i < Groups.Length; i++ ) places[Groups[i].Id] = i;
			archives = new Ds2Archive[Files.Length];
			for ( int i = 0; i < Files.Length; i++ )
				if ( open( Files[i].Replace( "cache:", "LocalCacheWinGame/" ).Replace( "source:", "" ) ) is { } stream ) archives[i] = new Ds2Archive( stream );
			links = archives[linkFile].Read( 0, linkSize );
		}

		sealed class Plain : ObjectReader
		{
			public Plain( byte[] data ) : base( data, 0, data.Length ) { }
			protected override object ReadPointer( FieldKind kind ) => throw new InvalidDataException( "A pointer where none belongs" );
			protected override void ReadExtra( DecimaObject target ) { }
		}

		(int LinkFile, int LinkSize) ReadGraph( ObjectReader reader )
		{
			var type = Types.Get( "StreamingGraphResource" );
			if ( reader.U64() != type.Hash ) throw new InvalidDataException( "The streaming graph isn't one this version knows" );
			reader.Skip( 4 );
			int linkFile = 0, linkSize = 0;
			byte[] table = null;
			foreach ( var field in type.FieldNames )
				switch ( field )
				{
					case "ObjectUUID": reader.Skip( 16 ); break;
					case "IsPacked": reader.Skip( 1 ); break;
					case "TypeHashes": TypeHashes = Each( reader, r => r.U64() ); break;
					case "TypeTableData": table = reader.Bytes( reader.I32() ); break;
					case "LinkTableID": linkFile = (int)reader.I64(); break;
					case "LinkTableSize": linkSize = reader.I32(); break;
					case "LocatorTable": locators = Each( reader, r => r.U64() ); break;
					case "ArrayTable": reader.Skip( reader.I32() * 4 ); break;
					case "SpanTable": spans = Each( reader, r => new Span { File = r.I32() & 0x7FFFFFFF, Length = r.I32(), Offset = (uint)r.I32() } ); break;
					case "Groups": Groups = Each( reader, ReadGroupInfo ); break;
					case "SubGroups": subGroups = Each( reader, r => r.I32() ); break;
					case "RootUUIDs": reader.Skip( reader.I32() * 16 ); break;
					case "RootIndices": rootIndices = Each( reader, r => r.I32() ); break;
					case "Files": Files = Each( reader, r => r.String() ); return End();
					default: throw new InvalidDataException( $"The streaming graph has an unknown field {field}" );
				}
			return End();

			(int, int) End()
			{
				// The type table: five numbers, then the types' places
				ObjectTypes = new ushort[BitConverter.ToInt32( table, 8 )];
				Buffer.BlockCopy( table, 20, ObjectTypes, 0, ObjectTypes.Length * 2 );
				return (linkFile, linkSize);
			}
		}

		static T[] Each<T>( ObjectReader reader, Func<ObjectReader, T> read )
		{
			var result = new T[reader.I32()];
			for ( int i = 0; i < result.Length; i++ ) result[i] = read( reader );
			return result;
		}

		static Group ReadGroupInfo( ObjectReader r )
		{
			var group = new Group { Id = r.I32(), Objects = r.I32() };
			r.Skip( 8 );
			(group.SubGroupStart, group.SubGroupCount, group.RootStart, group.RootCount) = (r.I32(), r.I32(), r.I32(), r.I32());
			(group.SpanStart, group.SpanCount, group.TypeStart, group.TypeCount) = (r.I32(), r.I32(), r.I32(), r.I32());
			(group.LinkStart, group.LinkSize, group.LocatorStart, group.LocatorCount) = (r.I32(), r.I32(), r.I32(), r.I32());
			r.Skip( r.I32() * 16 );
			return group;
		}

		/// <summary>The place of a group by its number, or -1.</summary>
		public int PlaceOf( int id ) => places.TryGetValue( id, out int place ) ? place : -1;

		/// <summary>The type of an object, without reading it.</summary>
		public TypeInfo TypeOf( int group, int index ) => Types.Find( TypeHashes[ObjectTypes[Groups[group].TypeStart + index]] );

		/// <summary>The places in the group of the objects other groups may point to.</summary>
		public IEnumerable<int> Roots( int group )
		{
			for ( int i = 0; i < Groups[group].RootCount; i++ ) yield return rootIndices[Groups[group].RootStart + i];
		}

		// ---- Objects

		readonly Dictionary<int, DecimaObject[]> recent = new Dictionary<int, DecimaObject[]>();
		readonly Queue<int> order = new Queue<int>();
		int held;

		/// <summary>What stopped a group from being read to its end, by its place.</summary>
		public readonly Dictionary<int, string> Broken = new Dictionary<int, string>();

		/// <summary>The objects of the group at a place in <see cref="Groups"/>. Those after one that can't be read are null.</summary>
		public DecimaObject[] Open( int place )
		{
			lock ( recent ) if ( recent.TryGetValue( place, out var known ) ) return known;
			var group = Groups[place];
			var objects = new DecimaObject[group.TypeCount];
			int index = 0;
			var reader = new Reader( this, place );
			try
			{
				for ( int s = 0; s < group.SpanCount; s++ )
				{
					var span = spans[group.SpanStart + s];
					reader.Take( ReadFile( span.File, span.Offset, span.Length ) );
					while ( reader.Left > 0 )
					{
						var type = Types.Find( TypeHashes[ObjectTypes[group.TypeStart + index]] ) ?? throw new InvalidDataException( "an object of an unknown type" );
						var item = reader.Read( type );
						(item.Group, item.Index) = (place, index);
						objects[index++] = item;
					}
				}
			}
			catch ( Exception e )
			{
				lock ( recent ) Broken[place] = $"{( index < objects.Length ? TypeOf( place, index )?.Name : "end" )}: {e.Message}";
			}
			lock ( recent )
			{
				if ( recent.TryAdd( place, objects ) ) { order.Enqueue( place ); held += objects.Length; }
				while ( order.Count > 1 && ( order.Count > 512 || held > 300000 ) && recent.Remove( order.Dequeue(), out var old ) ) held -= old.Length;
			}
			return objects;
		}

		sealed class Reader : ObjectReader
		{
			readonly Ds2Files files;
			readonly int place;
			readonly Group group;
			int link, locator;

			public Reader( Ds2Files files, int place ) : base( Array.Empty<byte>(), 0, 0 )
			{
				(this.files, this.place, group) = (files, place, files.Groups[place]);
				link = group.LinkStart;
			}

			public void Take( byte[] data ) => (Data, At, End) = (data, 0, data.Length);

			protected override object ReadPointer( FieldKind kind )
			{
				if ( U8() == 0 ) return null;
				if ( kind == FieldKind.IdRef ) return new Link { Id = Id() };

				// Where it leads is in the link table: perhaps a group, and a place in it
				int first = files.links[link++];
				int target = -1, index;
				if ( (first & 0x40) != 0 )
				{
					target = Number( first & 0xBF );
					index = Number( files.links[link++] );
				}
				else index = Number( first );

				if ( kind == FieldKind.StreamingRef )
				{
					if ( target < 0 || !files.places.TryGetValue( target, out int far ) ) return new Link(); // known by its name only
					return new Link { Group = far, Index = files.rootIndices[files.Groups[far].RootStart + index] };
				}
				int at = target < 0 ? place : files.places[files.subGroups[group.SubGroupStart + target]];
				return new Link { Group = at, Index = index };
			}

			int Number( int first )
			{
				int value = first & 0x7F;
				while ( (first & 0x80) != 0 )
				{
					first = files.links[link++];
					value = value << 7 | first & 0x7F;
				}
				return value;
			}

			protected override void Finished( DecimaObject target )
			{
				if ( target.Type.Name == "StreamingDataSource" )
				{
					if ( target.Int( "Channel" ) == 0xFF || target.Int( "Length" ) <= 0 ) return;
					if ( locator >= group.LocatorCount ) throw new InvalidDataException( "more data sources than the group lists" );
					ulong at = files.locators[group.LocatorStart + locator++];
					target.Extra = new DataSource { File = (int)(at & 0xFFFFFF), Offset = (long)(at >> 24) + target.Int( "Offset" ), Length = (int)target.Int( "Length" ) };
				}
				else if ( target.Extra is null && target.Part( "StreamingDataSource" )?.Extra is DataSource source ) target.Extra = source;
				else if ( target.Extra is TextureData { Source: null, OutsideMips: > 0 } texture && target.Part( "StreamingDataSource" )?.Extra is DataSource own ) texture.Source = own;
			}

			protected override void ReadExtra( DecimaObject target )
			{
				switch ( target.Type.Name )
				{
					case "VertexArrayResource": target.Extra = VertexArray.Read( this ); break;
					case "IndexArrayResource": target.Extra = IndexArray.Read( this ); break;
					case "Texture": target.Extra = Texture(); break;
					case "TextureList":
					{
						var list = new TextureData[I32()];
						for ( int i = 0; i < list.Length; i++ )
						{
							Skip( 8 ); // where its data is
							list[i] = Texture();
						}
						target.Extra = list;
						break;
					}
					case "UITexture":
					{
						bool moving = U8() != 0;
						int small = I32(), large = I32();
						foreach ( int size in new[] { small, large } )
							if ( size > 0 && moving ) Frames();
							else if ( size > 0 ) Texture();
						break;
					}
					case "UITextureFrames": Frames(); break;
					case "DataBufferResource":
					{
						int count = I32();
						if ( count == 0 ) break;
						bool outside = I32() != 0;
						Skip( 8 );
						int stride = I32();
						if ( !outside ) Skip( checked( stride * count ) );
						break;
					}
					case "ShaderResource" or "ShaderFromFileResource" or "ShaderFromGraphResource": Skip( 4 + 16 + 16 + 9 ); break;
					case "ZivaRTResource": Skip( I32() ); break;
					case "LocalizedTextResource":
						for ( int i = 0; i < 27; i++ )
						{
							Skip( U16() );
							Skip( U16() );
							Skip( 1 );
						}
						break;
					case "PhysicsShapeResource" or "PhysicsSimpleShapeResource" or "PhysicsMultiShapeResource" or "PhysicsMultiMaterialShapeResource": new JoltSkipper( this ).ShapeTree(); break;
					case "PhysicsRagdollResource": new JoltSkipper( this ).Ragdoll(); break;
					case "FacialRigSettingWithLODResource": new FaceRigSkipper( this ).Skip(); break;
					default: throw new InvalidDataException( "it has data of its own that isn't understood" );
				}
			}

			void Frames()
			{
				Skip( I32() );
				Skip( checked( I32() * 8 ) );
				Skip( 5 * 4 + 8 );
			}

			TextureData Texture()
			{
				var texture = TextureData.ReadHeader( this, true );
				int total = I32();
				Skip( 8 );
				texture.OutsideMips = I32();
				texture.Data = Bytes( total - 12 );
				return texture;
			}
		}

		// ---- What models are built from

		public bool Second => true;

		public DecimaObject Follow( DecimaObject owner, Link link )
		{
			if ( link is null || link.Group < 0 ) return null;
			var objects = Open( link.Group );
			var target = link.Index < objects.Length ? objects[link.Index] : null;
			// The large mips of a set's pictures are together, in the set's own data
			if ( target?.Extra is TextureData { Source: null, OutsideMips: > 0 } texture && Follow( target, target.Link( "TextureSetParent" ) ) is { } set && set.Extra is DataSource source )
			{
				texture.MipOffsets = ( target["StreamingMipOffsets"] as uint[] )?.Select( o => (int)o ).ToArray();
				texture.Source = source;
			}
			return target;
		}

		public byte[] Read( DataSource source ) => ReadFile( source.File, source.Offset, source.Length );

		byte[] ReadFile( int file, long offset, int length ) => ( archives[file] ?? throw new FileNotFoundException( $"{Files[file]} isn't installed" ) ).Read( offset, length );

		/// <summary>The game keeps no names but the ones of the pictures its texture sets were made from.</summary>
		public string NameOf( DecimaObject item )
		{
			if ( item.Type.Name != "TextureSet" ) return "";
			foreach ( var picture in item.List( "TextureDesc" ) )
				if ( ( (DecimaObject)picture ).String( "Path" ) is { Length: > 0 } path ) return path.Substring( path.IndexOf( ':' ) + 1 ).Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();
			return "";
		}

		public void Dispose()
		{
			foreach ( var archive in archives ) archive?.Dispose();
		}
	}
}

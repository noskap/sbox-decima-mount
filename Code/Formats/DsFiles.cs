using System;
using System.Collections.Generic;
using System.IO;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// Death Stranding's files: its archives, the patch hiding what is in the others, and the game's own list of its files
	/// ("prefetch/fullgame.prefetch"), which gives them their names. Safe to use from several threads once opened.
	/// </summary>
	public sealed class DsFiles : IDecimaFiles, IDisposable
	{
		/// <summary>The archives, named by a hash, the most important first. The spoken languages' own aren't needed.</summary>
		static readonly string[] Archives = { "patch", "initial", "remainder", "area00", "area01", "area02", "area04", "beach01", "warrior01", "warrior02", "warrior03", "frange01" };

		public readonly TypeSet Types = new TypeSet( TypeTables.DeathStranding );
		/// <summary>Every named file, without ".core".</summary>
		public string[] Names { get; private set; } = Array.Empty<string>();
		public int Count => files.Count;
		public int ArchiveCount => packs.Count;

		readonly List<Packfile> packs = new List<Packfile>();
		readonly Dictionary<ulong, (int Pack, Packfile.Entry Entry)> files = new Dictionary<ulong, (int, Packfile.Entry)>();

		public static string ArchivePath( string name )
		{
			var (low, high) = Murmur3.Hash( System.Text.Encoding.UTF8.GetBytes( name ) );
			var bytes = new byte[16];
			System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian( bytes, low );
			System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian( bytes.AsSpan( 8 ), high );
			return $"data/{Convert.ToHexString( bytes ).ToLowerInvariant()}.bin";
		}

		/// <summary>Opens the archives; <paramref name="open"/> gives null for one that isn't installed.</summary>
		public DsFiles( Func<string, Stream> open )
		{
			foreach ( var name in Archives )
			{
				var stream = open( ArchivePath( name ) );
				if ( stream is null ) continue;
				var pack = new Packfile( stream, name );
				foreach ( var entry in pack.Entries ) files.TryAdd( entry.Hash, (packs.Count, entry) );
				packs.Add( pack );
			}

			if ( ReadCore( "prefetch/fullgame.prefetch" ) is { } prefetch && prefetch.Objects.Count > 0 )
			{
				var list = prefetch.Objects[0].List( "Files" );
				Names = new string[list.Length];
				for ( int i = 0; i < list.Length; i++ ) Names[i] = ( list[i] as DecimaObject )?.String( "Path" ) ?? "";
			}
		}

		/// <summary>A file's name as the archives have it: with an extension, and no slash in front.</summary>
		static string Full( string path )
		{
			path = path.Replace( '\\', '/' ).TrimStart( '/' );
			return path.EndsWith( ".core" ) || path.EndsWith( ".stream" ) ? path : path + ".core";
		}

		public bool Has( string path ) => files.ContainsKey( Murmur3.HashPath( Full( path ) ) );

		public byte[] Read( string path ) => files.TryGetValue( Murmur3.HashPath( Full( path ) ), out var found ) ? packs[found.Pack].Read( found.Entry ) : null;

		public byte[] Read( DataSource source )
		{
			if ( !files.TryGetValue( Murmur3.HashPath( Full( source.Path ) + ".stream" ), out var found ) )
				throw new FileNotFoundException( $"{source.Path}.core.stream isn't in the archives" );
			var data = packs[found.Pack].Read( found.Entry, checked( (int)source.Offset ), source.Length );
			if ( data.Length != source.Length ) throw new InvalidDataException( $"{source.Path}.core.stream is shorter than its object says" );
			return data;
		}

		/// <summary>The objects of a file, or null when there is no such file.</summary>
		public CoreFile ReadCore( string path, Predicate<TypeInfo> wanted = null ) => Read( path ) is { } data ? CoreFile.Read( path, data, Types, wanted ) : null;

		readonly Dictionary<string, CoreFile> recent = new Dictionary<string, CoreFile>();
		readonly Queue<string> order = new Queue<string>();

		/// <summary>As <see cref="ReadCore"/>, keeping the last few hundred: a model's parts share materials and skeletons.</summary>
		public CoreFile Open( string path )
		{
			path = path.Replace( '\\', '/' ).TrimStart( '/' );
			lock ( recent ) if ( recent.TryGetValue( path, out var known ) ) return known;
			var file = ReadCore( path );
			lock ( recent )
			{
				if ( recent.TryAdd( path, file ) ) order.Enqueue( path );
				while ( order.Count > 256 ) recent.Remove( order.Dequeue() );
			}
			return file;
		}

		public bool Second => false;

		public DecimaObject Follow( DecimaObject owner, Link link )
		{
			if ( link is null ) return null;
			var file = link.Path is null ? owner.File : Open( link.Path );
			return file is not null && file.ById.TryGetValue( link.Id, out var found ) ? found : null;
		}

		public string NameOf( DecimaObject item ) => item.File?.Path ?? "";

		public void Dispose()
		{
			foreach ( var pack in packs ) pack.Dispose();
			packs.Clear();
			files.Clear();
		}
	}
}

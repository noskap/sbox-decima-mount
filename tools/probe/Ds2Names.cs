using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DecimaEngine.Formats;

/// <summary>
/// Works out what Death Stranding 2's models are called. The game keeps no names, but its texture sets remember the pictures
/// they were made from, and those lie in the folder of the thing they were painted for. So a model is named after the folder
/// most of its triangles are textured from. It takes a pass over the whole game, which is why it is done here and not in the mount.
/// </summary>
static class Ds2Names
{
	sealed class Node
	{
		public string Type;
		public (int, int)[] Children = Array.Empty<(int, int)>();
		public (int, int)[] Shown = Array.Empty<(int, int)>(); // the children a model is made of, without lesser levels of detail
		public (int, int)[] Primitives = Array.Empty<(int, int)>();
		public int Count;
		public string[] Paths = Array.Empty<string>();
		public Dictionary<string, long> Folders;
		public long Triangles = -1;
	}

	static readonly HashSet<string> art = new() { "ArtPartsDataResource", "ArtPartsModelResource", "ArtPartsCoverModelSettingResource", "ModelPartResource", "SkinnedModelResource", "ArtPartsSubModelWithChildrenResource" };
	static readonly HashSet<string> mesh = new() { "LodMeshResource", "MultiMeshResource", "StaticMeshResource", "RegularSkinnedMeshResource" };

	public static void Make( string[] args )
	{
		using var files = Ds2.Open();
		var nodes = new ConcurrentDictionary<(int, int), Node>();
		Parallel.For( 0, files.Groups.Length, g =>
		{
			foreach ( var item in files.Open( g ) )
			{
				if ( item is null ) continue;
				var node = new Node { Type = item.Type.Name };
				(int, int)[] To( params object[] links ) => links.SelectMany( l => l is object[] many ? many : new[] { l } ).OfType<Link>().Where( l => l.Group >= 0 ).Select( l => (l.Group, l.Index) ).ToArray();
				switch ( node.Type )
				{
					case "TextureSet": node.Paths = item.List( "TextureDesc" ).Select( d => ( (DecimaObject)d ).String( "Path" ) ).Where( p => p.Length > 0 ).Take( 1 ).ToArray(); break;
					case "Texture": node.Shown = To( item["TextureSetParent"] ); break;
					case "RenderEffectResource":
						node.Shown = item.List( "TechniqueSets" ).Take( 1 ).SelectMany( s => ( (DecimaObject)s ).List( "RenderTechniques" ) ).SelectMany( t => ( (DecimaObject)t ).List( "TextureBindings" ) ).SelectMany( b => To( ( (DecimaObject)b )["TextureResource"] ) ).Distinct().ToArray();
						break;
					case "ShadingGroup": node.Shown = To( item["RenderEffect"] ); break;
					case "PrimitiveResource": node.Count = (int)item.Int( "EndIndex" ) / 3; break;
					case "StaticMeshResource" or "RegularSkinnedMeshResource": node.Shown = To( item["ShadingGroups"] ); node.Primitives = To( item["Primitives"] ); break;
					case "LodMeshResource": node.Children = To( item.List( "RuntimeMeshes" ).Select( m => ( (DecimaObject)m )["Mesh"] ).ToArray() ); node.Shown = node.Children.Take( 1 ).ToArray(); break;
					case "MultiMeshResource": node.Shown = To( item["Meshes"] ); break;
					case "PrefabResource": node.Shown = To( item["ObjectCollection"] ); break;
					case "ObjectCollection": node.Shown = To( item["Objects"] ); break;
					case "StaticMeshInstance": node.Shown = To( item["Resource"] ); break;
					case "PrefabInstance": node.Shown = To( item["Prefab"] ); break;
					case "ModelPartResource": node.Shown = To( item["MeshResource"] ); break;
					case "ArtPartsCoverModelSettingResource": node.Shown = To( item["ModelResource"] ); break;
					case "ArtPartsModelResource": node.Children = To( item["ModelPartResources"] ); node.Shown = To( item["ExpandedModelPartResources"] ); break;
					case "SkinnedModelResource": node.Shown = item["ArtPartsDataResource"] is Link { Group: >= 0 } data ? To( data ) : To( item["ModelPartResources"] ); break;
					case "ArtPartsDataResource":
						node.Shown = To( item["MainModelResource"], item["CoverModelResources"], item["FacialAModelResource"], item["HairAModelResource"], item["ClothAModelResource"], item["ClothBModelResource"], item["ClothCModelResource"] );
						break;
					default: continue;
				}
				nodes[(g, item.Index)] = node;
			}
		} );
		Console.WriteLine( $"{nodes.Count} objects looked at" );

		var none = new Dictionary<string, long>();
		Dictionary<string, long> Folders( (int, int) at, int depth )
		{
			if ( depth > 24 || !nodes.TryGetValue( at, out var node ) ) return none;
			if ( node.Folders is not null ) return node.Folders;
			node.Folders = none; // in case it leads back here
			var result = new Dictionary<string, long>();
			void Add( Dictionary<string, long> from, long times ) { foreach ( var pair in from ) result[pair.Key] = result.GetValueOrDefault( pair.Key ) + pair.Value * times; }
			if ( node.Paths.Length > 0 ) result[Asset( node.Paths[0] )] = 1;
			for ( int i = 0; i < node.Shown.Length; i++ )
			{
				long size = i < node.Primitives.Length && nodes.TryGetValue( node.Primitives[i], out var primitive ) ? Math.Max( 1, primitive.Count ) : 1;
				Add( Folders( node.Shown[i], depth + 1 ), size );
			}
			return node.Folders = result;
		}

		long Triangles( (int, int) at, int depth )
		{
			if ( depth > 24 || !nodes.TryGetValue( at, out var node ) ) return 0;
			if ( node.Triangles >= 0 ) return node.Triangles;
			node.Triangles = 0;
			return node.Triangles = node.Primitives.Sum( p => nodes.TryGetValue( p, out var primitive ) ? primitive.Count : 0L ) + ( node.Primitives.Length > 0 ? 0 : node.Shown.Sum( c => Triangles( c, depth + 1 ) ) );
		}

		// What others are made of isn't listed on its own
		var inside = new HashSet<(int, int)>();
		var worn = new HashSet<(int, int)>();
		foreach ( var node in nodes.Values )
		{
			if ( mesh.Contains( node.Type ) ) { foreach ( var child in node.Children.Concat( node.Shown ) ) inside.Add( child ); }
			if ( art.Contains( node.Type ) ) foreach ( var child in node.Children.Concat( node.Shown ) ) worn.Add( child );
		}
		var lines = new List<(string Name, int Group, int Index, string Type, long Triangles)>();
		foreach ( var (at, node) in nodes.OrderBy( n => n.Key ) )
		{
			string home;
			if ( node.Type == "ArtPartsDataResource" ) home = "assembled";
			else if ( node.Type == "SkinnedModelResource" && node.Shown.Length > 0 && nodes.TryGetValue( node.Shown[0], out var worst ) && worst.Type == "ModelPartResource" ) home = "assembled";
			else if ( node.Type == "PrefabResource" && node.Shown.Length == 1 && nodes.TryGetValue( node.Shown[0], out var all ) && all.Shown.Count( c => nodes.TryGetValue( c, out var k ) && k.Type is "StaticMeshInstance" or "PrefabInstance" ) > 1 ) home = "prefabs";
			else if ( mesh.Contains( node.Type ) && !inside.Contains( at ) ) home = worn.Contains( at ) ? "parts" : "";
			else continue;
			var folders = Folders( at, 0 );
			if ( Triangles( at, 0 ) == 0 ) continue;
			if ( folders.Count == 0 && node.Type != "ArtPartsDataResource" && node.Shown.Length == 0 ) continue;
			string asset = folders.Where( f => f.Key.StartsWith( "models/" ) ).OrderByDescending( f => f.Value ).Select( f => f.Key.Substring( 7 ) ).FirstOrDefault() ?? "unnamed";
			lines.Add( (( home + "/" + asset ).TrimStart( '/' ), files.Groups[at.Item1].Id, at.Item2, node.Type, Triangles( at, 0 )) );
		}
		foreach ( var kind in lines.GroupBy( l => (l.Type, l.Name.Split( '/' )[0]) ).OrderByDescending( k => k.Count() ).Take( 30 ) ) Console.WriteLine( $"{kind.Count(),6} {kind.Key}, unnamed {kind.Count( k => k.Name.EndsWith( "unnamed" ) )}, {kind.Select( k => k.Name ).Distinct().Count()} names" );

		// The fullest first: number one of a person is the whole person, the rest are clothes and stand-ins
		var named = new List<(string Name, int Group, int Index, string Type)>();
		foreach ( var same in lines.GroupBy( l => l.Name ).OrderBy( s => s.Key, StringComparer.Ordinal ) )
		{
			int number = 0;
			string digits = new string( '0', same.Count().ToString().Length );
			foreach ( var line in same.OrderByDescending( l => l.Triangles ).ThenBy( l => l.Group ).ThenBy( l => l.Index ) )
				named.Add( (same.Key.EndsWith( "unnamed" ) ? $"{same.Key}/{line.Group}_{line.Index}" : same.Count() == 1 ? same.Key : $"{same.Key}/{( ++number ).ToString( digits )}", line.Group, line.Index, line.Type) );
		}
		File.WriteAllLines( args[1], named.Select( l => $"{l.Name}|{l.Group}|{l.Index}|{l.Type}" ) );

		using var packed = new MemoryStream();
		using ( var deflate = new DeflateStream( packed, CompressionLevel.SmallestSize, true ) )
			deflate.Write( Encoding.UTF8.GetBytes( string.Join( "\n", named.Select( l => $"{l.Name}|{l.Group}|{l.Index}" ) ) ) );
		string text = Convert.ToBase64String( packed.ToArray() );
		var code = new StringBuilder( "// Made by tools/probe (ds2names): what the second game's models are called, and where they are\n\nnamespace DecimaEngine.Formats\n{\n\tpublic static class Ds2ModelNames\n\t{\n" );
		code.Append( $"\t\t/// <summary>How many groups and objects the version of the game they were taken from had.</summary>\n\t\tpublic const int Groups = {files.Groups.Length}, Objects = {files.ObjectTypes.Length};\n\n\t\tpublic const string Packed =\n" );
		for ( int i = 0; i < text.Length; i += 4000 ) code.Append( $"\t\t\t\"{text.Substring( i, Math.Min( 4000, text.Length - i ) )}\"{( i + 4000 >= text.Length ? ";" : " +" )}\n" );
		code.Append( "\t}\n}\n" );
		File.WriteAllText( args[2], code.ToString() );
		Console.WriteLine( $"{named.Count} models, {text.Length / 1024} KB" );
	}

	/// <summary>The thing a picture was painted for: "ds/models/characters/sam_sam/core/x/textures/y.psd" is "models/characters/sam_sam/x".</summary>
	static string Asset( string path )
	{
		path = path.Substring( path.IndexOf( ':' ) + 1 ).Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();
		if ( path.StartsWith( "ds/" ) ) path = path.Substring( 3 );
		int end = path.IndexOf( "/textures/" );
		if ( end < 0 ) end = path.IndexOf( "/texture/" );
		if ( end < 0 ) end = Math.Max( 0, path.LastIndexOf( '/' ) );
		string folder = path.Substring( 0, end );
		if ( folder.EndsWith( "_textures" ) && folder.LastIndexOf( '/' ) is > 0 and var cut ) folder = folder.Substring( 0, cut );
		return folder.Replace( "/core/", "/" ).Replace( "/components/", "/" ).Replace( "/base/", "/" ).Replace( "/model/", "/" );
	}
}
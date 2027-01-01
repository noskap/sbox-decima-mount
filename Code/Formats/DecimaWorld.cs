using System;
using System.Collections.Generic;
using System.Linq;

namespace DecimaEngine.Formats
{
	using Matrix4x4 = System.Numerics.Matrix4x4;
	using Vector3 = System.Numerics.Vector3;

	/// <summary>One square of a region's ground: its heights, two to a metre, and the picture painted from above.</summary>
	public sealed class WorldTile
	{
		public int X, Y;
		public int Width, Height;
		/// <summary>Metres, row 0 at the tile's south edge.</summary>
		public float[] Heights;
		public TextureData Albedo;

		public float HeightAt( float u, float v )
		{
			if ( Heights is null || Width < 2 || Height < 2 ) return 0;
			float x = Math.Clamp( u, 0, 1 ) * ( Width - 1 ), y = Math.Clamp( v, 0, 1 ) * ( Height - 1 );
			int x0 = (int)x, y0 = (int)y, x1 = Math.Min( x0 + 1, Width - 1 ), y1 = Math.Min( y0 + 1, Height - 1 );
			float tx = x - x0, ty = y - y0;
			float a = Heights[y0 * Width + x0], b = Heights[y0 * Width + x1], c = Heights[y1 * Width + x0], d = Heights[y1 * Width + x1];
			return ( a + ( b - a ) * tx ) + ( ( c + ( d - c ) * tx ) - ( a + ( b - a ) * tx ) ) * ty;
		}
	}

	/// <summary>A prefab standing in the world. The transform is the game's: metres, y forward, z up.</summary>
	public sealed class WorldPlacement
	{
		public string Prefab;
		public Matrix4x4 Place;
	}

	/// <summary>A Death Stranding region, read from its tiles.</summary>
	public sealed class DecimaWorld
	{
		public string Id, Title, Folder;
		public float TileSize = 256;
		public readonly List<WorldTile> Tiles = new List<WorldTile>();
		public readonly List<WorldPlacement> Placements = new List<WorldPlacement>();
		public readonly List<string> Water = new List<string>();
		public readonly List<string> Problems = new List<string>();

		public const string Prologue = "_l000_area00";
		public const string Eastern = "_l100_area01";
		public const string Central = "_l200_area02";
		public const string Western = "_l400_area04";
		public const string Ww1 = "_l500_warrior01";
		public const string Ww2 = "_l510_warrior02";
		public const string Vietnam = "_l520_warrior03";
		public const string Beach = "_l600_beach01";
		public const string FiringRange = "_l700_frange01";

		/// <summary>The prefabs a region places, so the mount can register them as models.</summary>
		public static List<string> Prefabs( DsFiles files, string area )
		{
			var found = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			var scenes = ScenePlaces( files, area );
			foreach ( var path in PlacementFiles( files, area ) ) Collect( files, path, found, null, scenes );
			return found.OrderBy( n => n, StringComparer.OrdinalIgnoreCase ).ToList();
		}

		public static DecimaWorld Read( DsFiles files, string area, string title )
		{
			var world = new DecimaWorld { Id = area, Title = title, Folder = FolderOf( area ) };
			foreach ( var tile in TileNames( files, area ) )
			{
				if ( !TryTile( tile, out int x, out int y ) ) continue;
				try
				{
					if ( ReadTile( files, world.Folder, tile, x, y ) is { } ground ) world.Tiles.Add( ground );
				}
				catch ( Exception e )
				{
					world.Problems.Add( $"{tile}: {e.Message}" );
				}
				if ( WaterPath( world.Folder, tile ) is { } water && files.Has( water ) ) world.Water.Add( water );
			}
			var scenes = ScenePlaces( files, area );
			foreach ( var path in PlacementFiles( files, area ) ) Collect( files, path, null, world.Placements, scenes );
			return world;
		}

		/// <summary>Tile geometry, the environment file, and the mission scenes that place buildings and props.</summary>
		static IEnumerable<string> PlacementFiles( DsFiles files, string area )
		{
			string folder = FolderOf( area );
			foreach ( var tile in TileNames( files, area ) )
			{
				string prefix = $"{folder}/tiles/{tile}/layers/geometry/";
				foreach ( var name in files.Names )
					if ( name.StartsWith( prefix ) && files.Has( name ) && UseLayer( name.Substring( prefix.Length ) ) )
						yield return name;
			}
			string env = folder + "/leveldata/gl_env";
			foreach ( var name in files.Names )
				if ( ( name == env || name.StartsWith( env + "/" ) ) && files.Has( name ) && !name.Contains( "/superlow/" ) && !name.Contains( "generated_content" ) && !name.Contains( "baked_lod" ) )
					yield return name;
			foreach ( var name in files.Names )
				if ( UseMission( name, area ) && files.Has( name ) )
					yield return name;
		}

		/// <summary>
		/// Mission scenes hold scenery the tiles leave out: the firing range courses, the Beach strands, Edge Knot rubble.
		/// Cutscenes, lights, and layouts that rebuild the same ground are left out.
		/// </summary>
		static bool UseMission( string name, string area )
		{
			if ( !name.StartsWith( FolderOf( area ) + "/leveldata/gl_ld" ) || name.Contains( "generated_content" ) || name.Contains( "/superlow/" ) ) return false;
			if ( name.EndsWith( "_script" ) || name.Contains( "/demo/" ) || name.Contains( "scn_demo" ) || name.Contains( "_demo_" ) ) return false;
			if ( name.Contains( "/scn_lgt_" ) || name.Contains( "/lgt_" ) || name.Contains( "_light/" ) ) return false;
			if ( name.Contains( "/subspace/" ) || name.Contains( "/enemy/" ) || name.Contains( "/race/" ) || name.Contains( "/collections/" ) ) return false;
			if ( name.Contains( "_after" ) || name.Contains( "door_open" ) || name.Contains( "scn_00650_drift_ice" ) ) return false;
			// Each combat simulation rebuilds the same range. The training course is the one the map shows.
			if ( area == FiringRange && name.Contains( "/combat_training/" ) && !name.Contains( "/scn_tr_stage01/" ) ) return false;
			return true;
		}

		/// <summary>Scene files place their children relative to the scene, so a collection needs its scene's transform.</summary>
		static Dictionary<string, Matrix4x4> ScenePlaces( DsFiles files, string area )
		{
			var places = new Dictionary<string, Matrix4x4>( StringComparer.OrdinalIgnoreCase );
			string prefix = FolderOf( area ) + "/leveldata/";
			foreach ( var name in files.Names )
			{
				if ( !name.StartsWith( prefix ) || !files.Has( name ) || name.Contains( "generated_content" ) ) continue;
				if ( name.EndsWith( "_objects" ) || name.EndsWith( "_script" ) || name.EndsWith( "_nonstreaming" ) ) continue;
				CoreFile file;
				try { file = files.Open( name ); }
				catch { continue; }
				if ( file is null ) continue;
				foreach ( var scene in file.Objects )
				{
					if ( scene.Type.Name != "Scene" ) continue;
					var world = scene.Int( "ChildTransformsRelative" ) != 0 ? Placed( scene.Part( "Orientation" ) ) : Matrix4x4.Identity;
					places[name] = world;
					if ( scene.Link( "ObjectCollection" )?.Path is { Length: > 0 } objects ) places[objects] = world;
					if ( scene.Link( "NonStreamingObjectCollection" )?.Path is { Length: > 0 } extra ) places[extra] = world;
				}
			}
			return places;
		}

		static bool UseLayer( string layer )
		{
			if ( layer.Contains( '/' ) ) return false;
			return layer is not ( "collision" or "nature_demo" or "nature_demo2" or "manmade_far" or "nature_baked_lods" or "far_gimmick" or "manmade_demo" or "manmade_decal" )
				&& !layer.Contains( "game_data" ) && !layer.Contains( "gd_data" ) && !layer.EndsWith( "_gd" );
		}

		static string FolderOf( string area ) => "levels/worlds/" + area;

		static IEnumerable<string> TileNames( DsFiles files, string area )
		{
			string prefix = FolderOf( area ) + "/tiles/";
			return files.Names.Where( n => n.StartsWith( prefix ) && n.EndsWith( "/tileresource" ) && files.Has( n ) )
				.Select( n => n.Substring( prefix.Length, n.Length - prefix.Length - "/tileresource".Length ) )
				.Distinct().OrderBy( n => n, StringComparer.Ordinal );
		}

		static string WaterPath( string folder, string tile )
		{
			if ( !TryTile( tile, out int x, out int y ) ) return null;
			return $"{folder}/tiles/{tile}/layers/water/tile_{x}_{y}_water";
		}

		static bool TryTile( string name, out int x, out int y )
		{
			x = y = 0;
			var bits = name.Split( '_' );
			return bits.Length == 3 && bits[0] == "tile" && bits[1].StartsWith( "x" ) && bits[2].StartsWith( "y" )
				&& int.TryParse( bits[1].Substring( 1 ), out x ) && int.TryParse( bits[2].Substring( 1 ), out y );
		}

		static WorldTile ReadTile( DsFiles files, string folder, string tile, int x, int y )
		{
			var height = TextureOf( files, $"{folder}/tiles/{tile}/worlddata/worlddata_height_terrain" );
			if ( height?.Data is null || height.Format is not ( PixelFormat.R16 or PixelFormat.R32Float ) ) return null;
			int stride = height.Format == PixelFormat.R32Float ? 4 : 2;
			if ( height.Data.Length < height.Width * height.Height * stride ) return null;
			var ground = new WorldTile { X = x, Y = y, Width = height.Width, Height = height.Height, Heights = new float[height.Width * height.Height] };
			// The picture's first row is the tile's north edge; heights are stored as a share of 2048 m
			for ( int row = 0; row < height.Height; row++ )
				for ( int col = 0; col < height.Width; col++ )
				{
					int src = ( ( height.Height - 1 - row ) * height.Width + col ) * stride;
					ground.Heights[row * height.Width + col] = height.Format == PixelFormat.R32Float
						? BitConverter.ToSingle( height.Data, src ) * 2048f
						: BitConverter.ToUInt16( height.Data, src ) / 65535f * 2048f;
				}
			ground.Albedo = TextureOf( files, $"{folder}/tiles/{tile}/worlddata/worlddata_flattened_albedo" );
			return ground;
		}

		static TextureData TextureOf( DsFiles files, string path )
		{
			if ( !files.Has( path ) ) return null;
			var file = files.Open( path );
			foreach ( var item in file.Objects )
			{
				if ( item.Extra is TextureData texture ) return texture;
				if ( files.Follow( item, item.Link( "ResultTexture" ) )?.Extra is TextureData linked ) return linked;
			}
			return null;
		}

		static void Collect( DsFiles files, string path, HashSet<string> prefabs, List<WorldPlacement> placements, Dictionary<string, Matrix4x4> scenes )
		{
			if ( !files.Has( path ) ) return;
			CoreFile file;
			try { file = files.Open( path ); }
			catch { return; }
			if ( file is null ) return;
			// Tile instances already stand in the world. Scene children are relative to their scene.
			var parent = scenes is not null && scenes.TryGetValue( path, out var found ) ? found : Matrix4x4.Identity;
			foreach ( var item in file.Objects )
			{
				if ( item.Type.Name != "PrefabInstance" || item.Link( "Prefab" )?.Path is not { Length: > 0 } prefab ) continue;
				prefabs?.Add( prefab );
				placements?.Add( new WorldPlacement { Prefab = prefab, Place = Placed( item.Part( "Orientation" ) ) * parent } );
			}
		}

		/// <summary>The game's placement: columns of the turn, then the position.</summary>
		public static Matrix4x4 Placed( DecimaObject place )
		{
			if ( place?.Part( "Orientation" ) is { } turn && place.Part( "Position" ) is { } at
				&& turn.Part( "Col0" ) is { } a && turn.Part( "Col1" ) is { } b && turn.Part( "Col2" ) is { } c )
				return new Matrix4x4(
					a.Float( "X" ), a.Float( "Y" ), a.Float( "Z" ), 0, b.Float( "X" ), b.Float( "Y" ), b.Float( "Z" ), 0,
					c.Float( "X" ), c.Float( "Y" ), c.Float( "Z" ), 0, at.Float( "X" ), at.Float( "Y" ), at.Float( "Z" ), 1 );
			return Matrix4x4.Identity;
		}

		/// <summary>The game's y-forward metres to s&amp;box inches, x forward.</summary>
		public static Vector3 ToEngine( Vector3 game ) => new( game.Y * Scale, -game.X * Scale, game.Z * Scale );

		public const float Scale = 39.3701f;
	}
}

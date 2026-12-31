using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using DecimaEngine.Formats;

/// <summary>Writes Death Stranding green figures as glTF files a 3D viewer can open.</summary>
static class Export
{
	public static void GreenFigures( string folder )
	{
		Directory.CreateDirectory( folder );
		const string game = @"D:\SteamLibrary\steamapps\common\DEATH STRANDING DIRECTORS CUT";
		using var files = new DsFiles( p => File.Exists( Path.Combine( game, p ) ) ? File.OpenRead( Path.Combine( game, p ) ) : null );
		var entities = files.Names.Distinct().Where( n => files.Has( n ) && n.StartsWith( "ds/entities/gimmick/green_figure/gfet_" ) && n.Contains( "_grfg_" ) ).OrderBy( n => n ).ToList();
		var high = entities.Where( n => !n.Contains( "_low" ) ).ToList();
		var chosen = entities.Where( n => !n.Contains( "_low" ) || !high.Any( other => other.Contains( FigureKey( n ) ) ) ).ToList();
		var covered = new HashSet<string>();
		Console.WriteLine( $"{chosen.Count} posed figures of {entities.Count} named entities" );

		var pictures = new Dictionary<string, byte[]>();
		var placed = new List<(string Name, DecimaModel Model, Vector3 Min, Vector3 Max)>();
		int made = 0, empty = 0;
		foreach ( var name in chosen )
		{
			string fileName = Path.GetFileName( name );
			try
			{
				var file = files.Open( name );
				var model = PosedFigure( files, file, covered );
				if ( model.Meshes.Count( m => !m.Hidden && m.Indices.Length >= 3 ) == 0 ) { Console.WriteLine( $"skip {fileName}: empty" ); empty++; continue; }
				Save( files, folder, fileName, model, pictures, placed );
				made++;
			}
			catch ( Exception e ) { Console.WriteLine( $"fail {fileName}: {e.Message}" ); empty++; }
		}

		foreach ( var name in files.Names.Distinct().Where( n => files.Has( n ) && IsFigure( n ) && !n.Contains( "/grf_greenfigure/" ) ).OrderBy( n => n ) )
		{
			if ( covered.Contains( name ) || covered.Contains( Family( name ) ) ) continue;
			if ( name.Contains( "_low" ) ) continue;
			string fileName = Path.GetFileName( name );
			try
			{
				var file = files.Open( name );
				var root = file?.Objects is { } objects ? DecimaModelBuilder.Root( objects ) : null;
				if ( root is null ) { Console.WriteLine( $"skip {fileName}: no model" ); empty++; continue; }
				var model = DecimaModelBuilder.Build( files, root );
				if ( model.Meshes.Count( m => !m.Hidden && m.Indices.Length >= 3 ) == 0 ) continue;
				Save( files, folder, fileName, model, pictures, placed );
				made++;
			}
			catch ( Exception e ) { Console.WriteLine( $"fail {fileName}: {e.Message}" ); empty++; }
		}

		WriteCollection( Path.Combine( folder, "collection.glb" ), placed, pictures );
		Console.WriteLine( $"wrote {made} figures and collection.glb to {folder}; {empty} skipped" );
	}

	static void Save( DsFiles files, string folder, string fileName, DecimaModel model, Dictionary<string, byte[]> pictures, List<(string Name, DecimaModel Model, Vector3 Min, Vector3 Max)> placed )
	{
		LoadPictures( files, model, pictures );
		WriteGlb( Path.Combine( folder, fileName + ".glb" ), fileName, new[] { (model, Vector3.Zero) }, pictures );
		var (min, max) = Bounds( model );
		placed.Add( (fileName, model, min, max) );
		Console.WriteLine( $"{fileName}: {model.Meshes.Count( m => !m.Hidden )} meshes, {model.Triangles} triangles, {max.Y - min.Y:0.00} m tall" );
	}

	static DecimaModel PosedFigure( DsFiles files, CoreFile file, HashSet<string> covered )
	{
		var model = new DecimaModel();
		var mounts = new List<DecimaModel>();
		float figureBottom = 1e9f;
		foreach ( var part in file?.Objects.Where( o => o.Type.Name == "ArtPartsDataResource" ) ?? Enumerable.Empty<DecimaObject>() )
		{
			string root = part.Link( "RootModel" )?.Path ?? "";
			if ( root.Length > 0 && file.Path?.Contains( "_low" ) != true ) { covered.Add( root ); covered.Add( Family( root ) ); }
			bool mount = root.Contains( "grf_greenfigure" );
			bool figure = root.Contains( "/characters/" ) && root.Contains( "_grfg_" ) && !mount && !root.Contains( "_sbag_" ) && !root.Contains( "_umbr_" );
			if ( !figure && !mount ) continue;
			var built = DecimaModelBuilder.Build( files, part );
			if ( mount ) { mounts.Add( built ); continue; }
			model.Meshes.AddRange( built.Meshes );
			model.Problems.AddRange( built.Problems );
			foreach ( var bone in built.Bones ) model.Bones.Add( bone );
			foreach ( var mesh in built.Meshes.Where( m => !m.Hidden ) )
				foreach ( var p in mesh.Positions ) figureBottom = Math.Min( figureBottom, p.Z );
		}
		foreach ( var mount in mounts )
		{
			float top = mount.Meshes.Where( m => !m.Hidden ).SelectMany( m => m.Positions ).Select( p => p.Z ).DefaultIfEmpty( 0 ).Max();
			if ( figureBottom > top + 0.01f ) continue;
			model.Meshes.AddRange( mount.Meshes );
			model.Problems.AddRange( mount.Problems );
		}
		return model;
	}

	static string FigureKey( string name )
	{
		string n = Path.GetFileName( name ).Replace( "_low", "" );
		return n;
	}

	static bool IsFigure( string name ) =>
		name.StartsWith( "ds/artparts/characters/" ) && ( name.Contains( "_grfg_" ) || name.Contains( "/grf_greenfigure/" ) );

	static string Family( string name )
	{
		string n = Path.GetFileName( name ).Replace( "_low", "" );
		foreach ( var tail in new[] { "_template_new", "_templete", "_template" } )
			if ( n.EndsWith( tail ) ) return n[..^tail.Length];
		return n;
	}

	static (Vector3 Min, Vector3 Max) Bounds( DecimaModel model )
	{
		var min = new Vector3( 1e9f ); var max = new Vector3( -1e9f );
		foreach ( var mesh in model.Meshes.Where( m => !m.Hidden ) )
			foreach ( var p in mesh.Positions )
			{
				var q = ToGltf( p );
				min = Vector3.Min( min, q ); max = Vector3.Max( max, q );
			}
		return (min, max);
	}

	static Vector3 ToGltf( Vector3 p ) => new( p.X, p.Z, -p.Y );

	static void LoadPictures( DsFiles files, DecimaModel model, Dictionary<string, byte[]> pictures )
	{
		string cache = Path.Combine( Path.GetTempPath(), "decima_probe" );
		Directory.CreateDirectory( cache );
		var wanted = model.Meshes.Where( m => !m.Hidden ).Select( m => m.Material?[TextureRole.Color] ).Where( u => u is not null ).DistinctBy( u => u.Key ).ToList();
		var decode = new List<string>();
		foreach ( var use in wanted )
		{
			if ( pictures.ContainsKey( use.Key ) ) continue;
			string dds = Path.Combine( cache, use.Key + ".dds" );
			string png = Path.Combine( cache, use.Key + ".png" );
			if ( !File.Exists( png ) )
			{
				if ( !File.Exists( dds ) && Dds.From( use.Data, files.Read, 1024 ) is { } bytes ) File.WriteAllBytes( dds, bytes );
				if ( File.Exists( dds ) ) decode.Add( dds );
			}
		}
		if ( decode.Count > 0 )
		{
			string script = Path.Combine( cache, "png.py" );
			File.WriteAllText( script, "import sys\nfrom PIL import Image\nfor f in open(sys.argv[1]).read().split('\\n'):\n    if not f: continue\n    try: Image.open(f).convert('RGBA').save(f[:-4]+'.png')\n    except Exception as e: print(f,e)\n" );
			File.WriteAllText( script + ".txt", string.Join( "\n", decode ) );
			System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "python", $"\"{script}\" \"{script}.txt\"" ) { UseShellExecute = false } ).WaitForExit();
		}
		foreach ( var use in wanted )
		{
			string png = Path.Combine( cache, use.Key + ".png" );
			if ( File.Exists( png ) ) pictures[use.Key] = File.ReadAllBytes( png );
		}
	}

	static void WriteCollection( string path, List<(string Name, DecimaModel Model, Vector3 Min, Vector3 Max)> figures, Dictionary<string, byte[]> pictures )
	{
		if ( figures.Count == 0 ) return;
		float gap = 0.08f;
		int across = Math.Max( 1, (int)Math.Ceiling( Math.Sqrt( figures.Count ) ) );
		var items = new List<(DecimaModel Model, Vector3 Offset)>();
		float x = 0, z = 0, row = 0;
		int col = 0;
		foreach ( var figure in figures )
		{
			float width = Math.Max( 0.05f, figure.Max.X - figure.Min.X );
			float depth = Math.Max( 0.05f, figure.Max.Z - figure.Min.Z );
			if ( col == across ) { x = 0; z += row + gap; row = 0; col = 0; }
			items.Add( (figure.Model, new Vector3( x - figure.Min.X, -figure.Min.Y, z - figure.Min.Z )) );
			x += width + gap;
			row = Math.Max( row, depth );
			col++;
		}
		WriteGlb( path, "collection", items, pictures );
	}

	static void WriteGlb( string path, string name, IEnumerable<(DecimaModel Model, Vector3 Offset)> items, Dictionary<string, byte[]> pictures )
	{
		var bin = new MemoryStream();
		var views = new List<object>();
		var accessors = new List<object>();
		var images = new List<object>();
		var textures = new List<object>();
		var materials = new List<object>();
		var meshes = new List<object>();
		var nodes = new List<object>();
		var imageOf = new Dictionary<string, int>();
		var materialOf = new Dictionary<string, int>();

		int View( byte[] data, int? target = null )
		{
			while ( bin.Length % 4 != 0 ) bin.WriteByte( 0 );
			int offset = (int)bin.Length;
			bin.Write( data, 0, data.Length );
			var view = new Dictionary<string, object> { ["buffer"] = 0, ["byteOffset"] = offset, ["byteLength"] = data.Length };
			if ( target is { } t ) view["target"] = t;
			views.Add( view );
			return views.Count - 1;
		}

		int Accessor( int view, int count, string type, int component, float[] min = null, float[] max = null )
		{
			var acc = new Dictionary<string, object> { ["bufferView"] = view, ["componentType"] = component, ["count"] = count, ["type"] = type };
			if ( min is not null ) { acc["min"] = min; acc["max"] = max; }
			accessors.Add( acc );
			return accessors.Count - 1;
		}

		int Material( DecimaMaterial material )
		{
			string key = material?.Key ?? "none";
			if ( materialOf.TryGetValue( key, out int found ) ) return found;
			var pbr = new Dictionary<string, object> { ["metallicFactor"] = 0.0, ["roughnessFactor"] = 0.55 };
			if ( material?[TextureRole.Color] is { } color && pictures.TryGetValue( color.Key, out var png ) )
			{
				if ( !imageOf.TryGetValue( color.Key, out int image ) )
				{
					image = images.Count;
					images.Add( new Dictionary<string, object> { ["mimeType"] = "image/png", ["bufferView"] = View( png ), ["name"] = color.Key } );
					textures.Add( new Dictionary<string, object> { ["source"] = image } );
					imageOf[color.Key] = image;
				}
				pbr["baseColorTexture"] = new Dictionary<string, object> { ["index"] = imageOf[color.Key] };
			}
			else pbr["baseColorFactor"] = new[] { 0.25, 0.55, 0.28, 1.0 };
			var mat = new Dictionary<string, object> { ["name"] = key, ["pbrMetallicRoughness"] = pbr };
			if ( material is { TwoSided: true } ) mat["doubleSided"] = true;
			if ( material is { Cutout: true } ) { mat["alphaMode"] = "MASK"; mat["alphaCutoff"] = 0.4; }
			else if ( material is { Blended: true } ) mat["alphaMode"] = "BLEND";
			materials.Add( mat );
			materialOf[key] = materials.Count - 1;
			return materials.Count - 1;
		}

		foreach ( var (model, offset) in items )
		{
			var primitives = new List<object>();
			foreach ( var mesh in model.Meshes.Where( m => !m.Hidden && m.Indices.Length >= 3 && m.Positions.Length > 0 ) )
			{
				var positions = new float[mesh.Positions.Length * 3];
				var normals = new float[mesh.Positions.Length * 3];
				var uvs = mesh.Uv is { Length: var n } && n == mesh.Positions.Length ? new float[n * 2] : null;
				var min = new[] { 1e9f, 1e9f, 1e9f }; var max = new[] { -1e9f, -1e9f, -1e9f };
				for ( int i = 0; i < mesh.Positions.Length; i++ )
				{
					var p = ToGltf( mesh.Positions[i] ) + offset;
					positions[i * 3] = p.X; positions[i * 3 + 1] = p.Y; positions[i * 3 + 2] = p.Z;
					min[0] = Math.Min( min[0], p.X ); min[1] = Math.Min( min[1], p.Y ); min[2] = Math.Min( min[2], p.Z );
					max[0] = Math.Max( max[0], p.X ); max[1] = Math.Max( max[1], p.Y ); max[2] = Math.Max( max[2], p.Z );
					var normal = mesh.Normals is { } ns && i < ns.Length ? ToGltf( ns[i] ) : Vector3.UnitY;
					normals[i * 3] = normal.X; normals[i * 3 + 1] = normal.Y; normals[i * 3 + 2] = normal.Z;
					if ( uvs is not null ) { uvs[i * 2] = mesh.Uv[i].X; uvs[i * 2 + 1] = mesh.Uv[i].Y; }
				}
				var attributes = new Dictionary<string, object>
				{
					["POSITION"] = Accessor( View( Bytes( positions ), 34962 ), mesh.Positions.Length, "VEC3", 5126, min, max ),
					["NORMAL"] = Accessor( View( Bytes( normals ), 34962 ), mesh.Positions.Length, "VEC3", 5126 ),
				};
				if ( uvs is not null ) attributes["TEXCOORD_0"] = Accessor( View( Bytes( uvs ), 34962 ), mesh.Positions.Length, "VEC2", 5126 );
				var indices = mesh.Indices.Select( i => (uint)i ).ToArray();
				primitives.Add( new Dictionary<string, object>
				{
					["attributes"] = attributes,
					["indices"] = Accessor( View( Bytes( indices ), 34963 ), indices.Length, "SCALAR", 5125 ),
					["material"] = Material( mesh.Material ),
					["mode"] = 4,
				} );
			}
			if ( primitives.Count == 0 ) continue;
			meshes.Add( new Dictionary<string, object> { ["name"] = name, ["primitives"] = primitives } );
			nodes.Add( new Dictionary<string, object> { ["name"] = name, ["mesh"] = meshes.Count - 1 } );
		}

		while ( bin.Length % 4 != 0 ) bin.WriteByte( 0 );
		var gltf = new Dictionary<string, object>
		{
			["asset"] = new Dictionary<string, object> { ["version"] = "2.0", ["generator"] = "sbox-decima-mount" },
			["scene"] = 0,
			["scenes"] = new[] { new Dictionary<string, object> { ["nodes"] = Enumerable.Range( 0, nodes.Count ).ToArray() } },
			["nodes"] = nodes,
			["meshes"] = meshes,
			["materials"] = materials,
			["accessors"] = accessors,
			["bufferViews"] = views,
			["buffers"] = new[] { new Dictionary<string, object> { ["byteLength"] = (int)bin.Length } },
		};
		if ( images.Count > 0 ) { gltf["images"] = images; gltf["textures"] = textures; }

		var json = Encoding.UTF8.GetBytes( JsonSerializer.Serialize( gltf ) );
		int jsonPad = ( 4 - json.Length % 4 ) % 4;
		int binLength = (int)bin.Length;
		int total = 12 + 8 + json.Length + jsonPad + 8 + binLength;
		using var file = File.Create( path );
		using var writer = new BinaryWriter( file );
		writer.Write( 0x46546C67 ); writer.Write( 2 ); writer.Write( total );
		writer.Write( json.Length + jsonPad ); writer.Write( 0x4E4F534A ); writer.Write( json ); for ( int i = 0; i < jsonPad; i++ ) writer.Write( (byte)0x20 );
		writer.Write( binLength ); writer.Write( 0x004E4942 ); writer.Write( bin.ToArray() );
	}

	static byte[] Bytes( float[] values )
	{
		var data = new byte[values.Length * 4];
		Buffer.BlockCopy( values, 0, data, 0, data.Length );
		return data;
	}

	static byte[] Bytes( uint[] values )
	{
		var data = new byte[values.Length * 4];
		Buffer.BlockCopy( values, 0, data, 0, data.Length );
		return data;
	}
}

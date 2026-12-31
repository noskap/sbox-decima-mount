using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DecimaEngine.Formats;

const string Ds1 = @"D:\SteamLibrary\steamapps\common\DEATH STRANDING DIRECTORS CUT";
switch ( args.FirstOrDefault() )
{
	case "oodle": CheckOodle( args.Length > 1 ? int.Parse( args[1] ) : 100 ); break;
	case "survey": Survey(); break;
	case "materials": Materials(); break;
	case "models": Models(); break;
	case "render": RenderAll( args ); break;
	case "parts": Parts( args[1] ); break;
	case "pose": Pose( args[1] ); break;
	case "raw": Raw( args.Skip( 1 ).ToArray() ); break;
	case "show": Show( args[1] ); break;
	default: Console.WriteLine( "oodle [chunks per archive]" ); break;
}

static List<Packfile> Packs() => Directory.GetFiles( Path.Combine( Ds1, "data" ), "*.bin" ).Select( p => new Packfile( File.OpenRead( p ), Path.GetFileName( p ) ) ).ToList();

// Our Kraken against the game's own, on random chunks of every archive
static void CheckOodle( int each )
{
	NativeOodle.Load( Ds1 );
	var random = new Random( 7 );
	int same = 0;
	long bytes = 0, ours = 0, theirs = 0;
	var wrong = new Dictionary<string, int>();
	foreach ( var pack in Packs() )
		for ( int i = 0; i < each && pack.Entries.Count > 0; i++ )
		{
			var (packed, size) = pack.RawChunk( pack.Entries[random.Next( pack.Entries.Count )] );
			var right = new byte[size];
			var mine = new byte[size];
			long start = Stopwatch.GetTimestamp();
			NativeOodle.Decompress( packed, right );
			theirs += Stopwatch.GetTimestamp() - start;
			string problem = null;
			start = Stopwatch.GetTimestamp();
			try { Oodle.Decompress( packed, mine ); }
			catch ( Exception e ) { problem = e.Message + " " + ( e.InnerException?.Message ?? "" ) + e.StackTrace.Split( '\n' ).FirstOrDefault( l => l.Contains( "Workspace" ) )?.Trim(); }
			ours += Stopwatch.GetTimestamp() - start;
			bytes += size;
			if ( problem is null && !mine.AsSpan().SequenceEqual( right ) ) problem = "different bytes";
			if ( problem is null ) same++;
			else wrong[problem] = wrong.GetValueOrDefault( problem ) + 1;
		}
	double rate( long ticks ) => bytes / 1048576.0 / ( ticks / (double)Stopwatch.Frequency );
	Console.WriteLine( $"{same} chunks identical, {wrong.Values.Sum()} not; {bytes >> 20} MB, ours {rate( ours ):F0} MB/s, theirs {rate( theirs ):F0} MB/s" );
	foreach ( var pair in wrong.OrderByDescending( p => p.Value ).Take( 12 ) ) Console.WriteLine( $"  {pair.Value}: {pair.Key}" );
}
static DsFiles Open()
{
	var timer = Stopwatch.StartNew();
	var files = new DsFiles( p => File.Exists( Path.Combine( Ds1, p ) ) ? File.OpenRead( Path.Combine( Ds1, p ) ) : null );
	Console.WriteLine( $"{files.ArchiveCount} archives, {files.Count} files, {files.Names.Length} names ({files.Names.Count( files.Has )} of them there) in {timer.ElapsedMilliseconds} ms" );
	return files;
}

// Every object of every named file: what there is, and what we can't read
static void Survey()
{
	using var files = Open();
	var names = File.ReadLines( @"..\..\build\ds1_names.txt" ).ToDictionary( l => Convert.ToUInt64( l[..16], 16 ), l => l[17..] );
	var counts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
	var problems = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
	var where = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
	var models = new System.Collections.Concurrent.ConcurrentBag<string>();
	var timer = Stopwatch.StartNew();
	System.Threading.Tasks.Parallel.ForEach( files.Names.Distinct().Where( files.Has ), new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 12 }, name =>
	{
		try
		{
			var data = files.Read( name );
			var held = new HashSet<string>();
			for ( int at = 0; at + 12 <= data.Length; at += 12 + BitConverter.ToInt32( data, at + 8 ) )
			{
				var type = names.GetValueOrDefault( BitConverter.ToUInt64( data, at ), "?" );
				counts.AddOrUpdate( type, 1, ( _, n ) => n + 1 );
				held.Add( type );
			}
			models.Add( name + "|" + string.Join( ",", held.OrderBy( h => h ) ) );
			foreach ( var problem in CoreFile.Read( name, data, files.Types ).Problems )
			{
				problems.AddOrUpdate( problem, 1, ( _, n ) => n + 1 );
				where[problem] = name;
			}
		}
		catch ( Exception e )
		{
			problems.AddOrUpdate( e.GetType().Name + " " + e.Message, 1, ( _, n ) => n + 1 );
			where[e.GetType().Name + " " + e.Message] = name;
		}
	} );
	Console.WriteLine( $"{counts.Values.Sum()} objects in {timer.Elapsed.TotalSeconds:F0} s; {problems.Values.Sum()} problems" );
	foreach ( var pair in problems.OrderByDescending( p => p.Value ).Take( 25 ) ) Console.WriteLine( $"  {pair.Value} x {pair.Key} ({where[pair.Key]})" );
	File.WriteAllLines( @"..\..\build\ds1_types.txt", counts.OrderByDescending( c => c.Value ).Select( c => $"{c.Value} {c.Key}" ) );
	File.WriteAllLines( @"..\..\build\ds1_files.txt", models.OrderBy( m => m, StringComparer.Ordinal ) );
}

static void Show( string path )
{
	using var files = Open();
	var file = files.ReadCore( path );
	foreach ( var item in file.Objects ) Print( item, 0 );
	foreach ( var problem in file.Problems ) Console.WriteLine( problem );
}

static bool Plain( DecimaObject item ) => item.Values.Length > 0 && item.Extra is null && item.Values.All( v => v is long or double || v is DecimaObject o && Plain( o ) );
static string Flat( DecimaObject item ) => "(" + string.Join( " ", item.Values.Select( v => v is DecimaObject o ? Flat( o ) : v is double d ? d.ToString( "0.###" ) : v.ToString() ) ) + ")";

static void Print( DecimaObject item, int depth )
{
	string pad = new string( ' ', depth * 2 );
	Console.WriteLine( $"{pad}{item.Type.Name}{( item.Extra is null ? "" : " + " + item.Extra.GetType().Name )}" );
	for ( int i = 0; i < item.Values.Length; i++ )
	{
		string name = item.Type.FieldNames[i];
		switch ( item.Values[i] )
		{
			case DecimaObject plain when Plain( plain ): Console.WriteLine( $"{pad}  {name}: {Flat( plain )}" ); break;
			case DecimaObject part: Console.Write( $"{pad}  {name}: " ); Print( part, depth + 1 ); break;
			case object[] list:
				Console.WriteLine( $"{pad}  {name}: [{list.Length}]" );
				foreach ( var entry in list.Take( list.Length > 0 && list[0] is DecimaObject q && Plain( q ) ? 3 : 24 ) )
					if ( entry is DecimaObject flat && Plain( flat ) ) Console.WriteLine( $"{pad}    {Flat( flat )}" );
					else if ( entry is DecimaObject part ) Print( part, depth + 2 );
					else Console.WriteLine( $"{pad}    {( entry is Link l ? $"-> {l.Path ?? "here"} {l.Id}" : entry )}" );
				break;
			case Array array: Console.WriteLine( $"{pad}  {name}: {array.GetType().GetElementType().Name}[{array.Length}]" ); break;
			case Link link: Console.WriteLine( $"{pad}  {name} -> {link.Path ?? "here"} {link.Id}" ); break;
			default: Console.WriteLine( $"{pad}  {name} = {item.Values[i]}" ); break;
		}
	}
	if ( item.Extra is DataSource source ) Console.WriteLine( $"{pad}  source {source.Path} {source.Offset} {source.Length}" );
	if ( item.Extra is VertexArray vertices ) Console.WriteLine( $"{pad}  {vertices.Count} vertices, streaming {vertices.Streaming}: {string.Join( " | ", vertices.Streams.Select( s => s.Stride + ": " + string.Join( " ", s.Elements.Select( e => $"{e.Use}@{e.Offset}x{e.Slots}/{e.Storage}" ) ) ) )}" );
	if ( item.Extra is IndexArray indices ) Console.WriteLine( $"{pad}  {indices.Count} indices of {indices.Stride}, streaming {indices.Streaming}" );
	foreach ( var t in item.Extra is TextureData one ? new[] { one } : item.Extra as TextureData[] ?? new TextureData[0] )
		Console.WriteLine( $"{pad}  {t.Width}x{t.Height} kind {t.Kind} depth {t.Depth} mips {t.Mips} format {t.Format} srgb {t.ColorSpace}, {t.OutsideMips} mips outside ({t.Source?.Path} {t.Source?.Offset} {t.Source?.Length}), {t.Data.Length} bytes here" );
}
static void Materials()
{
	using var files = Open();
	var packings = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
	var states = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
	var example = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
	string[] names = { "-", "Color", "Alpha", "Normal", "Refl", "AO", "Rough", "Height", "Mask", "MaskA", "Glow", "TrDif", "TrAmt", "Misc", "Curv", "Lum" };
	System.Threading.Tasks.Parallel.ForEach( files.Names.Distinct().Where( n => n.StartsWith( "ds/" ) && files.Has( n ) ), name =>
	{
		var file = files.ReadCore( name, t => t.Name is "TextureSet" or "Texture" or "RenderEffectResource" );
		foreach ( var item in file.Objects )
		{
			if ( item.Type.Name == "TextureSet" )
			{
				var parts = new List<string>();
				foreach ( DecimaObject entry in item.List( "Entries" ) )
				{
					uint packing = (uint)entry.Int( "PackingInfo" );
					var target = entry.Link( "Texture" ) is { Path: null } link && file.ById.TryGetValue( link.Id, out var t ) ? t.Extra as TextureData : null;
					parts.Add( string.Join( "/", Enumerable.Range( 0, 4 ).Select( i => (byte)( packing >> i * 8 ) ).Select( b => b == 0 ? "-" : names[b & 15] + ":" + ( b >> 4 ) ) ) + $" f{target?.Format} s{target?.ColorSpace}" );
				}
				string key = string.Join( " | ", parts );
				packings.AddOrUpdate( key, 1, ( _, n ) => n + 1 );
				example[key] = name;
			}
			if ( item.Type.Name == "RenderEffectResource" )
				foreach ( DecimaObject set in item.List( "TechniqueSets" ) )
					foreach ( DecimaObject technique in set.List( "RenderTechniques" ) )
					{
						string key = $"effect {item.Int( "EffectType" )} set {set.Int( "Type" )} technique {technique.Int( "TechniqueType" ),2} state {technique.Part( "RenderTechniqueState" ).Int( "PackedData" ):x4}";
						states.AddOrUpdate( key, 1, ( _, n ) => n + 1 );
						example[key] = name;
					}
		}
	} );
	foreach ( var pair in packings.OrderByDescending( p => p.Value ).Take( 32 ) ) Console.WriteLine( $"{pair.Value} {pair.Key}   {example[pair.Key]}" );
	foreach ( var pair in states.OrderByDescending( p => p.Value ).Take( 60 ) ) Console.WriteLine( $"{pair.Value} {pair.Key}   {example[pair.Key]}" );
}
static void Models()
{
	using var files = Open();
	var roots = files.Names.Distinct().Where( n => ( n.StartsWith( "ds/models/" ) && ( n.EndsWith( "_resource" ) || n.Contains( "/model/" ) ) || n.StartsWith( "ds/artparts/" ) ) && files.Has( n ) ).ToArray();
	var clock = System.Diagnostics.Stopwatch.StartNew();
	int made = 0, empty = 0; long triangles = 0, badNormals = 0, badWinding = 0, badWeights = 0, faces = 0;
	var problems = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
	var roles = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
	var bones = new System.Collections.Concurrent.ConcurrentBag<(int, string)>();
	var kinds = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
	var missing = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
	System.Threading.Tasks.Parallel.ForEach( roots, name =>
	{
		var file = files.Open( name );
		var root = file.Objects.FirstOrDefault( o => o.Type.Name is "ArtPartsDataResource" ) ?? file.Objects.FirstOrDefault( o => DecimaModelBuilder.Makes( o.Type.Name ) );
		if ( root is null ) return;
		DecimaModel model;
		try { model = DecimaModelBuilder.Build( files, root ); }
		catch ( Exception e ) { problems.AddOrUpdate( "THROWN " + e.GetType().Name + " " + e.StackTrace.Split( '\n' )[0] + " " + root.Type.Name, 1, ( _, n ) => n + 1 ); return; }
		foreach ( var problem in model.Problems ) problems.AddOrUpdate( problem.Substring( problem.IndexOf( ':' ) + 1 ), 1, ( _, n ) => n + 1 );
		if ( model.Meshes.Count == 0 ) { System.Threading.Interlocked.Increment( ref empty ); kinds.AddOrUpdate( "empty " + root.Type.Name, 1, ( _, n ) => n + 1 ); return; }
		System.Threading.Interlocked.Increment( ref made );
		System.Threading.Interlocked.Add( ref triangles, model.Triangles );
		bones.Add( (model.Bones.Count, name) );
		long bad = 0, wound = 0, light = 0, all = 0;
		foreach ( var mesh in model.Meshes )
		{
			for ( int v = 0; v < mesh.Positions.Length; v++ )
			{
				if ( !float.IsFinite( mesh.Positions[v].X + mesh.Positions[v].Y + mesh.Positions[v].Z ) || mesh.Positions[v].Length() > 2000 ) bad++;
				if ( mesh.Weights is not null && mesh.Weights[v * 4] <= 0 ) light++;
			}
			for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
			{
				var (a, b, c) = (mesh.Indices[i], mesh.Indices[i + 1], mesh.Indices[i + 2]);
				var face = System.Numerics.Vector3.Cross( mesh.Positions[b] - mesh.Positions[a], mesh.Positions[c] - mesh.Positions[a] );
				all++;
				if ( System.Numerics.Vector3.Dot( face, mesh.Normals[a] + mesh.Normals[b] + mesh.Normals[c] ) < 0 ) wound++;
			}
			var m = mesh.Material;
			string key = m is null ? "no material" : string.Join( ",", m.Textures.OrderBy( t => t.Key ).Select( t => t.Key ) ) + ( m.Cutout ? " CUT" : "" ) + ( m.TwoSided ? " TWO" : "" ) + ( m.Blended ? " BLEND" : "" ) + ( m.Glows ? " GLOW" : "" );
			roles.AddOrUpdate( key, 1, ( _, n ) => n + 1 );
			missing[key] = name;
		}
		System.Threading.Interlocked.Add( ref badNormals, bad ); System.Threading.Interlocked.Add( ref badWinding, wound ); System.Threading.Interlocked.Add( ref badWeights, light ); System.Threading.Interlocked.Add( ref faces, all );
	} );
	Console.WriteLine( $"{roots.Length} files, {made} models, {empty} empty, {triangles} triangles in {clock.ElapsedMilliseconds} ms; {badNormals} lost vertices, {badWeights} without weight, {badWinding} of {faces} wound against their normals" );
	foreach ( var pair in kinds ) Console.WriteLine( $"{pair.Value} {pair.Key}" );
	foreach ( var pair in problems.OrderByDescending( p => p.Value ).Take( 15 ) ) Console.WriteLine( $"PROBLEM {pair.Value} {pair.Key}" );
	foreach ( var (count, name) in bones.OrderByDescending( b => b.Item1 ).Take( 8 ) ) Console.WriteLine( $"bones {count} {name}" );
	foreach ( var pair in roles.OrderByDescending( p => p.Value ).Take( 45 ) ) Console.WriteLine( $"{pair.Value} {pair.Key}   {missing[pair.Key]}" );
}
// render <out.png> <yaw> <path> <path>...: a sheet of models
static void RenderAll( string[] args )
{
	using var files = Open();
	var parts = new List<string>();
	foreach ( var name in args.Skip( 3 ) )
	{
		var file = files.Open( name );
		var root = file?.Objects.FirstOrDefault( o => o.Type.Name is "ArtPartsDataResource" ) ?? file?.Objects.FirstOrDefault( o => DecimaModelBuilder.Makes( o.Type.Name ) );
		if ( root is null ) { Console.WriteLine( $"nothing in {name}" ); continue; }
		var model = DecimaModelBuilder.Build( files, root );
		Console.WriteLine( $"{name}: {model.Meshes.Count} meshes ({model.Meshes.Count( m => m.Hidden )} hidden), {model.Triangles} triangles, {model.Bones.Count} bones" );
		foreach ( var problem in model.Problems.Take( 3 ) ) Console.WriteLine( "  " + problem );
		string part = args[1] + "." + parts.Count;
		Render.Model( files, model, part, yaw: float.Parse( args[2] ) );
		parts.Add( part + ".ppm" );
	}
	string script = Path.Combine( Path.GetTempPath(), "decima_sheet.py" );
	File.WriteAllText( script, "import sys,os\nfrom PIL import Image\nf=sys.argv[2:]\ni=[Image.open(x) for x in f]\nn=min(4,len(i)); w=i[0].width\ns=Image.new('RGB',(w*n,w*((len(i)+n-1)//n)))\nfor k,x in enumerate(i): s.paste(x,(k%n*w,k//n*w))\ns.save(sys.argv[1])\n[os.remove(x) for x in f]\n" );
	System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "python", $"\"{script}\" \"{args[1]}\" " + string.Join( " ", parts.Select( p => $"\"{p}\"" ) ) ) { UseShellExecute = false } ).WaitForExit();
}
static void Parts( string name )
{
	using var files = Open();
	var file = files.Open( name );
	var root = file.Objects.FirstOrDefault( o => o.Type.Name is "ArtPartsDataResource" ) ?? file.Objects.First( o => DecimaModelBuilder.Makes( o.Type.Name ) );
	var model = DecimaModelBuilder.Build( files, root );
	foreach ( var m in model.Meshes )
	{
		var min = m.Positions.Aggregate( System.Numerics.Vector3.Min ); var max = m.Positions.Aggregate( System.Numerics.Vector3.Max );
		var umin = m.Uv.Aggregate( System.Numerics.Vector2.Min ); var umax = m.Uv.Aggregate( System.Numerics.Vector2.Max );
		Console.WriteLine( $"{( m.Hidden ? "-" : "+" )} {m.Name,-28} {m.Indices.Length / 3,6} {min:0.00} {max:0.00} uv {umin:0.0} {umax:0.0} {string.Join( " ", m.Material?.Textures.Select( t => t.Key + ":" + t.Value.Key[..6] + t.Value.Key[^2..] + ":" + t.Value.Channel ) ?? new[] { "none" } )} {( m.Material?.Cutout == true ? "CUT" : "" )}{( m.Material?.Blended == true ? " BLEND" : "" )}" );
	}
	foreach ( var o in file.Objects.Where( o => o.Type.Name.StartsWith( "ArtPartsSub" ) ) )
		Console.WriteLine( $"{o.Type.Name} {o.Id} hide {o.Int( "IsHideDefault" )} mesh {o.Link( "MeshResource" )?.Path} skeleton {o.Link( "Skeleton" )?.Path} extra {files.Follow( o, o.Link( "ExtraResource" ) )?.Type.Name} helper '{o.String( "HelperNode" )}' children {o.List( "Children" ).Length}" );
}
static void Pose( string name )
{
	using var files = Open();
	var file = files.Open( name );
	var root = file.Objects.First( o => o.Type.Name is "ArtPartsDataResource" );
	string V( DecimaObject v ) => v is null ? "-" : string.Join( " ", v.Values.Select( x => ( (double)x ).ToString( "0.000" ) ) );
	void List( DecimaObject skeleton, DecimaObject pose, string title )
	{
		if ( skeleton is null ) { Console.WriteLine( title + ": no skeleton" ); return; }
		var joints = skeleton.List( "Joints" ); var r = pose.List( "DefaultPoseRotations" ); var t = pose.List( "DefaultPoseTranslations" );
		Console.WriteLine( $"== {title}: {files.NameOf( skeleton )} {joints.Length} joints, {r.Length} turns, {t.Length} shifts" );
		for ( int i = 0; i < joints.Length && i < 300; i++ )
		{
			var j = (DecimaObject)joints[i]; string n = j.String( "Name" );
			if ( i > 12 && !n.Contains( "Neck" ) && !n.Contains( "Head" ) ) continue;
			Console.WriteLine( $"{i,3} ^{(short)j.Int( "ParentIndex" ),3} {n,-34} {( i < r.Length ? V( (DecimaObject)r[i] ) : "" )} | {( i < t.Length ? V( (DecimaObject)t[i] ) : "" )}" );
		}
	}
	List( files.Follow( root, root.Link( "RepresentationSkeleton" ) ), root, "representation" );
	foreach ( var o in file.Objects.Where( o => o.Type.Name == "ArtPartsSubModelResource" && o.Link( "Skeleton" ) is not null ) )
		if ( files.Follow( o, o.Link( "ExtraResource" ) ) is { } extra ) List( files.Follow( o, o.Link( "Skeleton" ) ), extra, "sub " + extra.Type.Name );
	foreach ( var o in file.Objects.Where( o => o.Type.Name is "ModelPartResource" or "ArtPartsSubModelResource" ).Where( o => o.Link( "MeshResource" )?.Path is { } q && ( q.Contains( "hair" ) || q.Contains( "head" ) ) ).Take( 4 ) )
	{
		var m = files.Follow( o, o.Link( "MeshResource" ) );
		if ( m is null ) continue;
		foreach ( var skinned in m.File.Objects.Where( x => x.Type.Name == "RegularSkinnedMeshResource" ).Take( 1 ) )
		{
			var sk = files.Follow( skinned, skinned.Link( "Skeleton" ) ); var b = files.Follow( skinned, skinned.Link( "SkinnedMeshJointBindings" ) );
			var list = (ushort[])b["JointIndexList"]; var inv = b.List( "InverseBindMatrices" );
			Console.WriteLine( $"== mesh {files.NameOf( m )} on {files.NameOf( sk )}" );
			for ( int i = 0; i < list.Length; i++ )
			{
				var n = ( (DecimaObject)sk.List( "Joints" )[list[i]] ).String( "Name" );
				if ( i > 3 && !n.Contains( "Neck" ) && !n.Contains( "Head" ) ) continue;
				Console.WriteLine( $"   {n,-34} inv {V( ( (DecimaObject)inv[i] ).Part( "Col0" ) )} / {V( ( (DecimaObject)inv[i] ).Part( "Col1" ) )} / {V( ( (DecimaObject)inv[i] ).Part( "Col3" ) )}" );
			}
		}
	}
}
// raw <path>...: each mesh's vertices as stored, how far they are from the bones they follow, and its vertex layout
static void Raw( string[] names )
{
	using var files = Open();
	foreach ( var name in names )
	{
		var file = files.Open( name );
		foreach ( var mesh in file.Objects.Where( o => o.Type.Name is "RegularSkinnedMeshResource" or "StaticMeshResource" ).Take( 4 ) )
		{
			var primitive = files.Follow( mesh, mesh.List( "Primitives" )[0] as Link );
			var array = (VertexArray)files.Follow( primitive, primitive.Link( "VertexArray" ) ).Extra;
			var data = mesh.Extra is DataSource { Length: > 0 } source ? files.Read( source ) : null;
			var v = Vertices.Read( array, data, 0, false );
			var min = v.Positions.Aggregate( System.Numerics.Vector3.Min ); var max = v.Positions.Aggregate( System.Numerics.Vector3.Max );
			Console.WriteLine( $"{name} {mesh.Type.Name} {array.Count} vertices {min:0.00} {max:0.00}, sets {v.Sets}, info {files.Follow( mesh, mesh.Link( "SkinInfo" ) )?.Type.Name}" );
			foreach ( var stream in array.Streams ) Console.WriteLine( $"   stride {stream.Stride}: " + string.Join( " ", stream.Elements.Select( e => $"use{e.Use}@{e.Offset} s{e.Storage}x{e.Slots}" ) ) );
			if ( v.Sets == 0 ) continue;
			var skeleton = files.Follow( mesh, mesh.Link( "Skeleton" ) ); var b = files.Follow( mesh, mesh.Link( "SkinnedMeshJointBindings" ) );
			var list = (ushort[])b["JointIndexList"];
			var used = new HashSet<int>();
			for ( int i = 0; i < v.Bones.Length; i++ ) if ( v.Weights[i] > 0 ) used.Add( v.Bones[i] );
			Console.WriteLine( $"   joints {skeleton.List( "Joints" ).Length}, bound {list.Length} [{string.Join( " ", list.Take( 30 ) )}], used {used.Count} max {used.Max()}: in the list {used.Count( u => list.Contains( (ushort)u ) )}" );
			for ( int k = 0; k < v.Count; k += Math.Max( 1, v.Count / 4 ) )
				Console.WriteLine( $"   vertex {v.Positions[k]:0.000} " + string.Join( " ", Enumerable.Range( 0, v.Sets * 4 ).Where( i => v.Weights[k * v.Sets * 4 + i] > 0 ).Select( i => $"{v.Bones[k * v.Sets * 4 + i]}={( (DecimaObject)skeleton.List( "Joints" )[Math.Min( skeleton.List( "Joints" ).Length - 1, v.Bones[k * v.Sets * 4 + i] )] ).String( "Name" )}*{v.Weights[k * v.Sets * 4 + i]:0.00}" ) ) );
		}
	}
}
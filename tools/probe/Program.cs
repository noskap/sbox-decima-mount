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
	case "binds": Binds( args[1], args[2] ); break;
	case "picture": Picture( args[1], args.Skip( 2 ).ToArray() ); break;
	case "uv": Uv( args[1], int.Parse( args[2] ), args[3] ); break;
	case "headers": Headers( args.Skip( 1 ).ToArray() ); break;
	case "tangents": Tangents( args.Skip( 1 ).ToArray() ); break;
	case "dds": SaveDds( args[1], (TextureRole)int.Parse( args[2] ), args[3] ); break;
	case "raw": Raw( args.Skip( 1 ).ToArray() ); break;
	case "show": Show( args[1] ); break;
	case "ds2": Ds2.Survey( args ); break;
	case "ds2list": Ds2.List( args ); break;
	case "ds2check": Ds2.Check( args ); break;
	case "ds2names": Ds2Names.Make( args ); break;
	case "ds2render": Ds2.RenderAll( args ); break;
	case "ds2bind": Ds2.Bindings( args ); break;
	case "ds2models": Ds2.Models( args ); break;
	case "ds1swap": { using var f = Open(); Ds2.Swap( f, args[1] ); break; }
	case "ds1types": { using var f = Open(); Ds2.Colours( f, args ); break; }
	case "ds1bind": { using var f = Open(); Ds2.First( f, args ); break; }
	case "names": Names( args.Skip( 1 ).ToArray() ); break;
	case "types": Types( args.Skip( 1 ).ToArray() ); break;
	case "ds1map": Ds1Map( args.Skip( 1 ).ToArray() ); break;
	case "ds1world": Ds1World( args ); break;
	case "ds1find": Ds1Find( args.Skip( 1 ).ToArray() ); break;
	case "grfg": Export.GreenFigures( args.Length > 1 ? args[1] : @"D:\dev\dsdc-green-figures" ); break;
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
static void Names( string[] filters )
{
	using var files = Open();
	IEnumerable<string> names = files.Names.Where( files.Has ).Distinct().OrderBy( n => n, StringComparer.Ordinal );
	if ( filters.Length > 0 ) names = names.Where( n => filters.All( f => n.Contains( f, StringComparison.OrdinalIgnoreCase ) ) );
	foreach ( var name in names ) Console.WriteLine( name );
}

static void Types( string[] filters )
{
	using var files = Open();
	var known = File.Exists( @"..\..\build\ds1_names.txt" )
		? File.ReadLines( @"..\..\build\ds1_names.txt" ).ToDictionary( l => Convert.ToUInt64( l[..16], 16 ), l => l[17..] )
		: new Dictionary<ulong, string>();
	IEnumerable<string> names = files.Names.Where( files.Has ).Distinct();
	if ( filters.Length > 0 ) names = names.Where( n => filters.All( f => n.Contains( f, StringComparison.OrdinalIgnoreCase ) ) );
	var counts = new Dictionary<string, int>();
	var example = new Dictionary<string, string>();
	int filesRead = 0, skipped = 0;
	foreach ( var name in names )
	{
		var data = files.Read( name );
		if ( data is null ) continue;
		filesRead++;
		for ( int at = 0; at + 12 <= data.Length; )
		{
			int size = BitConverter.ToInt32( data, at + 8 );
			ulong hash = BitConverter.ToUInt64( data, at );
			var type = files.Types.Find( hash )?.Name ?? known.GetValueOrDefault( hash ) ?? hash.ToString( "x16" );
			counts[type] = counts.GetValueOrDefault( type ) + 1;
			example.TryAdd( type, name );
			if ( size < 0 || size > data.Length - at - 12 ) { skipped++; break; }
			at += 12 + size;
		}
	}
	Console.WriteLine( $"{filesRead} files, {counts.Values.Sum()} objects, {skipped} truncated" );
	foreach ( var pair in counts.OrderByDescending( p => p.Value ) )
		Console.WriteLine( $"{pair.Value,8} {pair.Key}  {example[pair.Key]}" );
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
	foreach ( var word in args.Skip( 3 ) )
	{
		var bits = word.Split( (char)64 ); string name = bits[0]; // path@across,up,zoom looks closer
		System.Numerics.Vector4? close = bits.Length > 1 && bits[1].Split( (char)44 ) is var c ? new( float.Parse( c[0] ), float.Parse( c[1] ), float.Parse( c[2] ), 0 ) : null;
		var file = files.Open( name );
		var root = file?.Objects.FirstOrDefault( o => o.Type.Name is "ArtPartsDataResource" ) ?? file?.Objects.FirstOrDefault( o => DecimaModelBuilder.Makes( o.Type.Name ) );
		if ( root is null ) { Console.WriteLine( $"nothing in {name}" ); continue; }
		var model = DecimaModelBuilder.Build( files, root );
		Console.WriteLine( $"{name}: {model.Meshes.Count} meshes ({model.Meshes.Count( m => m.Hidden )} hidden), {model.Triangles} triangles, {model.Bones.Count} bones" );
		foreach ( var problem in model.Problems.Take( 3 ) ) Console.WriteLine( "  " + problem );
		string part = args[1] + "." + parts.Count;
		Render.Model( files, model, part, yaw: float.Parse( args[2] ), close: close );
		parts.Add( part + ".ppm" );
	}
	Sheet( args[1], parts );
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
// binds <path> <technique>: what each material of a file binds
static void Binds( string name, string technique )
{
	using var files = Open();
	var file = files.Open( name );
	foreach ( var group in file.Objects.Where( o => o.Type.Name == "ShadingGroup" ).Take( 12 ) )
	{
		var effect = files.Follow( group, group.Link( "RenderEffect" ) );
		foreach ( DecimaObject set in effect.List( "TechniqueSets" ).Take( 1 ) )
			foreach ( DecimaObject t in set.List( "RenderTechniques" ) )
			{
				Console.WriteLine( $"{group.Id} type {group.Int( "MaterialType" )} technique {t.Int( "TechniqueType" )} state {t.Part( "RenderTechniqueState" ).Int( "PackedData" ):x}" );
				if ( !technique.Split( ',' ).Contains( t.Int( "TechniqueType" ).ToString() ) ) continue;
				foreach ( DecimaObject b in t.List( "TextureBindings" ) )
				{
					var x = files.Follow( effect, b.Link( "TextureResource" ) );
					string packs = x?.Type.Name == "TextureSet" ? string.Join( " ", DecimaMaterial.Set( files, x, "" ).Select( u => $"{u.Role}{u.Use.Key[^2..]}{( u.Use.Channel >= 0 ? "." + "rgba"[u.Use.Channel] : "" )}" ).Distinct() ) : x?.Extra is TextureData d ? $"{d.Width}x{d.Height} f{d.Format} kind {d.Kind}" : "";
					Console.WriteLine( $"   {b.Int( "BindingNameHash" ):x8} sampler {b.Int( "SamplerNameHash" ):x8} {(TextureRole)( b.Int( "PackedData" ) >> 2 & 15 ),-12} {b.Int( "PackedData" ) >> 6:x} {files.NameOf( x ?? group )} [{packs}]" );
				}
				foreach ( DecimaObject v in t.List( "VariableBindings" ) )
					Console.WriteLine( $"   var {v.Int( "BindingNameHash" ):x8} {v.Int( "VariableIDHash" ):x8} type {v.Int( "VariableType" )}: {string.Join( " ", Enumerable.Range( 0, 4 ).Select( i => BitConverter.Int32BitsToSingle( (int)v.Int( "VariableData" + i ) ).ToString( "0.###" ) ) )}" );
			}
	}
}
// picture <out.png> <path>...: every picture of texture files, side by side
static void Picture( string output, string[] names )
{
	using var files = Open();
	var list = new List<string>();
	foreach ( var name in names )
		foreach ( var item in files.Open( name ).Objects.Where( o => o.Extra is TextureData ) )
		{
			var data = (TextureData)item.Extra;
			Console.WriteLine( $"{name} {data.Width}x{data.Height} f{data.Format} srgb {data.ColorSpace} mips {data.Mips}, {data.OutsideMips} outside" );
			if ( Dds.From( data, files.Read, 512 ) is not { } dds ) continue;
			string file = Path.Combine( Path.GetTempPath(), $"decima_picture{list.Count}.dds" );
			File.WriteAllBytes( file, dds );
			list.Add( file );
		}
	string script = Path.Combine( Path.GetTempPath(), "decima_pictures.py" );
	File.WriteAllText( script, "import sys\nfrom PIL import Image\ni=[Image.open(x).convert('RGBA').resize((384,384)) for x in sys.argv[2:]]\nn=len(i)\ns=Image.new('RGB',(384*n,768))\nfor k,x in enumerate(i):\n    s.paste(x.convert('RGB'),(k*384,0)); s.paste(x.split()[3].convert('RGB'),(k*384,384))\ns.save(sys.argv[1])\n" );
	System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "python", $"\"{script}\" \"{output}\" " + string.Join( " ", list.Select( p => $"\"{p}\"" ) ) ) { UseShellExecute = false } ).WaitForExit();
}
static void Uv( string name, int index, string output )
{
	using var files = Open();
	var file = files.Open( name );
	var model = DecimaModelBuilder.Build( files, file.Objects.FirstOrDefault( o => o.Type.Name is "ArtPartsDataResource" ) ?? file.Objects.First( o => DecimaModelBuilder.Makes( o.Type.Name ) ) );
	var mesh = model.Meshes[index];
	File.WriteAllBytes( output + ".dds", Dds.From( mesh.Material[TextureRole.Color].Data, files.Read, 1024 ) );
	File.WriteAllLines( output + ".txt", mesh.Indices.Chunk( 3 ).Select( t => string.Join( " ", t.Select( i => $"{mesh.Uv[i].X:0.0000} {mesh.Uv[i].Y:0.0000}" ) ) ) );
}
static void Headers( string[] names )
{
	using var files = Open();
	foreach ( var name in names )
	{
		var data = files.Read( name );
		var file = files.Open( name );
		Console.WriteLine( name );
		for ( int at = 0; at + 12 <= data.Length; )
		{
			int size = BitConverter.ToInt32( data, at + 8 );
			var type = files.Types.Find( BitConverter.ToUInt64( data, at ) );
			if ( type?.Name is "Texture" ) Console.WriteLine( "  texture " + Convert.ToHexString( data, at + 12 + 16, 32 ) + " " + Convert.ToHexString( data, at + 12 + 48, 28 ) );
			if ( type?.Name is "VertexArrayResource" ) Console.WriteLine( "  vertices " + Convert.ToHexString( data, at + 12 + 16, 60 ) );
			at += 12 + size;
		}
		foreach ( var set in file.Objects.Where( o => o.Type.Name == "TextureSet" ) )
			foreach ( DecimaObject e in set.List( "Entries" ) ) Console.WriteLine( "  entry " + Flat( e ) );
	}
}
// tangents <path>...: whether tangents run along u, and cross( normal, tangent ) * w along v or against it
static void Tangents( string[] names )
{
	using var files = Open();
	foreach ( var name in names )
	{
		var file = files.Open( name );
		var model = DecimaModelBuilder.Build( files, file.Objects.FirstOrDefault( o => o.Type.Name is "ArtPartsDataResource" ) ?? file.Objects.First( o => DecimaModelBuilder.Makes( o.Type.Name ) ) );
		int along = 0, against = 0, down = 0, up = 0; var kinds = new SortedDictionary<string, int>();
		foreach ( var m in model.Meshes )
			for ( int i = 0; i + 2 < m.Indices.Length; i += 3 )
			{
				int a = m.Indices[i], b = m.Indices[i + 1], c = m.Indices[i + 2];
				var (e1, e2) = (m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]); var (d1, d2) = (m.Uv[b] - m.Uv[a], m.Uv[c] - m.Uv[a]);
				float det = d1.X * d2.Y - d2.X * d1.Y;
				if ( Math.Abs( det ) < 1e-9 ) continue;
				var u = ( e1 * d2.Y - e2 * d1.Y ) / det; var v = ( e2 * d1.X - e1 * d2.X ) / det;
				var t = new System.Numerics.Vector3( m.Tangents[a].X, m.Tangents[a].Y, m.Tangents[a].Z );
				if ( System.Numerics.Vector3.Dot( u, t ) > 0 ) along++; else against++;
				if ( System.Numerics.Vector3.Dot( v, System.Numerics.Vector3.Cross( m.Normals[a], t ) * m.Tangents[a].W ) > 0 ) down++; else up++;
				var mark = ( System.Numerics.Vector3.Dot( v, System.Numerics.Vector3.Cross( m.Normals[a], t ) ) > 0 ? "right" : "left" ) + m.Tangents[a].W; kinds[mark] = kinds.GetValueOrDefault( mark ) + 1;
			}
		Console.WriteLine( $"{name}: tangent along u {along}, against {against}; second along v (down the picture) {down}, against {up}  {string.Join( " ", kinds.Select( k => k.Key + "=" + k.Value ) )}" );
		foreach ( var v in file.Objects.Concat( model.Meshes.Count > 0 ? new DecimaObject[0] : new DecimaObject[0] ).Where( o => o.Extra is VertexArray ).Take( 3 ) )
			Console.WriteLine( "  " + string.Join( " | ", ( (VertexArray)v.Extra ).Streams.Select( s => string.Join( " ", s.Elements.Select( e => $"use{e.Use}:storage{e.Storage}x{e.Slots}@{e.Offset}" ) ) ) ) );
	}
}
// dds <file> <role> <folder>: the pictures of every texture set in the file for that role
static void SaveDds( string name, TextureRole role, string folder )
{
	using var files = Open();
	Directory.CreateDirectory( folder );
	int n = 0;
	foreach ( var set in files.Open( name ).Objects.Where( o => o.Type.Name == "TextureSet" ) )
		foreach ( var (own, use) in DecimaMaterial.Set( files, set, name ) )
			if ( own == role && Dds.From( use.Data, files.Read, 1024 ) is { } dds ) { File.WriteAllBytes( Path.Combine( folder, $"{n++}.dds" ), dds ); Console.WriteLine( $"{name} {role} format {use.Data.Format} channel {use.Channel} space {use.Data.ColorSpace}" ); }
}

static void Ds1Map( string[] args )
{
	using var files = Open();
	const string area = "levels/worlds/_l000_area00";
	var tiles = files.Names.Where( n => n.StartsWith( area + "/tiles/tile_" ) && n.EndsWith( "/tileresource" ) && files.Has( n ) )
		.Select( n => n.Substring( area.Length + 7, n.Length - area.Length - 7 - "/tileresource".Length ) ).OrderBy( n => n ).ToArray();
	Console.WriteLine( $"{tiles.Length} tiles" );

	var layers = new[] { "nature", "nature_demo", "height_rocks", "manmade", "gimmick", "collision" };
	var counts = layers.ToDictionary( l => l, _ => 0 );
	var unique = new HashSet<string>();
	var kinds = new Dictionary<string, int>();
	float minX = 1e9f, minY = 1e9f, minZ = 1e9f, maxX = -1e9f, maxY = -1e9f, maxZ = -1e9f;
	int missing = 0, placed = 0;
	foreach ( var tile in tiles )
		foreach ( var layer in layers )
		{
			string path = $"{area}/tiles/{tile}/layers/geometry/{layer}";
			if ( !files.Has( path ) ) continue;
			var file = files.Open( path );
			foreach ( var item in file.Objects.Where( o => o.Type.Name == "PrefabInstance" ) )
			{
				counts[layer]++;
				placed++;
				var at = item.Part( "Orientation" )?.Part( "Position" );
				if ( at is not null )
				{
					float x = at.Float( "X" ), y = at.Float( "Y" ), z = at.Float( "Z" );
					minX = Math.Min( minX, x ); maxX = Math.Max( maxX, x );
					minY = Math.Min( minY, y ); maxY = Math.Max( maxY, y );
					minZ = Math.Min( minZ, z ); maxZ = Math.Max( maxZ, z );
				}
				string prefab = item.Link( "Prefab" )?.Path ?? "";
				if ( prefab.Length == 0 ) { missing++; continue; }
				unique.Add( prefab );
				string kind = prefab.Contains( "/grass/" ) ? "grass" : prefab.Contains( "/moss/" ) ? "moss" : prefab.Contains( "/rock/" ) || prefab.Contains( "/cliff/" ) ? "rock" : prefab.Contains( "/tree/" ) || prefab.Contains( "/bush/" ) ? "plant" : prefab.Contains( "/manmade/" ) || prefab.Contains( "/building" ) ? "manmade" : "other";
				kinds[kind] = kinds.GetValueOrDefault( kind ) + 1;
			}
		}
	Console.WriteLine( $"{placed} placements, {unique.Count} prefabs, {missing} without a path" );
	foreach ( var pair in counts ) Console.WriteLine( $"  {pair.Value,7} {pair.Key}" );
	foreach ( var pair in kinds.OrderByDescending( p => p.Value ) ) Console.WriteLine( $"  {pair.Value,7} {pair.Key}" );
	Console.WriteLine( $"bounds x {minX:0}..{maxX:0} y {minY:0}..{maxY:0} z {minZ:0}..{maxZ:0}" );

	// Height of tile 0,0 against the placements standing on it
	var heightFile = files.Open( $"{area}/tiles/tile_x00_y00/worlddata/worlddata_height_terrain" );
	var heightMap = heightFile.Objects.Select( o => o.Extra as TextureData ?? ( files.Follow( o, o.Link( "ResultTexture" ) )?.Extra as TextureData ) ).FirstOrDefault( t => t is not null );
	var tileData = files.Open( $"{area}/tiles/tile_x00_y00/layers/terrain/terraintiledata" ).Objects.First( o => o.Type.Name == "TerrainTileData" );
	float lo = tileData.Part( "MappedHeightRange" ).Float( "Min" ), hi = tileData.Part( "MappedHeightRange" ).Float( "Max" );
	Console.WriteLine( $"height {heightMap.Width}x{heightMap.Height} format {heightMap.Format}, mapped {lo}..{hi}, bytes {heightMap.Data.Length}" );
	ushort Sample( int x, int y ) => BitConverter.ToUInt16( heightMap.Data, (y * heightMap.Width + x) * 2 );
	int rawMin = 65535, rawMax = 0;
	for ( int i = 0; i < heightMap.Width * heightMap.Height; i++ )
	{
		int v = BitConverter.ToUInt16( heightMap.Data, i * 2 );
		rawMin = Math.Min( rawMin, v ); rawMax = Math.Max( rawMax, v );
	}
	Console.WriteLine( $"raw {rawMin}..{rawMax}; as mapped {lo + rawMin / 65535f * ( hi - lo ):0.0}..{lo + rawMax / 65535f * ( hi - lo ):0.0}; as 0..2048 {rawMin / 65535f * 2048:0.0}..{rawMax / 65535f * 2048:0.0}" );

	var nature = files.Open( $"{area}/tiles/tile_x00_y00/layers/geometry/nature" );
	int compared = 0; double errMapped = 0, errFull = 0;
	foreach ( var item in nature.Objects.Where( o => o.Type.Name == "PrefabInstance" ).Take( 80 ) )
	{
		var at = item.Part( "Orientation" ).Part( "Position" );
		float x = at.Float( "X" ), y = at.Float( "Y" ), z = at.Float( "Z" );
		if ( x < 0 || y < 0 || x >= 256 || y >= 256 ) continue;
		int sx = Math.Clamp( (int)( x / 256f * ( heightMap.Width - 1 ) ), 0, heightMap.Width - 1 );
		int sy = Math.Clamp( (int)( y / 256f * ( heightMap.Height - 1 ) ), 0, heightMap.Height - 1 );
		float raw = Sample( sx, sy ) / 65535f;
		float rawFlip = Sample( sx, heightMap.Height - 1 - sy ) / 65535f;
		errMapped += Math.Abs( z - ( lo + raw * ( hi - lo ) ) );
		errFull += Math.Abs( z - raw * 2048 );
		compared++;
		if ( compared <= 6 ) Console.WriteLine( $"  place {x:0.0},{y:0.0} z {z:0.0} height {raw * 2048:0.0} flip {rawFlip * 2048:0.0}" );
	}
	Console.WriteLine( $"placement vs height, {compared} samples: mapped mean err {errMapped / Math.Max( 1, compared ):0.00} m, 0..2048 mean err {errFull / Math.Max( 1, compared ):0.00} m" );
	foreach ( var layer in layers )
	{
		string path = $"{area}/tiles/tile_x00_y00/layers/geometry/{layer}";
		if ( !files.Has( path ) ) { Console.WriteLine( $"tile 0,0 {layer}: missing" ); continue; }
		var file = files.Open( path );
		Console.WriteLine( $"tile 0,0 {layer}: {file.Objects.Count( o => o.Type.Name == "PrefabInstance" )} prefabs, {file.Objects.Count} objects, {string.Join( ", ", file.Objects.GroupBy( o => o.Type.Name ).OrderByDescending( g => g.Count() ).Take( 6 ).Select( g => g.Count() + " " + g.Key ) )}" );
	}

	if ( args.Contains( "picture" ) )
	{
		Directory.CreateDirectory( @"..\..\build" );
		int size = 12 * 64;
		var rgb = new byte[size * size * 3];
		var grey = new byte[size * size];
		float worldLo = 1e9f, worldHi = -1e9f;
		var heights = new float[size * size];
		foreach ( var tile in tiles )
		{
			if ( !TryTile( tile, out int tx, out int ty ) ) continue;
			var file = files.Open( $"{area}/tiles/{tile}/worlddata/worlddata_height_terrain" );
			var map = file.Objects.Select( o => files.Follow( o, o.Link( "ResultTexture" ) )?.Extra as TextureData ).FirstOrDefault( t => t is not null );
			var data = files.Open( $"{area}/tiles/{tile}/layers/terrain/terraintiledata" ).Objects.FirstOrDefault( o => o.Type.Name == "TerrainTileData" );
			if ( map?.Data is null || data is null ) continue;
			float a = data.Part( "MappedHeightRange" ).Float( "Min" ), b = data.Part( "MappedHeightRange" ).Float( "Max" );
			int ox = ( tx + 6 ) * 64, oy = ( 5 - ty ) * 64;
			for ( int y = 0; y < 64; y++ )
				for ( int x = 0; x < 64; x++ )
				{
					int sx = x * ( map.Width - 1 ) / 63, sy = y * ( map.Height - 1 ) / 63;
					float h = a + BitConverter.ToUInt16( map.Data, (sy * map.Width + sx) * 2 ) / 65535f * ( b - a );
					heights[( oy + y ) * size + ox + x] = h;
					worldLo = Math.Min( worldLo, h ); worldHi = Math.Max( worldHi, h );
				}
			var albedoFile = files.Has( $"{area}/tiles/{tile}/worlddata/worlddata_flattened_albedo" ) ? files.Open( $"{area}/tiles/{tile}/worlddata/worlddata_flattened_albedo" ) : null;
			var albedo = albedoFile?.Objects.Select( o => files.Follow( o, o.Link( "ResultTexture" ) )?.Extra as TextureData ).FirstOrDefault( t => t is not null );
			if ( albedo is not null && Dds.From( albedo, files.Read, 64 ) is { } dds )
			{
				string tmp = Path.Combine( Path.GetTempPath(), "ds1_albedo.dds" );
				File.WriteAllBytes( tmp, dds );
				string raw = tmp + ".raw";
				File.WriteAllText( Path.Combine( Path.GetTempPath(), "ds1_albedo.py" ), "from PIL import Image\nimport sys\ni=Image.open(sys.argv[1]).convert('RGB').resize((64,64))\nopen(sys.argv[2],'wb').write(i.tobytes())\n" );
				System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "python", $"\"{Path.Combine( Path.GetTempPath(), "ds1_albedo.py" )}\" \"{tmp}\" \"{raw}\"" ) { UseShellExecute = false } ).WaitForExit();
				if ( File.Exists( raw ) )
				{
					var pixels = File.ReadAllBytes( raw );
					for ( int y = 0; y < 64; y++ )
						for ( int x = 0; x < 64; x++ )
						{
							int src = (y * 64 + x) * 3, dst = ( ( oy + y ) * size + ox + x ) * 3;
							rgb[dst] = pixels[src]; rgb[dst + 1] = pixels[src + 1]; rgb[dst + 2] = pixels[src + 2];
						}
				}
			}
		}
		for ( int i = 0; i < heights.Length; i++ ) grey[i] = (byte)Math.Clamp( ( heights[i] - worldLo ) / Math.Max( 1, worldHi - worldLo ) * 255, 0, 255 );
		File.WriteAllBytes( @"..\..\build\east_height.raw", grey );
		File.WriteAllBytes( @"..\..\build\east_albedo.raw", rgb );
		File.WriteAllText( @"..\..\build\east_picture.py", "from PIL import Image\nimport sys\nn=int(sys.argv[1])\nImage.frombytes('L',(n,n),open(r'D:\\dev\\sbox-decima-mount\\build\\east_height.raw','rb').read()).save(r'D:\\dev\\sbox-decima-mount\\build\\east_height.png')\nImage.frombytes('RGB',(n,n),open(r'D:\\dev\\sbox-decima-mount\\build\\east_albedo.raw','rb').read()).save(r'D:\\dev\\sbox-decima-mount\\build\\east_albedo.png')\n" );
		System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "python", $"D:\\dev\\sbox-decima-mount\\build\\east_picture.py {size}" ) { UseShellExecute = false } ).WaitForExit();
		Console.WriteLine( $"wrote east_height.png and east_albedo.png, height {worldLo:0}..{worldHi:0}" );
	}

	if ( args.Contains( "tile" ) )
	{
		var timer = Stopwatch.StartNew();
		var file = files.Open( $"{area}/tiles/tile_x00_y00/layers/geometry/nature" );
		var root = file.Objects.First( o => o.Type.Name == "ObjectCollection" );
		var model = DecimaModelBuilder.Build( files, root );
		Console.WriteLine( $"nature tile model: {model.Meshes.Count} meshes, {model.Triangles} triangles, {timer.ElapsedMilliseconds} ms" );
		foreach ( var problem in model.Problems.Take( 6 ) ) Console.WriteLine( "  " + problem );
		if ( model.Meshes.Count > 0 )
		{
			var min = model.Meshes.SelectMany( m => m.Positions ).Aggregate( System.Numerics.Vector3.Min );
			var max = model.Meshes.SelectMany( m => m.Positions ).Aggregate( System.Numerics.Vector3.Max );
			Console.WriteLine( $"  model bounds {min} .. {max}" );
		}
	}
}

static void Ds1Find( string[] words )
{
	using var files = Open();
	string area = words.Length > 0 ? words[0] : "_l000_area00";
	string needle = words.Length > 1 ? words[1] : "buld";
	var hits = new Dictionary<string, int>();
	foreach ( var name in files.Names.Where( n => n.Contains( area ) && files.Has( n ) ).Distinct() )
	{
		CoreFile file;
		try { file = files.Open( name ); }
		catch { continue; }
		if ( file is null ) continue;
		int count = 0;
		foreach ( var item in file.Objects )
			if ( item.Type.Name == "PrefabInstance" && item.Link( "Prefab" )?.Path is { } path && path.Contains( needle, StringComparison.OrdinalIgnoreCase ) )
				count++;
		if ( count > 0 ) hits[name] = count;
	}
	Console.WriteLine( $"{hits.Values.Sum()} placements of '{needle}' in {hits.Count} files" );
	foreach ( var pair in hits.OrderByDescending( p => p.Value ).Take( 30 ) )
		Console.WriteLine( $"{pair.Value,6} {pair.Key}" );
}

static void Ds1World( string[] args )
{
	using var files = Open();
	var timer = Stopwatch.StartNew();
	string area = args.Length > 1 ? args[1] : DecimaWorld.Prologue;
	var prefabs = DecimaWorld.Prefabs( files, area );
	var world = DecimaWorld.Read( files, area, area );
	int missing = prefabs.Count( p => !files.Has( p ) && !files.Has( p + "_resource" ) );
	Console.WriteLine( $"{world.Tiles.Count} tiles, {world.Placements.Count} placements, {prefabs.Count} prefabs, {missing} missing, {world.Water.Count} water, {timer.ElapsedMilliseconds} ms" );
	foreach ( var problem in world.Problems.Take( 8 ) ) Console.WriteLine( "  " + problem );
	if ( world.Tiles.Count > 0 )
	{
		var tile = world.Tiles.FirstOrDefault( t => t.X == 0 && t.Y == 0 ) ?? world.Tiles[0];
		Console.WriteLine( $"tile {tile.X},{tile.Y} height {tile.HeightAt( 0.5f, 0.5f ):0.0} m, albedo {tile.Albedo?.Width}x{tile.Albedo?.Height}" );
	}
}

static bool TryTile( string name, out int x, out int y )
{
	x = y = 0;
	var bits = name.Split( '_' );
	return bits.Length == 3 && bits[0] == "tile" && bits[1].StartsWith( "x" ) && bits[2].StartsWith( "y" ) && int.TryParse( bits[1][1..], out x ) && int.TryParse( bits[2][1..], out y );
}

partial class Program
{
	public static void Sheet( string output, List<string> parts )
	{
	string script = Path.Combine( Path.GetTempPath(), "decima_sheet.py" );
	File.WriteAllText( script, "import sys,os\nfrom PIL import Image\nf=sys.argv[2:]\ni=[Image.open(x) for x in f]\nn=min(4,len(i)); w=i[0].width\ns=Image.new('RGB',(w*n,w*((len(i)+n-1)//n)))\nfor k,x in enumerate(i): s.paste(x,(k%n*w,k//n*w))\ns.save(sys.argv[1])\n[os.remove(x) for x in f]\n" );
	System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "python", $"\"{script}\" \"{output}\" " + string.Join( " ", parts.Select( p => $"\"{p}\"" ) ) ) { UseShellExecute = false } ).WaitForExit();
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using DecimaEngine.Formats;

/// <summary>What the probe does with Death Stranding 2.</summary>
static class Ds2
{
	public const string Folder = @"G:\SteamLibrary\steamapps\common\DEATH STRANDING 2 - ON THE BEACH";

	public static Ds2Files Open()
	{
		var watch = Stopwatch.StartNew();
		var files = new Ds2Files( p => File.Exists( Path.Combine( Folder, p ) ) ? File.OpenRead( Path.Combine( Folder, p ) ) : null );
		Console.WriteLine( $"{files.Groups.Length} groups in {files.Files.Length} files, opened in {watch.ElapsedMilliseconds} ms" );
		return files;
	}

	/// <summary>Reads every group with one of these types in it (or every n-th of all of them), and says what stopped the ones that failed.</summary>
	public static void Survey( string[] args )
	{
		using var files = Open();
		int each = args.Length > 1 && int.TryParse( args[1], out int n ) ? n : 1;
		var wanted = args.Skip( 2 ).ToHashSet();
		var counts = new Dictionary<string, int>();
		var groups = new List<int>();
		for ( int g = 0; g < files.Groups.Length; g++ )
		{
			bool has = wanted.Count == 0;
			for ( int i = 0; i < files.Groups[g].TypeCount; i++ )
			{
				string name = files.TypeOf( g, i )?.Name ?? "?";
				counts[name] = counts.GetValueOrDefault( name ) + 1;
				has |= wanted.Contains( name );
			}
			if ( has ) groups.Add( g );
		}
		foreach ( var name in new[] { "?", "ArtPartsDataResource", "ArtPartsModelResource", "SkinnedModelResource", "ModelPartResource", "PrefabResource", "ObjectCollection", "MultiMeshResource", "LodMeshResource", "StaticMeshResource", "RegularSkinnedMeshResource", "PrefabInstance", "StaticMeshInstance", "Texture", "TextureSet" } )
			Console.WriteLine( $"  {name} {counts.GetValueOrDefault( name )}" );
		groups = groups.Where( ( _, i ) => i % each == 0 ).ToList();
		var watch = Stopwatch.StartNew();
		int objects = 0;
		Parallel.ForEach( groups, g => Interlocked.Add( ref objects, files.Open( g ).Count( o => o is not null ) ) );
		Console.WriteLine( $"{groups.Count} groups read in {watch.ElapsedMilliseconds} ms: {objects} objects, {files.Broken.Count} groups broken" );
		foreach ( var kind in files.Broken.GroupBy( b => b.Value.Split( ':' )[0] ).OrderByDescending( k => k.Count() ).Take( 40 ) )
			Console.WriteLine( $"  {kind.Count(),6} {kind.Key}: {kind.First().Value.Split( ": ", 2 ).Last()} (group {kind.First().Key})" );
	}

	/// <summary>What a group holds.</summary>
	public static void List( string[] args )
	{
		using var files = Open();
		int g = int.Parse( args[1] );
		var group = files.Groups[g];
		Console.WriteLine( $"group {group.Id}: {group.TypeCount} objects, {group.SubGroupCount} sub groups, {group.LocatorCount} locators, roots {string.Join( ",", files.Roots( g ).Take( 20 ) )}" );
		var objects = files.Open( g );
		for ( int i = 0; i < objects.Length; i++ ) Console.WriteLine( $"{i} {files.TypeOf( g, i )?.Name} {( objects[i] is null ? "unread" : files.NameOf( objects[i] ) )}" );
		if ( files.Broken.TryGetValue( g, out var why ) ) Console.WriteLine( why );
	}

	/// <summary>Checks what the models are built on: that a mesh's arrays fill its data, which bones vertices name, the kinds of techniques, the names there are.</summary>
	public static void Check( string[] args )
	{
		using var files = Open();
		int each = int.Parse( args[1] );
		int exact = 0, off = 0, skinned = 0, beyondList = 0, beyondJoints = 0, posed = 0, bound = 0, named = 0, sets = 0, shown = 0;
		var kinds = new SortedDictionary<long, int>();
		var states = new SortedDictionary<long, int>();
		var strings = new Dictionary<string, (int Count, string Sample)>();
		for ( int g = 0; g < files.Groups.Length; g += each )
			foreach ( var item in files.Open( g ) )
			{
				if ( item is null ) continue;
				for ( int f = 0; f < item.Values.Length; f++ )
					if ( item.Values[f] is string { Length: > 3 } text )
					{
						string key = item.Type.Name + "." + item.Type.FieldNames[f];
						strings[key] = (strings.GetValueOrDefault( key ).Count + 1, text);
					}
				if ( item.Type.Name == "TextureSet" ) { sets++; if ( files.NameOf( item ).Length > 0 ) { named++; if ( shown++ < 25 ) Console.WriteLine( files.NameOf( item ) ); } }
				if ( item.Type.Name == "Skeleton" ) { if ( item["EdgeAnimSkeleton"] is byte[] { Length: > 0 } ) posed++; if ( item.List( "BindPose" ).Length > 0 ) bound++; }
				if ( item.Type.Name == "RenderEffectResource" )
					foreach ( DecimaObject set in item.List( "TechniqueSets" ) )
						foreach ( DecimaObject technique in set.List( "RenderTechniques" ) )
						{
							long kind = ( technique.Int( "PackedData" ) & 63 ) - 1, state = technique.Part( "RenderTechniqueState" ).Int( "PackedData" );
							kinds[kind] = kinds.GetValueOrDefault( kind ) + 1;
							if ( kind == 5 ) states[state] = states.GetValueOrDefault( state ) + 1;
						}
				if ( item.Type.Name is not ( "StaticMeshResource" or "RegularSkinnedMeshResource" ) ) continue;
				var seen = new HashSet<DecimaObject>();
				long at = 0;
				int most = -1;
				void Take( int stride, int count ) { int a = stride, b = 16; while ( b != 0 ) (a, b) = (b, a % b); int to = stride / a * 16; at = ( at + to - 1 ) / to * to + (long)stride * count; }
				foreach ( var link in item.List( "Primitives" ) )
				{
					var primitive = files.Follow( item, link as Link );
					var v = files.Follow( primitive, primitive.Link( "VertexArray" ) );
					var x = files.Follow( primitive, primitive.Link( "IndexArray" ) );
					if ( v?.Extra is VertexArray { Streaming: true } vertices && seen.Add( v ) ) foreach ( var stream in vertices.Streams ) Take( stream.Stride, vertices.Count );
					if ( x?.Extra is IndexArray { Streaming: true } indices && seen.Add( x ) ) Take( indices.Stride, indices.Count );
				}
				int length = ( item.Extra as DataSource )?.Length ?? 0;
				if ( at == length ) exact++;
				else if ( off++ < 5 ) Console.WriteLine( $"group {g} {item}: {at} of {length}" );
				if ( item.Type.Name != "RegularSkinnedMeshResource" || at != length || length == 0 || skinned > 300 ) continue;
				skinned++;
				var data = files.Read( (DataSource)item.Extra );
				var first = files.Follow( item, item.List( "Primitives" )[0] as Link );
				var array = files.Follow( first, first.Link( "VertexArray" ) ).Extra as VertexArray;
				var points = Vertices.Read( array, data, 0, true );
				if ( points.Bones is not null ) for ( int i = 0; i < points.Bones.Length; i++ ) if ( points.Weights[i] > 0 ) most = Math.Max( most, points.Bones[i] );
				int list = ( files.Follow( item, item.Link( "SkinnedMeshJointBindings" ) )?["JointIndexList"] as ushort[] )?.Length ?? -1, joints = files.Follow( item, item.Link( "Skeleton" ) )?.List( "Joints" ).Length ?? -1;
				if ( most >= list ) beyondList++;
				if ( most >= joints ) beyondJoints++;
				if ( skinned < 12 ) Console.WriteLine( $"{item}: bones to {most}, list {list}, joints {joints}, {array.Streams.Length} streams: {string.Join( " | ", array.Streams.Select( s => s.Stride + ": " + string.Join( " ", s.Elements.Select( e => $"{e.Use}/{e.Storage}x{e.Slots}@{e.Offset}" ) ) ) )}" );
			}
		Console.WriteLine( $"meshes: {exact} fill their data, {off} don't; {skinned} skinned, {beyondList} name bones past the list, {beyondJoints} past the skeleton" );
		Console.WriteLine( $"skeletons: {posed} posed, {bound} with a bind pose; texture sets {sets}, {named} named" );
		Console.WriteLine( "kinds " + string.Join( " ", kinds.Select( k => $"{k.Key}:{k.Value}" ) ) );
		Console.WriteLine( "states " + string.Join( " ", states.OrderByDescending( k => k.Value ).Take( 12 ).Select( k => $"{k.Key:x}:{k.Value}" ) ) );
		foreach ( var s in strings.OrderByDescending( s => s.Value.Count ).Take( 45 ) ) Console.WriteLine( $"  {s.Value.Count,7} {s.Key}: {s.Value.Sample}" );
	}

	static readonly string list = @"D:\dev\sbox-decima-mount\build\ds2_models.txt";

	/// <summary>render a sheet: ds2render out.png yaw name|name#n|group:index ..., with @across,up,zoom to look closer</summary>
	public static void RenderAll( string[] args )
	{
		using var files = Open();
		var places = files.Groups.Select( ( g, i ) => (g.Id, i) ).ToDictionary( g => g.Id, g => g.i );
		var models = File.ReadAllLines( list ).Select( l => l.Split( '|' ) ).ToList();
		var parts = new List<string>();
		foreach ( var word in args.Skip( 3 ) )
		{
			var bits = word.Split( '@' );
			var name = bits[0].Split( '#' );
			System.Numerics.Vector4? close = bits.Length > 1 && bits[1].Split( ',' ) is var c ? new( float.Parse( c[0] ), float.Parse( c[1] ), float.Parse( c[2] ), 0 ) : null;
			var found = models.Where( m => m[0].Contains( name[0] ) || $"{m[1]}:{m[2]}" == name[0] ).Skip( name.Length > 1 ? int.Parse( name[1] ) : 0 ).FirstOrDefault();
			if ( found is null ) { Console.WriteLine( $"no {word}" ); continue; }
			var root = files.Open( places[int.Parse( found[1] )] )[int.Parse( found[2] )];
			var watch = Stopwatch.StartNew();
			var model = DecimaModelBuilder.Build( files, root );
			Console.WriteLine( $"{string.Join( '|', found )}: {model.Meshes.Count} meshes ({model.Meshes.Count( m => m.Hidden )} hidden), {model.Triangles} triangles, {model.Bones.Count} bones, {watch.ElapsedMilliseconds} ms" );
			foreach ( var problem in model.Problems.Take( 3 ) ) Console.WriteLine( "  " + problem );
			if ( Environment.GetEnvironmentVariable( "SHOW" ) == "1" )
				foreach ( var m in model.Meshes ) Console.WriteLine( $"   {m.Name} {m.Indices.Length / 3} {m.Positions.Aggregate( System.Numerics.Vector3.Min ):0.00} {m.Positions.Aggregate( System.Numerics.Vector3.Max ):0.00} {m.Material?.Key}" );
			if ( model.Meshes.Count == 0 ) continue;
			string part = args[1] + "." + parts.Count;
			Render.Model( files, model, part, yaw: float.Parse( args[2] ), close: close );
			parts.Add( part + ".ppm" );
		}
		Program.Sheet( args[1], parts );
	}

	/// <summary>Everything the materials of a model bind: ds2bind group:index [every technique]</summary>
	public static void Bindings( string[] args )
	{
		using var files = Open();
		var places = files.Groups.Select( ( g, i ) => (g.Id, i) ).ToDictionary( g => g.Id, g => g.i );
		var at = args[1].Split( ':' ).Select( int.Parse ).ToArray();
		string want = null;
		var seen = new HashSet<DecimaObject>();
		void Walk( DecimaObject item, int depth )
		{
			if ( item is null || depth > 14 || !seen.Add( item ) ) return;
			if ( item.Type.Name == "RenderEffectResource" )
			{
				Console.WriteLine( $"== effect {item.Id}" );
				foreach ( DecimaObject technique in ( (DecimaObject)item.List( "TechniqueSets" )[0] ).List( "RenderTechniques" ) )
				{
					long packed = technique.Int( "PackedData" );
					Console.WriteLine( $"  technique {( packed & 63 ) - 1} on {packed >> 6 & 1} packed {packed:x} state {technique.Part( "RenderTechniqueState" ).Int( "PackedData" ):x4}" );
					if ( args.Length < 3 && ( packed & 63 ) - 1 is not ( 5 or 7 or 9 or 24 ) ) continue;
					foreach ( DecimaObject binding in technique.List( "TextureBindings" ) )
					{
						var texture = files.Follow( item, binding.Link( "TextureResource" ) );
						if ( want is not null && texture is not null && texture.Id.ToString().StartsWith( want ) ) { File.WriteAllBytes( Path.Combine( @"D:\dev\sbox-decima-mount\build", want + ".dds" ), Dds.From( texture.Extra as TextureData ?? (TextureData)files.Follow( texture, ( (DecimaObject)texture.List( "Entries" )[1] ).Link( "Texture" ) ).Extra, files.Read, 1024 ) ); return; }
						long p = binding.Int( "PackedData" );
						Console.WriteLine( $"     {(TextureRole)( p >> 2 & 15 ),-12} kind {p & 3} channel {p >> 6 & 7} rest {p >> 9:x} {texture?.Type.Name} {texture?.Id.ToString()[..6]} {( texture is null ? "" : files.NameOf( texture ) )} {( texture?.Extra is TextureData d ? $"{d.Width}x{d.Height} f{d.Format} k{d.Kind} c{d.ColorSpace}" : "" )} {( texture?.Type.Name == "TextureSet" ? string.Join( " ", texture.List( "Entries" ).Select( e => $"{( (DecimaObject)e ).Int( "PackingInfo" ):x8}/{( files.Follow( texture, ( (DecimaObject)e ).Link( "Texture" ) )?.Extra as TextureData )?.Format}" ) ) : "" )}" );
					}
				}
				return;
			}
			if ( item.Type.Name is "Skeleton" or "Texture" or "TextureSet" ) return;
			void Values( DecimaObject part ) { foreach ( var value in part.Values ) if ( value is Link link ) Walk( files.Follow( item, link ), depth + 1 ); else if ( value is DecimaObject inner ) Values( inner ); else if ( value is object[] many ) foreach ( var one in many ) if ( one is Link l ) Walk( files.Follow( item, l ), depth + 1 ); else if ( one is DecimaObject o ) Values( o ); }
			Values( item );
		}
		if ( args.Length > 3 ) want = args[3];
		Walk( files.Open( places[at[0]] )[at[1]], 0 );
	}

	/// <summary>Builds every n-th model of the list and says what goes wrong.</summary>
	public static void Models( string[] args )
	{
		using var files = Open();
		int each = int.Parse( args[1] ), done = 0, empty = 0, bad = 0, bare = 0, shown = 0;
		long triangles = 0;
		var gate = new object();
		var models = File.ReadAllLines( list ).Where( ( _, i ) => i % each == 0 ).Select( l => l.Split( '|' ) ).ToList();
		var watch = Stopwatch.StartNew();
		Parallel.ForEach( models, new ParallelOptions { MaxDegreeOfParallelism = 8 }, m =>
		{
			string why = null;
			DecimaModel model = null;
			try { model = DecimaModelBuilder.Build( files, files.Open( files.PlaceOf( int.Parse( m[1] ) ) )[int.Parse( m[2] )] ); why = model.Problems.FirstOrDefault(); }
			catch ( Exception e ) { why = e.GetType().Name + " " + e.Message; }
			lock ( gate )
			{
				done++;
				if ( why is not null ) { bad++; if ( shown++ < 12 ) Console.WriteLine( $"  {m[0]}: {why}" ); }
				if ( model is null ) return;
				triangles += model.Triangles;
				if ( model.Meshes.Count == 0 ) { empty++; if ( empty < 6 ) Console.WriteLine( $"  empty {m[0]} {m[3]}" ); }
				else if ( model.Meshes.All( x => x.Material?[TextureRole.Color] is null ) ) bare++;
			}
		} );
		Console.WriteLine( $"{done} models in {watch.ElapsedMilliseconds} ms, {triangles / 1e6:0.0} million triangles: {bad} with problems, {empty} empty, {bare} without a colour texture" );
	}

	/// <summary>Every shading group a DS1 model draws whose textures come from a set starting so: sambind path set technique...</summary>
	public static void First( DsFiles files, string[] args )
	{
		var root = DecimaModelBuilder.Root( files.Open( args[1] ).Objects );
		var seen = new HashSet<DecimaObject>();
		var effects = new HashSet<string>();
		var kinds = args.Skip( 3 ).Select( int.Parse ).ToHashSet();
		void Walk( DecimaObject item, int depth )
		{
			if ( item is null || depth > 16 || !seen.Add( item ) ) return;
			if ( item.Type.Name == "RenderEffectResource" )
			{
				var techniques = ( (DecimaObject)item.List( "TechniqueSets" )[0] ).List( "RenderTechniques" ).Cast<DecimaObject>().ToList();
				if ( !techniques.Any( t => t.List( "TextureBindings" ).Any( b => files.Follow( item, ( (DecimaObject)b ).Link( "TextureResource" ) )?.Id.ToString().StartsWith( args[2] ) == true ) ) ) return;
				if ( !effects.Add( item.Id.ToString() ) || effects.Count > 2 ) return;
				Console.WriteLine( $"== {files.NameOf( item )} {item.Id}: techniques {string.Join( " ", techniques.Select( t => t.Int( "TechniqueType" ) ) )}" );
				foreach ( var t in techniques.Where( t => kinds.Contains( (int)t.Int( "TechniqueType" ) ) ) )
				{
					Console.WriteLine( $" technique {t.Int( "TechniqueType" )} state {t.Part( "RenderTechniqueState" ).Int( "PackedData" ):x}" );
					foreach ( DecimaObject b in t.List( "TextureBindings" ) )
					{
						var x = files.Follow( item, b.Link( "TextureResource" ) );
						Console.WriteLine( $"   {(TextureRole)( b.Int( "PackedData" ) >> 2 & 15 ),-12} {b.Int( "PackedData" ) >> 6:x} {x?.Id.ToString()[..6]} {( x is null ? "" : files.NameOf( x ) )} {( x?.Type.Name == "TextureSet" ? string.Join( " ", DecimaMaterial.Set( files, x, "" ).Select( u => $"{u.Role}{u.Use.Key[^2..]}{( u.Use.Channel >= 0 ? "." + "rgba"[u.Use.Channel] : "" )}" ).Distinct() ) : x?.Extra is TextureData d ? $"{d.Width}x{d.Height} f{d.Format} k{d.Kind} c{d.ColorSpace}" : x?.Type.Name )}" );
					}
					foreach ( DecimaObject v in t.List( "VariableBindings" ) )
						Console.WriteLine( $"   var {v.Int( "BindingNameHash" ):x8} id {v.Int( "VariableIDHash" ):x8} type {v.Int( "VariableType" )}: {string.Join( " ", Enumerable.Range( 0, 4 ).Select( i => BitConverter.Int32BitsToSingle( (int)v.Int( "VariableData" + i ) ).ToString( "0.####" ) ) )}" );
				}
				return;
			}
			if ( item.Type.Name is "Texture" or "TextureSet" ) return;
			void Values( DecimaObject part ) { foreach ( var value in part.Values ) One( value ); }
			void One( object value ) { if ( value is Link link ) Walk( files.Follow( item, link ), depth + 1 ); else if ( value is DecimaObject inner ) Values( inner ); else if ( value is object[] many ) foreach ( var one in many ) One( one ); }
			Values( item );
		}
		Walk( root, 0 );
	}

	/// <summary>What DS1 objects of a type whose name has this in it say: ds1types path words...</summary>
	public static void Colours( DsFiles files, string[] args )
	{
		foreach ( var name in files.Names.Where( n => n.Contains( args[1] ) ).DefaultIfEmpty( args[1] ).Take( 400 ) )
			foreach ( var item in ( files.Open( name )?.Objects ?? new List<DecimaObject>() ).Where( o => args.Length < 3 || args.Skip( 2 ).Any( w => o.Type.Name.Contains( w ) ) ) )
				Console.WriteLine( $"{name} {item.Type.Name}: {string.Join( ", ", item.Type.FieldNames.Zip( item.Values, ( f, v ) => $"{f}={( v is Link l ? l.Path + l.Id.ToString()[..6] : v is object[] a ? $"[{a.Length}: {string.Join( " ", a.Take( 3 ) )}]" : v is DecimaObject o ? "(" + string.Join( " ", o.Values ) + ")" : v )}" ) )}" );
	}

	public static void Swap( DsFiles files, string path )
	{
		var file = files.Open( path );
		foreach ( var swap in file.Objects.Where( o => o.Type.Name == "DSRenderEffectSwapper" ) )
		{
			Console.WriteLine( "keys " + string.Join( " ", ( swap["HashKeys"] as int[] ?? Array.Empty<int>() ).Select( k => k.ToString( "x8" ) ) ) + " variations " + swap.Int( "NumVariation" ) );
			foreach ( var link in swap.List( "SwapperElements" ) )
			{
				var element = files.Follow( swap, link as Link );
				Console.WriteLine( "element " + element.Id + " keys " + element.List( "UUIDKeys" ).Length );
				var values = element.List( "RenderEffectValues" );
				for ( int i = 0; i < Math.Min( 2, values.Length ); i++ )
				{
					var row = values[i] as object[] ?? Array.Empty<object>();
					Console.WriteLine( "  " + element.List( "UUIDKeys" )[i] + " -> " + row.Length + " effects" );
					foreach ( var effectLink in row.Take( 3 ) )
					{
						var effect = files.Follow( element, effectLink as Link );
						if ( effect is null ) { Console.WriteLine( "    missing" ); continue; }
						var technique = ( (DecimaObject)effect.List( "TechniqueSets" )[0] ).List( "RenderTechniques" ).Cast<DecimaObject>().FirstOrDefault( t => t.Int( "TechniqueType" ) == 4 );
						Console.WriteLine( "    effect " + effect.Id.ToString()[..8] + " " + files.NameOf( effect ) );
						if ( technique is null ) continue;
						foreach ( DecimaObject b in technique.List( "TextureBindings" ) )
						{
							var x = files.Follow( effect, b.Link( "TextureResource" ) );
							string name = x is null ? "" : files.NameOf( x );
							if ( name.Contains( "lut" ) || name.Contains( "cvar" ) || name.Contains( "suit" ) || ( b.Int( "PackedData" ) >> 2 & 15 ) == 0 && name.Contains( "textures/sam" ) )
								Console.WriteLine( "      " + (TextureRole)( b.Int( "PackedData" ) >> 2 & 15 ) + " " + name );
						}
						foreach ( DecimaObject v in technique.List( "VariableBindings" ) )
						{
							float a = BitConverter.Int32BitsToSingle( (int)v.Int( "VariableData0" ) );
							if ( a != 0 && a != 1 ) Console.WriteLine( $"      var {v.Int( "VariableIDHash" ):x8} {a:0.###}" );
						}
					}
				}
			}
		}
	}
}
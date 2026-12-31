// Loads the installed mount in s&box's own test host, without a window, and loads models through it.
//   run.ps1 <mount ident> <model path or part of one>...
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
string sbox = Environment.GetEnvironmentVariable( "SBOX_DIR" );
string managed = Path.Combine( sbox, "bin", "managed" );
Environment.CurrentDirectory = sbox;
Environment.SetEnvironmentVariable( "PATH", Path.Combine( sbox, "bin", "win64" ) + ";" + Environment.GetEnvironmentVariable( "PATH" ) );
AppDomain.CurrentDomain.AssemblyResolve += ( _, e ) =>
{
	string path = Path.Combine( managed, new AssemblyName( e.Name ).Name + ".dll" );
	return File.Exists( path ) ? Assembly.LoadFrom( path ) : null;
};
var app = Assembly.LoadFrom( Path.Combine( managed, "Sandbox.AppSystem.dll" ) );
dynamic host = Activator.CreateInstance( app.GetType( "Sandbox.TestAppSystem" ) );
app.GetType( "Sandbox.TestAppSystem" ).GetMethod( "Init" ).Invoke( host, null );
Console.WriteLine( "host is up" );

var engine = Assembly.LoadFrom( Path.Combine( managed, "Sandbox.Engine.dll" ) );
var mounting = Assembly.LoadFrom( Path.Combine( managed, "Sandbox.Mounting.dll" ) );
var hostType = mounting.GetType( "Sandbox.Mounting.MountHost" );
object mounts = null;
foreach ( var type in engine.GetTypes() )
	foreach ( var field in type.GetFields( BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public ).Where( f => f.FieldType == hostType ) )
	{
		Console.WriteLine( $"{type.FullName}.{field.Name} = {field.GetValue( null ) ?? "null"}" );
		mounts ??= field.GetValue( null );
		if ( mounts is null )
			foreach ( var m in type.GetMethods( Any | BindingFlags.DeclaredOnly ) ) Console.WriteLine( "   " + m );
	}
if ( mounts is null ) return 1;
var all = ( (System.Collections.IEnumerable)hostType.GetProperty( "All", Any ).GetValue( mounts ) ).Cast<object>().ToList();
var mountType = mounting.GetType( "Sandbox.Mounting.BaseGameMount" );
object Get( object item, string name ) => item.GetType().GetProperties( Any ).Concat( mountType.GetProperties( Any ) ).First( p => p.Name == name && p.DeclaringType.IsInstanceOfType( item ) ).GetValue( item );
foreach ( var m in all ) if ( !(bool)Get( m, "IsInstalled" ) ) continue; else Console.WriteLine( $"mount {Get( m, "Ident" )} is installed" );
var mine = all.FirstOrDefault( m => (string)Get( m, "Ident" ) == args[0] );
if ( mine is null ) return 1;
// There is no Steam here to say where the game is: tell it as a dedicated server is told
var paths = new Dictionary<string, string> { ["dsdc"] = @"D:\SteamLibrary\steamapps\common\DEATH STRANDING DIRECTORS CUT", ["ds2"] = @"G:\SteamLibrary\steamapps\common\DEATH STRANDING 2 - ON THE BEACH" };
hostType.GetProperty( "IsDedicatedServer", Any ).SetValue( mounts, true );
var settingsType = mounting.GetType( "Sandbox.Mounting.MountSettings" );
object settings = Activator.CreateInstance( settingsType, true );
settingsType.GetProperty( "Path", Any ).SetValue( settings, paths[args[0]] );
settingsType.GetProperty( "Enabled", Any ).SetValue( settings, true );
( (System.Collections.IDictionary)hostType.GetProperty( "Settings", Any ).GetValue( mounts ) )[args[0]] = settings;
try { mountType.GetProperty( "Config", Any )?.SetValue( mine, settings ); } catch { }
mountType.GetMethod( "InitializeInternal", Any ).Invoke( mine, new[] { mounts } );
Console.WriteLine( $"installed {Get( mine, "IsInstalled" )}" );
( (Task)hostType.GetMethod( "Mount", Any ).Invoke( mounts, new object[] { args[0] } ) ).Wait( 120000 );
Console.WriteLine( $"mounted {Get( mine, "IsMounted" )}" );
var resources = ( (System.Collections.IEnumerable)Get( mine, "Resources" ) ).Cast<object>().ToList();
Console.WriteLine( $"{resources.Count} resources" );
var loader = mounting.GetType( "Sandbox.Mounting.ResourceLoader" );
if ( args.Length > 1 && args[1].StartsWith( "every:" ) )
{
	// every:<n> loads each nth model and says only what goes wrong
	int step = int.Parse( args[1][6..] ), done = 0, meshes = 0;
	var clock = System.Diagnostics.Stopwatch.StartNew();
	var slow = new List<(long, string)>();
	for ( int i = 0; i < resources.Count; i += step )
	{
		string path = (string)loader.GetProperty( "Path" ).GetValue( resources[i] );
		var timer = System.Diagnostics.Stopwatch.StartNew();
		try
		{
			object made = loader.GetMethods( Any ).First( m => m.Name == "Load" && m.GetParameters().Length == 0 ).Invoke( resources[i], null );
			done++;
			meshes += (int)made.GetType().GetProperty( "MeshCount" ).GetValue( made );
		}
		catch ( Exception e ) { Console.WriteLine( $"FAILED {path}: {e.GetBaseException().Message} {e.GetBaseException().StackTrace?.Split( (char)10 )[0]}" ); }
		slow.Add( (timer.ElapsedMilliseconds, path) );
	}
	Console.WriteLine( $"{done} loaded, {meshes} meshes, {clock.ElapsedMilliseconds} ms" );
	foreach ( var (ms, path) in slow.OrderByDescending( s => s.Item1 ).Take( 6 ) ) Console.WriteLine( $"  {ms} ms {path}" );
	Console.Out.Flush();
	Environment.Exit( 0 );
}
foreach ( var name in args.Skip( 1 ) )
	foreach ( var item in resources.Where( r => ( (string)loader.GetProperty( "Path" ).GetValue( r ) ).Contains( name ) ).Take( 1 ) )
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		try
		{
			object made = loader.GetMethods( Any ).First( m => m.Name == "Load" && m.GetParameters().Length == 0 ).Invoke( item, null );
			string Show( string p ) { try { var v = made.GetType().GetProperty( p )?.GetValue( made ); return v is System.Collections.ICollection c ? c.Count.ToString() : v?.ToString(); } catch ( Exception e ) { return e.GetBaseException().Message; } }
			Console.WriteLine( $"{loader.GetProperty( "Path" ).GetValue( item )}: {made} in {timer.ElapsedMilliseconds} ms; bounds {Show( "Bounds" )} bones {Show( "BoneCount" )} meshes {Show( "MeshCount" )} materials {Show( "Materials" )} error {Show( "IsError" )}" );
		}
		catch ( Exception e ) { Console.WriteLine( $"{name}: {e.GetBaseException()}" ); }
	}
Console.Out.Flush();
Environment.Exit( 0 );
return 0;

using DecimaEngine.Formats;
using DecimaEngine.Resource;

namespace DecimaEngine.Mounts;

/// <summary>
/// Death Stranding 2: On the Beach. The game has neither files nor names, so what can be loaded comes from a list made
/// beforehand (tools/probe, "ds2names"). Mounting reads the game's own table of what is where; nothing else is read until a
/// model is used.
/// </summary>
public sealed class DeathStranding2Mount : DecimaMount
{
	const long AppId = 3280350;

	public override string Ident => "ds2";
	public override string Title => "Death Stranding 2: On the Beach";
	public override long? SteamAppId => AppId;
	internal override string LogName => "Death Stranding 2 mount";

	BaseFileSystem fileSystem;
	Ds2Files files;
	internal override IDecimaFiles Files => files;

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) ) return;
		fileSystem = context.GetFileSystem( AppId );
		IsInstalled = fileSystem is not null && fileSystem.FileExists( Ds2Files.GraphPath );
	}

	protected override Task Mount( MountContext context )
	{
		Shutdown();
		var timer = System.Diagnostics.Stopwatch.StartNew();
		files = new Ds2Files( path => fileSystem.FileExists( path ) ? fileSystem.OpenRead( path ) : null );

		int people = 0, scenery = 0, parts = 0, gone = 0;
		foreach ( var (name, id, index) in Names() )
		{
			// After an update of the game a number may stand for something else
			int place = files.PlaceOf( id );
			if ( place < 0 || index >= files.Groups[place].TypeCount || files.TypeOf( place, index ) is not { } type || !DecimaModelBuilder.Makes( type.Name ) ) { gone++; continue; }
			string source = $"{place}:{index}";
			bool part = name.StartsWith( "parts/" );
			context.Add( ResourceType.Model, name, part ? new ModelLoader( source ) { Flags = ResourceFlags.DeveloperOnly } : new ModelLoader( source ) );
			if ( part ) parts++;
			else if ( name.StartsWith( "assembled/" ) ) people++;
			else scenery++;
		}
		Log.Info( $"{LogName}: {files.Files.Length} packages, {files.Groups.Length} groups in {timer.ElapsedMilliseconds} ms: "
			+ $"{people} assembled models, {scenery} props and buildings, {parts} single parts" );
		if ( files.Groups.Length != Ds2ModelNames.Groups || files.ObjectTypes.Length != Ds2ModelNames.Objects )
			Log.Warning( $"{LogName}: the game isn't the version the names were taken from. {gone} models are missing, and others may have the wrong name." );
		IsMounted = true;
		return Task.CompletedTask;
	}

	static IEnumerable<(string Name, int Group, int Index)> Names()
	{
		using var source = new System.IO.MemoryStream( Convert.FromBase64String( Ds2ModelNames.Packed ) );
		using var inflate = new System.IO.Compression.DeflateStream( source, System.IO.Compression.CompressionMode.Decompress );
		using var reader = new System.IO.StreamReader( inflate, System.Text.Encoding.UTF8 );
		while ( reader.ReadLine() is { } line )
		{
			var parts = line.Split( '|' );
			yield return (parts[0], int.Parse( parts[1] ), int.Parse( parts[2] ));
		}
	}

	protected override void Shutdown()
	{
		ForgetResources();
		files?.Dispose();
		files = null;
	}

	internal override DecimaObject FindRoot( string source )
	{
		int colon = source.IndexOf( ':' );
		return files.Open( int.Parse( source.Substring( 0, colon ) ) )[int.Parse( source.Substring( colon + 1 ) )];
	}
}

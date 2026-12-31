using DecimaEngine.Formats;
using DecimaEngine.Resource;

namespace DecimaEngine.Mounts;

/// <summary>
/// Death Stranding Director's Cut. Opens the game's archives, takes the names of the files in them from the game's own
/// list, and registers a model for every name that is one. Nothing else is read until a model is used, so mounting takes
/// about a second.
/// </summary>
public sealed class DeathStrandingMount : DecimaMount
{
	const long AppId = 1850570;

	public override string Ident => "dsdc";
	public override string Title => "Death Stranding Director's Cut";
	public override long? SteamAppId => AppId;
	internal override string LogName => "Death Stranding mount";

	BaseFileSystem fileSystem;
	DsFiles files;
	internal override IDecimaFiles Files => files;
	internal DsFiles GameFiles => files;

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) ) return;
		fileSystem = context.GetFileSystem( AppId );
		IsInstalled = fileSystem is not null && fileSystem.FileExists( DsFiles.ArchivePath( "initial" ) );
	}

	protected override Task Mount( MountContext context )
	{
		Shutdown();
		var timer = System.Diagnostics.Stopwatch.StartNew();
		files = new DsFiles( path => fileSystem.FileExists( path ) ? fileSystem.OpenRead( path ) : null );

		int people = 0, scenery = 0, parts = 0;
		var taken = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var name in files.Names )
		{
			if ( Place( name, out bool part ) is not { } path || !files.Has( name ) || !taken.Add( path ) ) continue;
			context.Add( ResourceType.Model, path, part ? new ModelLoader( name ) { Flags = ResourceFlags.DeveloperOnly } : new ModelLoader( name ) );
			if ( part ) parts++;
			else if ( name.StartsWith( "ds/artparts/" ) ) people++;
			else scenery++;
		}
		int maps = 0, extra = 0;
		foreach ( var (id, area, title) in new[] { ("prologue", DecimaWorld.Prologue, "Prologue"), ("eastern", DecimaWorld.Eastern, "Eastern Region"), ("central", DecimaWorld.Central, "Central Region"), ("western", DecimaWorld.Western, "Western Region"), ("ww1", DecimaWorld.Ww1, "WW1"), ("ww2", DecimaWorld.Ww2, "WW2"), ("vietnam", DecimaWorld.Vietnam, "Vietnam"), ("beach", DecimaWorld.Beach, "The Beach"), ("firingrange", DecimaWorld.FiringRange, "Firing Range") } )
		{
			if ( !files.Has( $"levels/worlds/{area}/leveldata" ) || !taken.Add( $"maps/{id}.scene" ) ) continue;
			context.Add( ResourceType.Scene, "maps/" + id, new MapScene( area, title ) );
			maps++;
			foreach ( var prefab in DecimaWorld.Prefabs( files, area ) )
			{
				if ( ModelPath( prefab ) is not { } path || !taken.Add( path ) ) continue;
				string source = files.Has( prefab + "_resource" ) ? prefab + "_resource" : prefab;
				context.Add( ResourceType.Model, path, new ModelLoader( source ) );
				extra++;
			}
		}
		Log.Info( $"{LogName}: {files.ArchiveCount} archives, {files.Count} files, {files.Names.Length} names in {timer.ElapsedMilliseconds} ms: "
			+ $"{people} assembled models, {scenery} props and buildings, {parts} single parts, {maps} map, {extra} more for it" );
		IsMounted = true;
		return Task.CompletedTask;
	}

	/// <summary>The mount path of a placed prefab, or null when the game has no model for it.</summary>
	internal string ModelPath( string prefab )
	{
		if ( prefab is null ) return null;
		if ( files.Has( prefab + "_resource" ) && Place( prefab + "_resource", out _ ) is { } known ) return known;
		if ( files.Has( prefab ) && DecimaModelBuilder.Root( files.Open( prefab ).Objects ) is not null )
			return "maps/prefabs/" + prefab.Replace( '\\', '/' ).TrimStart( '/' );
		return null;
	}

	protected override void Shutdown()
	{
		ForgetResources();
		files?.Dispose();
		files = null;
	}

	internal override DecimaObject FindRoot( string source ) => files.Open( source ) is { } file ? DecimaModelBuilder.Root( file.Objects ) : null;

	/// <summary>Where a file's model goes in the mount, or null for a file that isn't one. The game's folders, less those that say nothing.</summary>
	static string Place( string name, out bool part )
	{
		part = false;
		if ( name.StartsWith( "ds/artparts/" ) )
			return name.Contains( "/part_" ) ? "assembled/" + name.Substring( 12 ) : null;
		if ( name.StartsWith( "levels/worlds/" ) )
			return name.Contains( "/layers/geometry/" ) || name.Contains( "/layers/water/" ) ? name.Substring( 7 ) : null;
		if ( !name.StartsWith( "ds/models/" ) ) return null;

		string rest = name.Substring( 10 );
		if ( rest.EndsWith( "_resource" ) )
			return rest.Substring( 0, rest.Length - 9 ).Replace( "/components/", "/" ).Replace( "/base/", "/" );
		if ( rest.EndsWith( "_lx" ) && rest.Contains( "/model/parts/" ) )
		{
			part = true;
			return "parts/" + rest.Substring( 0, rest.Length - 3 ).Replace( "/core/", "/" ).Replace( "/model/parts/", "/" );
		}
		if ( rest.EndsWith( "/model/model" ) )
			return rest.Substring( 0, rest.Length - 12 ).Replace( "/core/", "/" );
		return null;
	}
}

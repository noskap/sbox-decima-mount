using DecimaEngine.Formats;
using DecimaEngine.Mounts;

namespace DecimaEngine.Resource;

/// <summary>
/// The eastern region as an s&amp;box map: <c>mount://dsdc/maps/eastern.scene</c>. Ground from the tiles' height pictures,
/// painted with the landscape pictures, and the rocks, plants and buildings the tiles place.
/// </summary>
sealed class MapScene : SceneLoader<DeathStrandingMount>
{
	public override string Title => "Eastern Region";

	readonly List<Model> held = new();

	protected override void OnSceneUnloaded() => held.Clear();

	protected override void BuildScene()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var world = DecimaWorld.Read( Host.GameFiles, DecimaWorld.Eastern, Title );
		var root = new GameObject( true, Title ) { NetworkMode = NetworkMode.Never };

		AddLight( root );
		var ground = Child( root, "Ground" );
		foreach ( var tile in world.Tiles ) AddTile( ground, tile );

		var props = Child( root, "Props" );
		int placed = 0, missing = 0;
		var models = new Dictionary<string, Model>( StringComparer.OrdinalIgnoreCase );
		foreach ( var item in world.Placements )
		{
			string path = Host.ModelPath( item.Prefab );
			if ( path is null ) { missing++; continue; }
			if ( !models.TryGetValue( path, out var model ) )
				models[path] = model = Model.Load( $"mount://{Host.Ident}/{path}.vmdl" );
			if ( model is null || model.IsError ) { missing++; continue; }
			var go = Child( props, path.Substring( path.LastIndexOf( '/' ) + 1 ) );
			go.WorldTransform = ToEngine( item.Place );
			go.AddComponent<ModelRenderer>().Model = model;
			if ( model.Physics?.Parts?.Count > 0 ) go.AddComponent<ModelCollider>().Model = model;
			placed++;
		}

		var water = Child( root, "Water" );
		foreach ( var path in world.Water )
		{
			try
			{
				var file = Host.GameFiles.Open( path );
				var collection = file?.Objects.FirstOrDefault( o => o.Type.Name == "ObjectCollection" );
				if ( collection is null ) continue;
				var model = ModelMaker.Create( Host, DecimaModelBuilder.Build( Host.GameFiles, collection ), path );
				held.Add( model );
				var go = Child( water, path.Substring( path.LastIndexOf( '/' ) + 1 ) );
				go.AddComponent<ModelRenderer>().Model = model;
			}
			catch ( Exception e )
			{
				world.Problems.Add( $"{path}: {e.Message}" );
			}
		}

		AddStart( root, world );
		root.AddComponent<DecimaMapView>();

		Log.Info( $"{Host.LogName}: built {Title} in {timer.ElapsedMilliseconds} ms: {world.Tiles.Count} tiles, {placed} placed, {missing} missing, {world.Water.Count} water" );
		foreach ( var problem in world.Problems.Distinct().Take( 8 ) ) Log.Warning( $"{Host.LogName}: {Title}: {problem}" );
	}

	void AddTile( GameObject parent, WorldTile tile )
	{
		const int steps = 64;
		var material = Host.GetMaterial( Surface( tile ), new List<string>() );
		var vertices = new Vertex[ ( steps + 1 ) * ( steps + 1 ) ];
		var indices = new List<int>( steps * steps * 6 );
		var points = new List<Vector3>( vertices.Length );
		float originX = tile.X * 256f, originY = tile.Y * 256f;
		for ( int y = 0; y <= steps; y++ )
			for ( int x = 0; x <= steps; x++ )
			{
				float u = x / (float)steps, v = y / (float)steps;
				float height = tile.HeightAt( u, v );
				var position = DecimaWorld.ToEngine( new System.Numerics.Vector3( originX + u * 256f, originY + v * 256f, height ) );
				float hx = tile.HeightAt( Math.Min( 1, u + 1f / steps ), v ) - tile.HeightAt( Math.Max( 0, u - 1f / steps ), v );
				float hy = tile.HeightAt( u, Math.Min( 1, v + 1f / steps ) ) - tile.HeightAt( u, Math.Max( 0, v - 1f / steps ) );
				// Game x east, y north: engine x is north, engine y is west
				var dx = DecimaWorld.ToEngine( new System.Numerics.Vector3( 2, 0, hx ) ) - DecimaWorld.ToEngine( System.Numerics.Vector3.Zero );
				var dy = DecimaWorld.ToEngine( new System.Numerics.Vector3( 0, 2, hy ) ) - DecimaWorld.ToEngine( System.Numerics.Vector3.Zero );
				var normal = Vector3.Cross( dx, dy ).Normal;
				if ( normal.z < 0 ) normal = -normal;
				vertices[y * ( steps + 1 ) + x] = new Vertex
				{
					Position = position,
					Normal = normal,
					Tangent = new Vector4( 0, -1, 0, 1 ),
					// The landscape picture's first row is the north edge, as the height picture's is
					Uv = new Vector2( u, 1 - v ),
				};
				points.Add( position );
			}
		for ( int y = 0; y < steps; y++ )
			for ( int x = 0; x < steps; x++ )
			{
				int i = y * ( steps + 1 ) + x;
				// Wound so the ground faces up after the turn into s&box
				indices.Add( i ); indices.Add( i + 1 ); indices.Add( i + steps + 1 );
				indices.Add( i + 1 ); indices.Add( i + steps + 2 ); indices.Add( i + steps + 1 );
			}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer<Vertex>( vertices.Length, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		var bounds = BBox.FromPoints( points );
		mesh.Bounds = bounds;
		var model = Model.Builder.WithName( $"eastern/{tile.X}_{tile.Y}" ).AddMesh( mesh ).AddCollisionMesh( points, indices ).Create();
		held.Add( model );

		var go = Child( parent, $"Tile {tile.X},{tile.Y}" );
		go.AddComponent<ModelRenderer>().Model = model;
		go.AddComponent<ModelCollider>().Model = model;
	}

	static DecimaMaterial Surface( WorldTile tile )
	{
		var surface = new DecimaMaterial { Key = $"ground {tile.X} {tile.Y}", TwoSided = false };
		if ( tile.Albedo is not null )
			surface.Textures[TextureRole.Color] = new TextureUse { Key = $"ground {tile.X} {tile.Y}", Data = tile.Albedo };
		return surface;
	}

	static void AddLight( GameObject root )
	{
		var sun = Child( root, "Sun" );
		sun.WorldRotation = Rotation.From( 50, 140, 0 );
		var light = sun.AddComponent<DirectionalLight>();
		light.LightColor = new Color( 1.0f, 0.96f, 0.88f );
		light.Shadows = true;
		Child( root, "Ambient" ).AddComponent<AmbientLight>().Color = new Color( 0.35f, 0.40f, 0.48f );
	}

	static void AddStart( GameObject root, DecimaWorld world )
	{
		// Stand among the buildings, on the ground
		System.Numerics.Vector3 at = new( 0, 0, 180 );
		if ( world.Placements.Count > 0 )
		{
			var manmade = world.Placements.Where( p => p.Prefab.Contains( "/manmade/" ) || p.Prefab.Contains( "/building" ) ).ToList();
			var pick = manmade.Count > 0 ? manmade[manmade.Count / 2] : world.Placements[world.Placements.Count / 2];
			at = new System.Numerics.Vector3( pick.Place.M41, pick.Place.M42, pick.Place.M43 );
		}
		var tile = world.Tiles.FirstOrDefault( t => at.X >= t.X * 256 && at.X < ( t.X + 1 ) * 256 && at.Y >= t.Y * 256 && at.Y < ( t.Y + 1 ) * 256 );
		if ( tile is not null )
			at.Z = tile.HeightAt( ( at.X - tile.X * 256 ) / 256f, ( at.Y - tile.Y * 256 ) / 256f ) + 2;

		var spawn = Child( root, "Start" );
		spawn.WorldPosition = DecimaWorld.ToEngine( at );
		spawn.AddComponent<SpawnPoint>();
	}

	/// <summary>A game placement as an s&amp;box transform. Models are turned the same way: game (x, y, z) becomes (y, -x, z).</summary>
	static Transform ToEngine( System.Numerics.Matrix4x4 place )
	{
		var turn = new System.Numerics.Matrix4x4( 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 );
		System.Numerics.Matrix4x4.Invert( turn, out var back );
		var engine = turn * place * back;
		System.Numerics.Matrix4x4.Decompose( engine, out var scale, out var rotation, out _ );
		return new Transform( DecimaWorld.ToEngine( new System.Numerics.Vector3( place.M41, place.M42, place.M43 ) ), new Rotation( rotation.X, rotation.Y, rotation.Z, rotation.W ), new Vector3( scale.X, scale.Y, scale.Z ) );
	}

	static GameObject Child( GameObject parent, string name ) => new( true, name ) { Parent = parent, NetworkMode = NetworkMode.Never };

	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
	}
}

/// <summary>Lets the camera see across the region.</summary>
public sealed class DecimaMapView : Component
{
	protected override void OnUpdate()
	{
		if ( Scene.Camera is { } camera && camera.ZFar < 200000 ) camera.ZFar = 200000;
	}
}

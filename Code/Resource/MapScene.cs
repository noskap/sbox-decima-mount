using DecimaEngine.Formats;
using DecimaEngine.Mounts;
using Sandbox.Mounting;

namespace DecimaEngine.Resource;

/// <summary>
/// A Death Stranding region as an s&amp;box map. Ground from the tiles' height pictures, painted with the landscape
/// pictures, and the rocks, plants, concrete and buildings the region places.
/// </summary>
sealed class MapScene( string area, string title ) : SceneLoader<DeathStrandingMount>
{
	public override string Title => title;

	readonly List<Model> held = new();

	protected override void OnSceneUnloaded() => held.Clear();

	protected override void BuildScene()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var world = DecimaWorld.Read( Host.GameFiles, area, Title );
		var root = new GameObject( true, Title ) { NetworkMode = NetworkMode.Never };

		AddLight( root );
		var ground = Child( root, "Ground" );
		foreach ( var tile in world.Tiles ) AddTile( ground, tile );

		var props = Child( root, "Props" );
		props.IsStatic = true;
		int placed = 0, missing = 0;
		var models = new Dictionary<string, Model>( StringComparer.OrdinalIgnoreCase );
		var collision = root.AddComponent<DecimaMapCollision>();
		foreach ( var item in world.Placements )
		{
			string path = Host.ModelPath( item.Prefab );
			if ( path is null ) { missing++; continue; }
			if ( !models.TryGetValue( path, out var model ) )
				models[path] = model = Model.Load( $"mount://{Host.Ident}/{path}.vmdl" );
			if ( model is null || model.IsError ) { missing++; continue; }
			var go = Child( props, path.Substring( path.LastIndexOf( '/' ) + 1 ) );
			if ( WaterPool( item.Prefab ) )
			{
				var clipped = ClipWater( world, item.Place, model, $"{path}/{item.Place.M41:0.###}_{item.Place.M42:0.###}_{item.Place.M43:0.###}" );
				if ( clipped is null ) { go.Destroy(); continue; }
				held.Add( clipped );
				go.AddComponent<ModelRenderer>().Model = clipped;
				placed++;
				continue;
			}
			go.WorldTransform = ToEngine( item.Place );
			go.AddComponent<ModelRenderer>().Model = model;
			if ( Solid( item.Prefab ) && model.Physics?.Parts?.Count > 0 )
				collision.Add( go, model );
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

		AddEdge( root, water, world );
		AddStart( root, world );
		root.AddComponent<DecimaMapView>();
		PaintGround( ground, world );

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
		var model = Model.Builder.WithName( $"{area}/{tile.X}_{tile.Y}" ).AddMesh( mesh ).AddCollisionMesh( points, indices ).Create();
		held.Add( model );

		var go = Child( parent, $"Tile {tile.X},{tile.Y}" );
		go.AddComponent<ModelRenderer>().Model = model;
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;
	}

	/// <summary>
	/// The game keeps no ground past the last tile. Carry each open border outward, and the sea with it where the border is underwater.
	/// </summary>
	void AddEdge( GameObject root, GameObject water, DecimaWorld world )
	{
		if ( world.Tiles.Count == 0 ) return;
		var tiles = world.Tiles.ToDictionary( tile => ( tile.X, tile.Y ) );
		float sea = SeaLevel( water );
		var edge = Child( root, "Edge" );
		edge.IsStatic = true;
		var waterMaterial = water.Children.Select( child => child.Components.Get<ModelRenderer>()?.Model?.Materials.FirstOrDefault() ).FirstOrDefault( material => material is not null );
		const float reach = 8192f;
		const int steps = 24;

		foreach ( var tile in world.Tiles )
		{
			bool north = !tiles.ContainsKey( ( tile.X, tile.Y + 1 ) );
			bool south = !tiles.ContainsKey( ( tile.X, tile.Y - 1 ) );
			bool east = !tiles.ContainsKey( ( tile.X + 1, tile.Y ) );
			bool west = !tiles.ContainsKey( ( tile.X - 1, tile.Y ) );
			if ( !north && !south && !east && !west ) continue;
			var material = Host.GetMaterial( Surface( tile ), new List<string>() );
			float x0 = tile.X * world.TileSize, y0 = tile.Y * world.TileSize, size = world.TileSize;
			if ( north ) AddStrip( edge, tile, material, waterMaterial, sea, steps, x0, y0 + size, size, 0, 0, 1, reach, $"n{tile.X}_{tile.Y}" );
			if ( south ) AddStrip( edge, tile, material, waterMaterial, sea, steps, x0, y0, size, 0, 0, -1, reach, $"s{tile.X}_{tile.Y}" );
			if ( east ) AddStrip( edge, tile, material, waterMaterial, sea, steps, x0 + size, y0, 0, size, 1, 0, reach, $"e{tile.X}_{tile.Y}" );
			if ( west ) AddStrip( edge, tile, material, waterMaterial, sea, steps, x0, y0, 0, size, -1, 0, reach, $"w{tile.X}_{tile.Y}" );
			if ( north && east ) AddCorner( edge, tile, material, waterMaterial, sea, x0 + size, y0 + size, 1, 1, reach, $"ne{tile.X}_{tile.Y}" );
			if ( north && west ) AddCorner( edge, tile, material, waterMaterial, sea, x0, y0 + size, -1, 1, reach, $"nw{tile.X}_{tile.Y}" );
			if ( south && east ) AddCorner( edge, tile, material, waterMaterial, sea, x0 + size, y0, 1, -1, reach, $"se{tile.X}_{tile.Y}" );
			if ( south && west ) AddCorner( edge, tile, material, waterMaterial, sea, x0, y0, -1, -1, reach, $"sw{tile.X}_{tile.Y}" );
		}
	}

	static float SeaLevel( GameObject water )
	{
		var levels = water.Children
			.Select( child => child.Components.Get<ModelRenderer>()?.Model?.Bounds.Maxs.z ?? 0f )
			.Where( z => z > 1f )
			.OrderBy( z => z )
			.ToList();
		return levels.Count == 0 ? float.NaN : levels[levels.Count / 2] / DecimaWorld.Scale;
	}

	void AddStrip( GameObject parent, WorldTile tile, Material ground, Material waterMaterial, float sea, int steps, float x, float y, float dx, float dy, float ox, float oy, float reach, string name )
	{
		var land = new List<Vector3>();
		var wet = new List<Vector3>();
		var landIndex = new List<int>();
		var wetIndex = new List<int>();
		var landUv = new List<Vector2>();
		int across = steps, outward = 8;
		for ( int j = 0; j <= outward; j++ )
			for ( int i = 0; i <= across; i++ )
			{
				float along = i / (float)across, away = j / (float)outward;
				// Start a little inside the tile so the carried ground meets the shore
				float gx = x + dx * along + ox * ( reach * away - 8f );
				float gy = y + dy * along + oy * ( reach * away - 8f );
				float height = EdgeHeight( tile, gx, gy );
				land.Add( DecimaWorld.ToEngine( new System.Numerics.Vector3( gx, gy, height ) ) );
				landUv.Add( EdgeUv( tile, gx, gy ) );
				wet.Add( DecimaWorld.ToEngine( new System.Numerics.Vector3( gx, gy, sea ) ) );
			}
		for ( int j = 0; j < outward; j++ )
			for ( int i = 0; i < across; i++ )
			{
				int a = j * ( across + 1 ) + i;
				Quad( landIndex, a, a + 1, a + across + 1, a + across + 2 );
				if ( Wet( land[a].z, sea ) && Wet( land[a + 1].z, sea ) && Wet( land[a + across + 1].z, sea ) && Wet( land[a + across + 2].z, sea ) )
					Quad( wetIndex, a, a + 1, a + across + 1, a + across + 2 );
			}
		FaceUp( land, landIndex );
		FaceUp( wet, wetIndex );
		PlaceMesh( parent, ground, land, landUv, landIndex, $"{area}/edge/{name}", false );
		if ( waterMaterial is not null && wetIndex.Count > 0 )
			PlaceMesh( parent, waterMaterial, wet, null, wetIndex, $"{area}/edge/{name}/sea", false );
	}

	void AddCorner( GameObject parent, WorldTile tile, Material ground, Material waterMaterial, float sea, float x, float y, float ox, float oy, float reach, string name )
	{
		const int steps = 8;
		var land = new List<Vector3>();
		var wet = new List<Vector3>();
		var landIndex = new List<int>();
		var wetIndex = new List<int>();
		var landUv = new List<Vector2>();
		float height = EdgeHeight( tile, x, y );
		var uv = EdgeUv( tile, x, y );
		for ( int j = 0; j <= steps; j++ )
			for ( int i = 0; i <= steps; i++ )
			{
				float gx = x + ox * ( reach * i / steps - 8f ), gy = y + oy * ( reach * j / steps - 8f );
				land.Add( DecimaWorld.ToEngine( new System.Numerics.Vector3( gx, gy, height ) ) );
				landUv.Add( uv );
				wet.Add( DecimaWorld.ToEngine( new System.Numerics.Vector3( gx, gy, sea ) ) );
			}
		for ( int j = 0; j < steps; j++ )
			for ( int i = 0; i < steps; i++ )
			{
				int a = j * ( steps + 1 ) + i;
				Quad( landIndex, a, a + 1, a + steps + 1, a + steps + 2 );
				if ( Wet( land[a].z, sea ) ) Quad( wetIndex, a, a + 1, a + steps + 1, a + steps + 2 );
			}
		FaceUp( land, landIndex );
		FaceUp( wet, wetIndex );
		PlaceMesh( parent, ground, land, landUv, landIndex, $"{area}/edge/{name}", false );
		if ( waterMaterial is not null && wetIndex.Count > 0 )
			PlaceMesh( parent, waterMaterial, wet, null, wetIndex, $"{area}/edge/{name}/sea", false );
	}

	static bool Wet( float engineZ, float sea ) => !float.IsNaN( sea ) && engineZ / DecimaWorld.Scale <= sea + 0.75f;

	static float EdgeHeight( WorldTile tile, float x, float y )
	{
		float u = Math.Clamp( ( x - tile.X * 256f ) / 256f, 0f, 1f );
		float v = Math.Clamp( ( y - tile.Y * 256f ) / 256f, 0f, 1f );
		return tile.HeightAt( u, v );
	}

	static Vector2 EdgeUv( WorldTile tile, float x, float y )
	{
		float u = Math.Clamp( ( x - tile.X * 256f ) / 256f, 0f, 1f );
		float v = Math.Clamp( ( y - tile.Y * 256f ) / 256f, 0f, 1f );
		return new Vector2( u, 1f - v );
	}

	static void Quad( List<int> indices, int a, int b, int c, int d )
	{
		indices.Add( a ); indices.Add( b ); indices.Add( c );
		indices.Add( b ); indices.Add( d ); indices.Add( c );
	}

	/// <summary>Some borders run the other way, which turns the ground over. Keep every face looking up.</summary>
	static void FaceUp( List<Vector3> points, List<int> indices )
	{
		if ( indices.Count < 3 ) return;
		var normal = Vector3.Cross( points[indices[1]] - points[indices[0]], points[indices[2]] - points[indices[0]] );
		if ( normal.z >= 0 ) return;
		for ( int i = 0; i < indices.Count; i += 3 )
			( indices[i + 1], indices[i + 2] ) = ( indices[i + 2], indices[i + 1] );
	}

	void PlaceMesh( GameObject parent, Material material, List<Vector3> points, List<Vector2> uv, List<int> indices, string name, bool collide )
	{
		if ( indices.Count == 0 || material is null ) return;
		var vertices = new Vertex[points.Count];
		for ( int i = 0; i < points.Count; i++ )
			vertices[i] = new Vertex
			{
				Position = points[i],
				Normal = Vector3.Up,
				Tangent = new Vector4( 0, -1, 0, 1 ),
				Uv = uv is null ? Vector2.Zero : uv[i],
			};
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Length, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( points );
		var builder = Model.Builder.WithName( name ).AddMesh( mesh );
		if ( collide ) builder = builder.AddCollisionMesh( points, indices );
		var model = builder.Create();
		held.Add( model );
		var go = Child( parent, name.Substring( name.LastIndexOf( '/' ) + 1 ) );
		go.AddComponent<ModelRenderer>().Model = model;
		if ( collide )
		{
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;
		}
	}

	void PaintGround( GameObject ground, DecimaWorld world )
	{
		foreach ( var tile in world.Tiles )
		{
			if ( tile.Albedo is null ) continue;
			var go = ground.Children.FirstOrDefault( child => child.Name == $"Tile {tile.X},{tile.Y}" );
			var material = go?.Components.Get<ModelRenderer>()?.Model?.Materials.FirstOrDefault();
			if ( material is null ) continue;
			var dds = Dds.From( tile.Albedo, Host.GameFiles.Read, DecimaMount.MaxTextureSize );
			if ( dds is not null ) material.Set( "Color", TextureLoader.FromDds( dds ) );
		}
	}

	/// <summary>A water pool is a flat plane the game scales over a basin. Keep only the part above the ground.</summary>
	static bool WaterPool( string prefab ) =>
		prefab.Contains( "/water/natr_wter_p", StringComparison.OrdinalIgnoreCase );

	Model ClipWater( DecimaWorld world, System.Numerics.Matrix4x4 place, Model source, string path )
	{
		var material = source.Materials.FirstOrDefault();
		if ( material is null ) return null;
		var bounds = source.Bounds;
		// The model is already turned into s&box: engine x is game y, engine y is minus game x
		float minX = -bounds.Maxs.y / DecimaWorld.Scale, maxX = -bounds.Mins.y / DecimaWorld.Scale;
		float minY = bounds.Mins.x / DecimaWorld.Scale, maxY = bounds.Maxs.x / DecimaWorld.Scale;
		float localZ = bounds.Maxs.z / DecimaWorld.Scale;
		float span = Math.Max( maxX - minX, maxY - minY ) * Math.Max( ScaleOf( place ), 1f );
		int steps = Math.Clamp( (int)Math.Ceiling( span ), 4, 160 );
		var depth = new float[steps + 1, steps + 1];
		var game = new System.Numerics.Vector3[steps + 1, steps + 1];
		for ( int y = 0; y <= steps; y++ )
			for ( int x = 0; x <= steps; x++ )
			{
				float lx = minX + ( maxX - minX ) * x / steps, ly = minY + ( maxY - minY ) * y / steps;
				var at = System.Numerics.Vector3.Transform( new System.Numerics.Vector3( lx, ly, localZ ), place );
				game[x, y] = at;
				depth[x, y] = at.Z - GroundAt( world, at.X, at.Y );
			}

		var vertices = new List<Vertex>();
		var indices = new List<int>();
		for ( int y = 0; y < steps; y++ )
			for ( int x = 0; x < steps; x++ )
			{
				ClipCell( game[x, y], depth[x, y], game[x + 1, y], depth[x + 1, y], game[x + 1, y + 1], depth[x + 1, y + 1], vertices, indices );
				ClipCell( game[x, y], depth[x, y], game[x + 1, y + 1], depth[x + 1, y + 1], game[x, y + 1], depth[x, y + 1], vertices, indices );
			}
		if ( indices.Count == 0 ) return null;

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( vertices.Select( v => v.Position ) );
		return Model.Builder.WithName( path + "/pool" ).AddMesh( mesh ).Create();
	}

	static void ClipCell( System.Numerics.Vector3 a, float da, System.Numerics.Vector3 b, float db, System.Numerics.Vector3 c, float dc, List<Vertex> vertices, List<int> indices )
	{
		var poly = new List<(System.Numerics.Vector3 Point, float Depth)> { (a, da), (b, db), (c, dc) };
		var kept = new List<System.Numerics.Vector3>();
		for ( int i = 0; i < poly.Count; i++ )
		{
			var current = poly[i];
			var next = poly[( i + 1 ) % poly.Count];
			bool inside = current.Depth >= 0, nextInside = next.Depth >= 0;
			if ( inside ) kept.Add( current.Point );
			if ( inside != nextInside )
			{
				float t = current.Depth / ( current.Depth - next.Depth );
				kept.Add( System.Numerics.Vector3.Lerp( current.Point, next.Point, t ) );
			}
		}
		if ( kept.Count < 3 ) return;
		int first = vertices.Count;
		foreach ( var point in kept )
			vertices.Add( new Vertex
			{
				Position = DecimaWorld.ToEngine( point ),
				Normal = Vector3.Up,
				Tangent = new Vector4( 0, -1, 0, 1 ),
				Uv = Vector2.Zero,
			} );
		for ( int i = 1; i + 1 < kept.Count; i++ )
		{
			// Wound so the water faces up after the turn into s&box
			indices.Add( first ); indices.Add( first + i ); indices.Add( first + i + 1 );
		}
	}

	static float GroundAt( DecimaWorld world, float x, float y )
	{
		int tx = (int)Math.Floor( x / world.TileSize ), ty = (int)Math.Floor( y / world.TileSize );
		var tile = world.Tiles.FirstOrDefault( t => t.X == tx && t.Y == ty );
		if ( tile is null ) return float.PositiveInfinity;
		return tile.HeightAt( ( x - tx * world.TileSize ) / world.TileSize, ( y - ty * world.TileSize ) / world.TileSize );
	}

	static float ScaleOf( System.Numerics.Matrix4x4 place ) =>
		Math.Max( new System.Numerics.Vector3( place.M11, place.M12, place.M13 ).Length(), new System.Numerics.Vector3( place.M21, place.M22, place.M23 ).Length() );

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
			var manmade = world.Placements.Where( p => p.Prefab.Contains( "/building" ) || p.Prefab.Contains( "/manmade/" ) ).ToList();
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

	/// <summary>Grass, moss and snow decals are walked through. Rocks, cliffs, trees and buildings are not.</summary>
	internal static bool Solid( string prefab )
	{
		if ( string.IsNullOrEmpty( prefab ) ) return false;
		return !prefab.Contains( "/grass/", StringComparison.OrdinalIgnoreCase )
			&& !prefab.Contains( "/moss/", StringComparison.OrdinalIgnoreCase )
			&& !prefab.Contains( "/plant/", StringComparison.OrdinalIgnoreCase )
			&& !prefab.Contains( "/flower/", StringComparison.OrdinalIgnoreCase )
			&& !prefab.Contains( "decal", StringComparison.OrdinalIgnoreCase )
			&& !prefab.Contains( "natr_grss", StringComparison.OrdinalIgnoreCase )
			&& !prefab.Contains( "natr_moss", StringComparison.OrdinalIgnoreCase )
			&& !prefab.Contains( "dc_snow", StringComparison.OrdinalIgnoreCase )
			&& !WaterPool( prefab );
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
public sealed class DecimaMapView : Component, Component.ExecuteInEditor
{
	protected override void OnAwake() => Raise();
	protected override void OnUpdate() => Raise();

	void Raise()
	{
		if ( Scene.Camera is { } camera && camera.ZFar < 500000 ) camera.ZFar = 500000;
	}
}

/// <summary>
/// Solid scenery near the camera. The whole region's rocks and buildings are too many physics shapes to keep at once.
/// </summary>
public sealed class DecimaMapCollision : Component, Component.ExecuteInEditor
{
	const float Range = 12000;
	readonly List<(GameObject Go, Model Model)> solids = new();
	Vector3 last;
	TimeSince since;
	bool started;

	internal void Add( GameObject go, Model model ) => solids.Add( (go, model) );

	protected override void OnAwake() => Gather();
	protected override void OnStart() => Gather();

	/// <summary>Play mode copies the scene, so the list made while building is filled again from the placed models.</summary>
	void Gather()
	{
		if ( solids.Count > 0 ) return;
		var props = Scene.Directory.FindByName( "Props" ).FirstOrDefault();
		if ( props is null ) return;
		foreach ( var go in props.Children )
		{
			var model = go.Components.Get<ModelRenderer>()?.Model;
			if ( model is null || model.IsError || model.Physics?.Parts?.Count is not > 0 ) continue;
			if ( !MapScene.Solid( go.Name + " " + model.Name ) ) continue;
			solids.Add( (go, model) );
		}
	}

	protected override void OnUpdate()
	{
		var origin = Scene.Camera?.WorldPosition ?? WorldPosition;
		if ( started && since < 0.2f && origin.DistanceSquared( last ) < 400 * 400 ) return;
		started = true;
		since = 0;
		last = origin;
		float range2 = Range * Range;
		foreach ( var (go, model) in solids )
		{
			if ( !go.IsValid() ) continue;
			bool near = go.WorldPosition.DistanceSquared( origin ) <= range2;
			var collider = go.Components.Get<ModelCollider>();
			if ( near && collider is null )
			{
				collider = go.AddComponent<ModelCollider>();
				collider.Model = model;
				collider.Static = true;
			}
			else if ( !near && collider is not null )
				collider.Destroy();
		}
	}
}

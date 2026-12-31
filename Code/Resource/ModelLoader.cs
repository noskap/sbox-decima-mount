using DecimaEngine.Formats;
using DecimaEngine.Mounts;

namespace DecimaEngine.Resource;

/// <summary>
/// One of the games' models as an s&amp;box model: a prop or building, or a person, animal or machine with its bones.
/// The parts of an assembled one are body groups. Choice 0 is how the game draws it and choice 1 the opposite, so parts the
/// game hides (a mask, a hood that is up) can be switched on; "body" holds what can't be switched.
/// <para>
/// Loading is synchronous on the caller's thread: a load that waits on GameTask.RunInThreadAsync on the main thread never
/// finishes.
/// </para>
/// </summary>
internal sealed class ModelLoader( string source ) : ResourceLoader<DecimaMount>
{
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.TexCoord( 1 )] public Vector2 Uv2;
	}

	struct SkinnedVertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.TexCoord( 1 )] public Vector2 Uv2;
		[VertexLayout.BlendIndices] public Color32 Bones;
		[VertexLayout.BlendWeight] public Color32 Weights;
	}

	/// <summary>Inches in a metre.</summary>
	const float Scale = 39.3701f;

	/// <summary>Loads slower than this are logged.</summary>
	const long SlowMs = 1000;

	/// <summary>The body group of what is always drawn.</summary>
	const string BaseGroup = "body";

	/// <summary>s&amp;box counts all groups' choices together, up to 64: two for each part and one for <see cref="BaseGroup"/>.</summary>
	const int MaxParts = 31;

	protected override object Load()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var builder = Model.Builder.WithName( Path );
		DecimaModel model;
		try
		{
			var root = Host.FindRoot( source );
			if ( root is null ) return builder.Create();
			model = DecimaModelBuilder.Build( Host.Files, root );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"{Host.LogName}: couldn't read model {source}" );
			throw;
		}
		long readMs = timer.ElapsedMilliseconds;
		var problems = new List<string>( model.Problems );
		if ( model.Meshes.Count == 0 )
		{
			Log.Info( $"{Host.LogName}: {source} has nothing to draw; loaded empty" );
			return builder.Create();
		}

		foreach ( var bone in model.Bones )
		{
			System.Numerics.Matrix4x4.Decompose( bone.World, out _, out var turn, out var at );
			builder.AddBone( bone.Name, ToEngine( at ), new Rotation( turn.X, turn.Y, turn.Z, turn.W ), bone.Parent >= 0 ? model.Bones[bone.Parent].Name : null );
		}

		var bounds = BBox.FromPoints( model.Meshes.SelectMany( m => m.Positions ).Select( ToEngine ) );
		// Limbs reach outside the rest pose once something moves them
		if ( model.Bones.Count > 0 ) bounds = bounds.Grow( bounds.Size.Length * 0.25f );

		// Every choice in order first: choice 0 is what a group starts with, and one that draws nothing has to exist too
		var parts = Parts( model );
		if ( parts.Count > 0 ) builder.AddMesh( null, BaseGroup, 0 );
		foreach ( var part in parts )
			for ( int choice = 0; choice < 2; choice++ ) builder.AddMesh( null, part.Group, choice );

		foreach ( var mesh in model.Meshes )
		{
			int part = parts.FindIndex( p => p.Name == mesh.Name && p.Hidden == mesh.Hidden );
			if ( part < 0 && mesh.Hidden ) continue; // no room left to switch it with
			// s&box names a choice after its first mesh
			var made = part < 0 ? new Mesh( Host.GetMaterial( mesh.Material, problems ) ) : new Mesh( "shown", Host.GetMaterial( mesh.Material, problems ) );
			Fill( made, mesh, model.Bones.Count > 0 );
			made.Bounds = bounds;
			if ( parts.Count == 0 ) builder.AddMesh( made );
			else if ( part < 0 ) builder.AddMesh( made, BaseGroup, 0 );
			else builder.AddMesh( made, parts[part].Group, mesh.Hidden ? 1 : 0 );
		}

		var ragdoll = DecimaRagdoll.Build( model );
		if ( ragdoll.Bodies.Count > 1 ) AddRagdoll( builder, model, ragdoll );
		else AddPhysics( builder, model );
		var result = builder.Create();
		foreach ( var problem in problems.Distinct().Take( 8 ) ) Log.Warning( $"{Host.LogName}: {source}: {problem}" );
		if ( timer.ElapsedMilliseconds > SlowMs )
			Log.Info( $"{Host.LogName}: {source} took {timer.ElapsedMilliseconds} ms (reading {readMs} ms, the rest textures and materials): "
				+ $"{model.Meshes.Count} meshes, {model.Triangles} triangles, {model.Bones.Count} bones" );
		return result;
	}

	/// <summary>The parts that get a body group: the hidden ones first, as they can't be seen without one.</summary>
	static List<(string Name, bool Hidden, string Group)> Parts( DecimaModel model )
	{
		var result = new List<(string Name, bool Hidden, string Group)>();
		var found = model.Meshes.Select( m => (Name: m.Name ?? "", m.Hidden) ).Distinct().ToList();
		if ( found.Count < 2 ) return result;
		foreach ( var part in found.OrderBy( p => p.Hidden ? 0 : 1 ).Take( MaxParts ) )
		{
			if ( !part.Hidden && part.Name is "" or "body" ) continue;
			string group = part.Name.Length > 0 ? part.Name : "part";
			while ( result.Any( r => r.Group == group ) || group == BaseGroup ) group += part.Hidden ? "_hidden" : "_";
			result.Add( (part.Name, part.Hidden, group) );
		}
		return result;
	}

	static void Fill( Mesh made, ModelMesh mesh, bool skinned )
	{
		// A decal lies right on the surface it marks: lift it off by half a millimetre
		float lift = mesh.Material is { Decal: true } ? 0.02f : 0;
		if ( skinned )
		{
			var vertices = new SkinnedVertex[mesh.Positions.Length];
			for ( int i = 0; i < vertices.Length; i++ )
			{
				System.Numerics.Vector3 n = mesh.Normals[i];
				var t = mesh.Tangents[i];
				var normal = new Vector3( n.X, n.Y, n.Z );
				vertices[i] = new SkinnedVertex
				{
					Position = ToEngine( mesh.Positions[i] ) + normal * lift, Normal = normal, Tangent = new Vector4( t.X, t.Y, t.Z, t.W ),
					Uv = new Vector2( mesh.Uv[i].X, mesh.Uv[i].Y ), Uv2 = new Vector2( mesh.Uv2[i].X, mesh.Uv2[i].Y ),
				};
				(vertices[i].Bones, vertices[i].Weights) = Pack( mesh, i );
			}
			made.CreateVertexBuffer<SkinnedVertex>( vertices.Length, vertices );
		}
		else
		{
			var vertices = new Vertex[mesh.Positions.Length];
			for ( int i = 0; i < vertices.Length; i++ )
			{
				System.Numerics.Vector3 n = mesh.Normals[i];
				var t = mesh.Tangents[i];
				var normal = new Vector3( n.X, n.Y, n.Z );
				vertices[i] = new Vertex
				{
					Position = ToEngine( mesh.Positions[i] ) + normal * lift, Normal = normal, Tangent = new Vector4( t.X, t.Y, t.Z, t.W ),
					Uv = new Vector2( mesh.Uv[i].X, mesh.Uv[i].Y ), Uv2 = new Vector2( mesh.Uv2[i].X, mesh.Uv2[i].Y ),
				};
			}
			made.CreateVertexBuffer<Vertex>( vertices.Length, vertices );
		}
		made.CreateIndexBuffer( mesh.Indices.Length, mesh.Indices.ToList() );
	}

	/// <summary>A vertex's bones and weights in bytes. The weights add up to 255: what rounding leaves goes to the strongest.</summary>
	static (Color32 Bones, Color32 Weights) Pack( ModelMesh mesh, int vertex )
	{
		if ( mesh.Bones is null ) return (new Color32( 0, 0, 0, 0 ), new Color32( 255, 0, 0, 0 ));
		int at = vertex * 4;
		byte Weight( int k ) => (byte)Math.Clamp( (int)MathF.Round( mesh.Weights[at + k] * 255 ), 0, 255 );
		byte b = Weight( 1 ), c = Weight( 2 ), d = Weight( 3 );
		return (new Color32( (byte)mesh.Bones[at], (byte)mesh.Bones[at + 1], (byte)mesh.Bones[at + 2], (byte)mesh.Bones[at + 3] ),
			new Color32( (byte)Math.Max( 0, 255 - b - c - d ), b, c, d ));
	}

	// ---- Physics

	/// <summary>
	/// Collision from the surface that is drawn: it is cut into a few boxes each way and every box's share gets a convex hull,
	/// so rooms stay hollow and tables have legs. Bullets hit the exact surface.
	/// </summary>
	static void AddPhysics( ModelBuilder builder, DecimaModel model )
	{
		var solid = model.Meshes.Where( m => !m.Hidden && m.Material is not { Decal: true } ).ToList();
		if ( solid.Count == 0 ) return;
		var bounds = BBox.FromPoints( solid.SelectMany( m => m.Positions ).Select( ToEngine ) );
		var size = bounds.Size;
		float longest = MathF.Max( size.x, MathF.Max( size.y, size.z ) );
		// Pieces of half a metre on a person, never more than eight a side
		float cell = MathF.Max( longest / 8, 20 );

		var hulls = new Dictionary<(int, int, int), Vector3[]>();
		var points = new List<Vector3>();
		var triangles = new List<int>();
		foreach ( var mesh in solid )
		{
			int first = points.Count;
			foreach ( var position in mesh.Positions ) points.Add( ToEngine( position ) );
			for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
			{
				var (a, b, c) = (points[first + mesh.Indices[i]], points[first + mesh.Indices[i + 1]], points[first + mesh.Indices[i + 2]]);
				triangles.Add( first + mesh.Indices[i] );
				triangles.Add( first + mesh.Indices[i + 1] );
				triangles.Add( first + mesh.Indices[i + 2] );
				var middle = ( ( a + b + c ) / 3 - bounds.Mins ) / cell;
				var key = ((int)middle.x, (int)middle.y, (int)middle.z);
				if ( !hulls.TryGetValue( key, out var hull ) )
				{
					hulls[key] = hull = new Vector3[Ways.Length];
					Array.Fill( hull, a );
				}
				Stretch( hull, a );
				Stretch( hull, b );
				Stretch( hull, c );
			}
		}

		float volume = 0;
		foreach ( var hull in hulls.Values )
		{
			// Pushed out a little every way, so even a flat piece has some thickness
			var corners = new List<Vector3>( hull.Length );
			for ( int i = 0; i < hull.Length; i++ ) corners.Add( hull[i] + Ways[i] * 0.25f );
			builder.AddCollisionHull( corners );
			var box = BBox.FromPoints( corners ).Size / Scale;
			volume += box.x * box.y * box.z;
		}
		// Mostly hollow things: about a fifth of water's weight
		builder.WithMass( Math.Clamp( volume * 200, 1, 20000 ) );
		if ( model.Bones.Count > 40 ) builder.WithSurface( "flesh" );
		builder.AddTraceMesh( points, triangles );
	}

	/// <summary>The sides, edges and corners of a cube: the ways a hull is stretched.</summary>
	static readonly Vector3[] Ways = MakeWays();

	static Vector3[] MakeWays()
	{
		var result = new List<Vector3>();
		for ( int x = -1; x <= 1; x++ )
			for ( int y = -1; y <= 1; y++ )
				for ( int z = -1; z <= 1; z++ )
					if ( x != 0 || y != 0 || z != 0 ) result.Add( new Vector3( x, y, z ) );
		return result.ToArray();
	}

	static void Stretch( Vector3[] hull, Vector3 point )
	{
		for ( int i = 0; i < hull.Length; i++ )
			if ( Vector3.Dot( point, Ways[i] ) > Vector3.Dot( hull[i], Ways[i] ) ) hull[i] = point;
	}

	/// <summary>
	/// Jointed bodies on the main bones, so the model can spawn as a ragdoll. Bullets still hit the drawn surface.
	/// </summary>
	static void AddRagdoll( ModelBuilder builder, DecimaModel model, DecimaRagdoll ragdoll )
	{
		var surface = Surface.FindByName( "flesh" );
		foreach ( var body in ragdoll.Bodies )
		{
			var bone = model.Bones[body.Bone];
			System.Numerics.Matrix4x4.Decompose( bone.World, out _, out var turn, out var at );
			var bind = new Transform( ToEngine( at ), new Rotation( turn.X, turn.Y, turn.Z, turn.W ) );
			var physics = builder.AddBody( body.Mass, surface, bone.Name ).SetBindPose( bind );
			var a = bind.PointToLocal( ToEngine( at + body.A ) );
			var b = bind.PointToLocal( ToEngine( at + body.B ) );
			float radius = body.Radius * Scale;
			if ( a.Distance( b ) < 0.01f ) physics.AddSphere( new Sphere( a, radius ) );
			else physics.AddCapsule( new Capsule( a, b, radius ) );
		}

		for ( int i = 0; i < ragdoll.Bodies.Count; i++ )
		{
			var body = ragdoll.Bodies[i];
			if ( body.Parent < 0 ) continue;
			var childBone = model.Bones[body.Bone];
			var parentBone = model.Bones[ragdoll.Bodies[body.Parent].Bone];
			System.Numerics.Matrix4x4.Decompose( childBone.World, out _, out var childTurn, out var childAt );
			System.Numerics.Matrix4x4.Decompose( parentBone.World, out _, out var parentTurn, out var parentAt );
			var child = new Transform( ToEngine( childAt ), new Rotation( childTurn.X, childTurn.Y, childTurn.Z, childTurn.W ) );
			var parent = new Transform( ToEngine( parentAt ), new Rotation( parentTurn.X, parentTurn.Y, parentTurn.Z, parentTurn.W ) );
			// The joint sits at the child bone. Its frame is in each body's space, which follows the bone's rest turn.
			var world = new Transform( child.Position, JointRotation( ToEngine( body.JointAxis ) ) );
			builder.AddBallJoint( i, body.Parent, child.ToLocal( world ), parent.ToLocal( world ), false )
				.WithSwingLimit( body.Swing ).WithTwistLimit( body.TwistMin, body.TwistMax );
		}

		var points = new List<Vector3>();
		var triangles = new List<int>();
		foreach ( var mesh in model.Meshes )
		{
			if ( mesh.Hidden || mesh.Material is { Decal: true } ) continue;
			int first = points.Count;
			foreach ( var position in mesh.Positions ) points.Add( ToEngine( position ) );
			for ( int i = 0; i < mesh.Indices.Length; i++ ) triangles.Add( first + mesh.Indices[i] );
		}
		if ( points.Count > 0 ) builder.AddTraceMesh( points, triangles );
		builder.WithSurface( "flesh" );
		if ( ragdoll.TotalMass > 0 ) builder.WithMass( ragdoll.TotalMass );
	}

	static Rotation JointRotation( Vector3 axis )
	{
		if ( axis.LengthSquared < 1e-8f ) return Rotation.Identity;
		axis = axis.Normal;
		float along = Vector3.Dot( Vector3.Up, axis );
		if ( along > 0.9999f ) return Rotation.Identity;
		if ( along < -0.9999f ) return Rotation.FromAxis( Vector3.Forward, 180f );
		var rotation = Rotation.FromToRotation( Vector3.Up, axis );
		bool finite = float.IsFinite( rotation.x ) && float.IsFinite( rotation.y ) && float.IsFinite( rotation.z ) && float.IsFinite( rotation.w );
		return finite ? rotation.Normal : Rotation.Identity;
	}

	static Vector3 ToEngine( System.Numerics.Vector3 v ) => new( v.X * Scale, v.Y * Scale, v.Z * Scale );
}

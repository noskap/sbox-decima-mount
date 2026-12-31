using DecimaEngine.Formats;
using DecimaEngine.Mounts;

namespace DecimaEngine.Resource;

/// <summary>Turns a model already read from the game into an s&amp;box model.</summary>
static class ModelMaker
{
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.TexCoord( 1 )] public Vector2 Uv2;
	}

	public static Model Create( DecimaMount host, DecimaModel model, string name )
	{
		var builder = Model.Builder.WithName( name );
		if ( model.Meshes.Count == 0 ) return builder.Create();
		var problems = new List<string>( model.Problems );
		var bounds = BBox.FromPoints( model.Meshes.SelectMany( m => m.Positions ).Select( p => new Vector3( p.X, p.Y, p.Z ) * DecimaWorld.Scale ) );
		var points = new List<Vector3>();
		var triangles = new List<int>();
		foreach ( var mesh in model.Meshes )
		{
			if ( mesh.Hidden || mesh.Material is { Drawn: false } ) continue;
			var made = new Mesh( host.GetMaterial( mesh.Material, problems ) );
			var vertices = new Vertex[mesh.Positions.Length];
			int first = points.Count;
			for ( int i = 0; i < vertices.Length; i++ )
			{
				var n = mesh.Normals[i];
				var t = mesh.Tangents[i];
				vertices[i] = new Vertex
				{
					Position = new Vector3( mesh.Positions[i].X, mesh.Positions[i].Y, mesh.Positions[i].Z ) * DecimaWorld.Scale,
					Normal = new Vector3( n.X, n.Y, n.Z ),
					Tangent = new Vector4( t.X, t.Y, t.Z, t.W ),
					Uv = new Vector2( mesh.Uv[i].X, mesh.Uv[i].Y ),
					Uv2 = new Vector2( mesh.Uv2[i].X, mesh.Uv2[i].Y ),
				};
				points.Add( vertices[i].Position );
			}
			for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
			{
				triangles.Add( first + mesh.Indices[i] );
				triangles.Add( first + mesh.Indices[i + 1] );
				triangles.Add( first + mesh.Indices[i + 2] );
			}
			made.CreateVertexBuffer<Vertex>( vertices.Length, vertices );
			made.CreateIndexBuffer( mesh.Indices.Length, mesh.Indices.ToList() );
			made.Bounds = bounds;
			builder.AddMesh( made );
		}
		if ( triangles.Count > 0 ) builder.AddCollisionMesh( points, triangles );
		return builder.Create();
	}
}

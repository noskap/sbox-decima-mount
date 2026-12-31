using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using DecimaEngine.Formats;

/// <summary>Draws a model to a picture without s&box, to see that its geometry, skin and textures are right.</summary>
static class Render
{
	static readonly bool Mirror = Environment.GetEnvironmentVariable( "MIRROR" ) == "1";
	public static void Model( IDecimaFiles files, DecimaModel model, string output, int size = 700, float yaw = 35, float pitch = 15, bool hidden = false, Vector4? close = null )
	{
		string folder = Path.Combine( Path.GetTempPath(), "decima_probe" );
		Directory.CreateDirectory( folder );
		var pictures = new Dictionary<string, (int W, int H, byte[] Pixels)>();
		var meshes = model.Meshes.Where( m => ( hidden || !m.Hidden ) && m.Material is not { Blended: true } ).ToList();
		var wanted = meshes.Select( m => m.Material ).Where( m => m is not null ).SelectMany( m => new[] { m[TextureRole.Color], m.Cutout ? m[TextureRole.Alpha] : null, m[TextureRole.Normal], m.Strands, m.Mask } ).Where( u => u is not null ).DistinctBy( u => u.Key ).ToList();
		var list = new List<string>();
		foreach ( var use in wanted )
		{
			string file = Path.Combine( folder, use.Key + ".dds" );
			if ( !File.Exists( file ) && Dds.From( use.Data, files.Read, 1024 ) is { } dds ) File.WriteAllBytes( file, dds );
			if ( File.Exists( file ) && !File.Exists( file + ".raw" ) ) list.Add( file );
		}
		if ( list.Count > 0 )
		{
			string script = Path.Combine( folder, "decode.py" );
			File.WriteAllText( script, "import sys\nfrom PIL import Image\nfor f in open(sys.argv[1]).read().split('\\n'):\n    try:\n        i=Image.open(f).convert('RGBA'); open(f+'.raw','wb').write(i.width.to_bytes(4,'little')+i.height.to_bytes(4,'little')+i.tobytes())\n    except Exception as e: print(f,e)\n" );
			File.WriteAllText( script + ".txt", string.Join( "\n", list ) );
			System.Diagnostics.Process.Start( new System.Diagnostics.ProcessStartInfo( "python", $"\"{script}\" \"{script}.txt\"" ) { UseShellExecute = false } ).WaitForExit();
		}
		foreach ( var use in wanted )
			if ( Path.Combine( folder, use.Key + ".dds.raw" ) is var raw && File.Exists( raw ) && File.ReadAllBytes( raw ) is var bytes )
				pictures[use.Key] = (BitConverter.ToInt32( bytes, 0 ), BitConverter.ToInt32( bytes, 4 ), bytes[8..]);

		var view = Matrix4x4.CreateRotationZ( -yaw * MathF.PI / 180 ) * Matrix4x4.CreateRotationY( pitch * MathF.PI / 180 );
		Vector3 min = new( 1e9f ), max = new( -1e9f );
		var points = meshes.Select( m => m.Positions.Select( p => Vector3.Transform( p, view ) ).ToArray() ).ToList();
		foreach ( var set in points ) foreach ( var p in set ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
		float scale = ( size - 20 ) / MathF.Max( max.Y - min.Y, max.Z - min.Z );
		var middle = ( min + max ) / 2;
		if ( close is { } c0 ) { middle = min + ( max - min ) * new Vector3( 0.5f, c0.X, c0.Y ); scale *= c0.Z; }
		var depth = new float[size * size];
		Array.Fill( depth, -1e9f );
		var image = new byte[size * size * 3];
		Array.Fill( image, (byte)70 );
		var light = Vector3.Normalize( new Vector3( 0.7f, 0.45f, 0.6f ) );
		for ( int m = 0; m < meshes.Count; m++ )
		{
			var mesh = meshes[m];
			(int W, int H, byte[] Pixels) Picture( TextureUse use ) => use is not null && pictures.TryGetValue( use.Key, out var p ) ? p : default;
			var color = Picture( mesh.Material?[TextureRole.Color] );
			var strands = Picture( mesh.Material?.Strands );
			var normal = Picture( mesh.Material?[TextureRole.Normal] );
			var alpha = mesh.Material is { Cutout: true } ? Picture( mesh.Material[TextureRole.Alpha] ) : default;
			int grey = mesh.Material?[TextureRole.Color]?.Channel ?? -1;
			int channel = Math.Max( 0, mesh.Material?[TextureRole.Alpha]?.Channel ?? 0 );
			var flat = points[m].Select( p => new Vector3( size / 2f + ( p.Y - middle.Y ) * scale, size / 2f - ( p.Z - middle.Z ) * scale, p.X ) ).ToArray();
			for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
			{
				int ia = mesh.Indices[i], ib = mesh.Indices[i + 1], ic = mesh.Indices[i + 2];
				var (a, b, c) = (flat[ia], flat[ib], flat[ic]);
				float area = ( b.X - a.X ) * ( c.Y - a.Y ) - ( b.Y - a.Y ) * ( c.X - a.X );
				if ( MathF.Abs( area ) < 1e-6f ) continue;
				if ( area > 0 && mesh.Material is not { TwoSided: true } ) continue; // seen from behind
				int x0 = Math.Max( 0, (int)MathF.Min( a.X, MathF.Min( b.X, c.X ) ) ), x1 = Math.Min( size - 1, (int)MathF.Max( a.X, MathF.Max( b.X, c.X ) ) + 1 );
				int y0 = Math.Max( 0, (int)MathF.Min( a.Y, MathF.Min( b.Y, c.Y ) ) ), y1 = Math.Min( size - 1, (int)MathF.Max( a.Y, MathF.Max( b.Y, c.Y ) ) + 1 );
				for ( int y = y0; y <= y1; y++ )
					for ( int x = x0; x <= x1; x++ )
					{
						float px = x + 0.5f, py = y + 0.5f;
						float u = ( ( b.X - px ) * ( c.Y - py ) - ( b.Y - py ) * ( c.X - px ) ) / area, v = ( ( c.X - px ) * ( a.Y - py ) - ( c.Y - py ) * ( a.X - px ) ) / area, w = 1 - u - v;
						if ( u < 0 || v < 0 || w < 0 ) continue;
						float z = a.Z * u + b.Z * v + c.Z * w;
						if ( z <= depth[y * size + x] ) continue;
						var uv = mesh.Uv[ia] * u + mesh.Uv[ib] * v + mesh.Uv[ic] * w;
						var second = mesh.Uv2[ia] * u + mesh.Uv2[ib] * v + mesh.Uv2[ic] * w;
						int Texel2( (int W, int H, byte[] Pixels) p ) => ( (int)( ( second.Y - MathF.Floor( second.Y ) ) * p.H ) % p.H * p.W + (int)( ( second.X - MathF.Floor( second.X ) ) * p.W ) % p.W ) * 4;
						if ( Mirror ) uv = new Vector2( 1 - MathF.Abs( 1 - ( uv.X - 2 * MathF.Floor( uv.X / 2 ) ) ), 1 - MathF.Abs( 1 - ( uv.Y - 2 * MathF.Floor( uv.Y / 2 ) ) ) );
						int Texel( (int W, int H, byte[] Pixels) p ) => ( (int)( ( uv.Y - MathF.Floor( uv.Y ) ) * p.H ) % p.H * p.W + (int)( ( uv.X - MathF.Floor( uv.X ) ) * p.W ) % p.W ) * 4;
						if ( alpha.Pixels is not null && alpha.Pixels[Texel( alpha ) + channel] < 100 ) continue;
						depth[y * size + x] = z;
						var n = mesh.Normals[ia] * u + mesh.Normals[ib] * v + mesh.Normals[ic] * w;
						if ( normal.Pixels is not null )
						{
							int at = Texel( normal );
							var t = mesh.Tangents[ia] * u + mesh.Tangents[ib] * v + mesh.Tangents[ic] * w;
							var along = new Vector3( t.X, t.Y, t.Z );
							var across = Vector3.Cross( n, along ) * ( mesh.Tangents[ia].W );
							float nx = normal.Pixels[at] / 127.5f - 1, ny = normal.Pixels[at + 1] / 127.5f - 1;
							n = along * nx + across * ny + n * MathF.Sqrt( MathF.Max( 0, 1 - nx * nx - ny * ny ) );
						}
						n = Vector3.TransformNormal( Vector3.Normalize( n ), view );
						if ( area > 0 ) n = -n;
						float lit = 0.35f + 0.75f * MathF.Max( 0, Vector3.Dot( n, light ) );
						var mask = Picture( mesh.Material?.Mask );
						float masked = mask.Pixels is null ? 0 : Math.Max( mask.Pixels[Texel( mask )], mask.Pixels[Texel( mask ) + 1] ) / 255f;
						var swatch = mesh.Material?.Palette?.Data?.Data;
						var tint = swatch is { Length: >= 3 } ? new Vector3( swatch[0], swatch[1], swatch[2] ) / 255f / 0.6f : Vector3.One;
						for ( int k = 0; k < 3; k++ )
						{
							float value = color.Pixels is null ? 170 : strands.Pixels is not null ? color.Pixels[Texel2( color ) + k] * ( 0.5f + strands.Pixels[Texel( strands ) + mesh.Material.Strands.Channel] / 255f ) : color.Pixels[Texel( color ) + ( grey >= 0 ? grey : k )];
							value *= 1 + ( tint[k] - 1 ) * masked;
							image[( y * size + x ) * 3 + k] = (byte)Math.Clamp( value * lit, 0, 255 );
						}
					}
			}
		}
		string ppm = output + ".ppm";
		using ( var file = File.Create( ppm ) ) { file.Write( System.Text.Encoding.ASCII.GetBytes( $"P6 {size} {size} 255\n" ) ); file.Write( image ); }
	}
}
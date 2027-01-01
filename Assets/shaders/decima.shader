// Decima (Death Stranding) surfaces, drawn with the engine's standard lighting and the game's own reflected colours.
// The game's textures are used as they are stored. It packs several greyscale pictures into one texture's channels, in
// whatever order suits, so every such input comes with a mask that picks its channel ("OcclusionChannel" and so on):
//   Color        base colour (sRGB). Metal is black here: what it shows is all reflection
//   Normal       tangent-space normal, x in red and y in green; green grows towards the top of the picture, while the
//                mesh's second tangent runs down it, hence NormalGreen = -1
//   Reflectance  the colour reflected head on, stored with a gamma like a colour (0.216 is the 4% of most things). A mask
//                picks a channel for grey ones; ColoredReflectance takes all three
//   Strands      hair: a grey picture of the strands on the first uv set, while Color colours whole strands on the second
import sbox.surface.v1;

[StreamWhen( Stream.SecondaryUv, SecondaryUv )]
public struct Decima : ISurface
{
	[Feature, AlphaTest] bool AlphaTest;
	[Feature, Blend( BlendMode.Alpha )] bool Translucent;
	[Feature, TwoSided] bool RenderBackfaces;
	[Feature] bool SecondaryUv;
	[Feature] bool Water;

	[Srgb, TextureAttribute( "RepresentativeTexture" )] Texture2D Color;
	Texture2D Normal;
	Texture2D Alpha;
	Texture2D Occlusion;
	Texture2D Roughness;
	Texture2D Reflectance;
	Texture2D Strands;
	Texture2D Mask;
	[Srgb] Texture2D Glow;

	float4 AlphaChannel = float4( 1, 0, 0, 0 );
	float4 OcclusionChannel = float4( 1, 0, 0, 0 );
	float4 RoughnessChannel = float4( 1, 0, 0, 0 );
	float4 ReflectanceChannel = float4( 1, 0, 0, 0 );
	float4 StrandsChannel = float4( 1, 0, 0, 0 );
	bool ColoredReflectance;
	float GlowScale = 0;
	float NormalGreen = -1;
	float AlphaTestReference = 0.5;
	float3 Tint = float3( 1, 1, 1 );

	float3 Reflected( SurfaceInput i )
	{
		float4 stored = i.Sample( Reflectance, i.Uv );
		float3 value = ColoredReflectance ? stored.rgb : dot( stored, ReflectanceChannel ).xxx;
		return pow( saturate( value ), 2.2 );
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float3 albedo = i.Sample( Color, SecondaryUv ? i.Uv2 : i.Uv ).rgb;
		if ( SecondaryUv ) albedo *= 0.5 + dot( i.Sample( Strands, i.Uv ), StrandsChannel );
		// Suit panels the game recolours: the mask's red and green mark them
		float masked = max( i.Sample( Mask, i.Uv ).r, i.Sample( Mask, i.Uv ).g );
		albedo *= lerp( float3( 1, 1, 1 ), Tint / 0.6, masked );

		// Water meshes have no texture coordinates: the game lays the ripples out from the world
		float2 uv = Water ? i.Position.xy * 0.004 + float2( i.Time * 0.012, i.Time * 0.007 ) : i.Uv;
		float3 normal = ComputeNormalFromRGTexture( i.Sample( Normal, uv ).rg );
		normal.y *= NormalGreen;
		o.Normal = i.ToWorld( normal );

		o.Albedo = albedo * i.VertexTint.rgb;
		o.Opacity = i.VertexTint.a * ( AlphaTest || Translucent ? dot( i.Sample( Alpha, i.Uv ), AlphaChannel ) : 1 );
		o.AlphaTestReference = AlphaTestReference;
		o.Roughness = max( 0.04, dot( i.Sample( Roughness, i.Uv ), RoughnessChannel ) );
		o.AmbientOcclusion = dot( i.Sample( Occlusion, i.Uv ), OcclusionChannel );
		o.Metalness = 0;
		o.Emission = i.Sample( Glow, i.Uv ).rgb * GlowScale;
	}

	// The standard lighting, with the game's reflected colour instead of the one it works out from albedo and metalness
	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		o = lighting.ApplyDecals( o );
		SurfaceLight light = lighting.LightMaterialWithSpecular( o, Reflected( i ) );
		float3 color = light.Color( o );
		return float4( lighting.VolumetricFog( lighting.FogEnabled() ? lighting.Fog( color ) : color ), o.Opacity );
	}
}

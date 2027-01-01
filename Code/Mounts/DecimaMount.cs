using DecimaEngine.Formats;

namespace DecimaEngine.Mounts;

/// <summary>What the games' mounts share: their files, and the materials and textures made so far.</summary>
public abstract class DecimaMount : BaseGameMount
{
	const string Shader = "shaders/decima.shader";

	/// <summary>Larger mips than this aren't loaded.</summary>
	internal const int MaxTextureSize = 2048;

	internal abstract IDecimaFiles Files { get; }
	internal abstract string LogName { get; }

	readonly object gate = new();
	readonly Dictionary<string, Texture> textures = new();
	readonly Dictionary<string, Material> materials = new();
	int made;

	/// <summary>The object a registered model is made from, read when it is loaded.</summary>
	internal abstract DecimaObject FindRoot( string source );

	protected void ForgetResources()
	{
		lock ( gate )
		{
			textures.Clear();
			materials.Clear();
		}
	}

	static readonly DecimaMaterial Bare = new() { Key = "none" };

	internal Material GetMaterial( DecimaMaterial surface, List<string> problems )
	{
		surface ??= Bare;
		lock ( gate ) if ( materials.TryGetValue( surface.Key, out var known ) ) return known;

		var material = Material.Create( $"decimaengine/{Ident}/material{System.Threading.Interlocked.Increment( ref made )}", Shader );
		material.SetFeature( "F_ALPHA_TEST", surface.Cutout ? 1 : 0 );
		material.SetFeature( "F_TRANSLUCENT", surface.Blended ? 1 : 0 );
		material.SetFeature( "F_RENDER_BACKFACES", surface.TwoSided ? 1 : 0 );
		material.SetFeature( "F_SECONDARY_UV", surface.Strands is not null ? 1 : 0 );
		material.SetFeature( "F_WATER", surface.Water ? 1 : 0 );

		var glow = surface[TextureRole.Glow];
		// What only glows is black underneath. Water has no colour picture: the game shades it from the sky and the depth
		material.Set( "g_tColor", Load( surface[TextureRole.Color], problems ) ?? ( surface.Water ? Flat( 22, 54, 64 ) : glow is null ? Flat( 170, 170, 170 ) : Flat( 0, 0, 0 ) ) );
		material.Set( "g_tNormal", Load( surface[TextureRole.Normal], problems ) ?? Flat( 128, 128, 255 ) );
		SetGrey( material, "Alpha", surface[TextureRole.Alpha], 255, problems );
		SetGrey( material, "Occlusion", surface[TextureRole.Occlusion], 255, problems );
		SetGrey( material, "Roughness", surface[TextureRole.Roughness], surface.Water ? (byte)28 : (byte)170, problems );
		SetGrey( material, "Reflectance", surface[TextureRole.Reflectance], surface.Water ? (byte)40 : (byte)55, problems );
		SetGrey( material, "Strands", surface.Strands, 128, problems );
		material.Set( "g_bColoredReflectance", surface[TextureRole.Reflectance] is { Channel: < 0 } );
		material.Set( "g_tGlow", Load( glow, problems ) ?? Flat( 0, 0, 0 ) );
		material.Set( "g_flGlowScale", glow is null ? 0f : surface.GlowScale );
		material.Set( "g_flNormalGreen", -1f );
		material.Set( "g_flAlphaTestReference", 0.5f );
		// The game tints the pale suit texture from a palette. Row 0 is the default colour
		var tint = surface.Palette is not null && surface.Mask is not null ? PaletteTint( surface.Palette.Data ) : Vector3.One;
		material.Set( "g_tMask", Load( surface.Mask, problems ) ?? Flat( 0, 0, 0 ) );
		material.Set( "g_vTint", tint );
		lock ( gate ) return materials[surface.Key] = material;
	}

	/// <summary>Sets a greyscale input: its texture, and the channel of it to read.</summary>
	void SetGrey( Material material, string input, TextureUse use, byte otherwise, List<string> problems )
	{
		var texture = Load( use, problems );
		material.Set( "g_t" + input, texture ?? Flat( otherwise, otherwise, otherwise ) );
		int channel = texture is null ? 0 : Math.Max( 0, use.Channel );
		material.Set( $"g_v{input}Channel", new Vector4( channel == 0 ? 1 : 0, channel == 1 ? 1 : 0, channel == 2 ? 1 : 0, channel == 3 ? 1 : 0 ) );
	}

	Texture Load( TextureUse use, List<string> problems )
	{
		if ( use is null ) return null;
		lock ( gate ) if ( textures.TryGetValue( use.Key, out var known ) ) return known;
		Texture texture = null;
		try
		{
			var data = use.Data;
			// The games keep plain values as pictures of one pixel
			if ( data.Width == 1 && data.Height == 1 && data.Data is { Length: >= 4 } one && data.Format is PixelFormat.Rgba8 or PixelFormat.Rgba8Unorm )
				texture = Flat( one[0], one[1], one[2], one[3] );
			else if ( Dds.From( data, Files.Read, MaxTextureSize ) is { } dds )
				texture = Sandbox.Mounting.TextureLoader.FromDds( dds );
			else
				problems.Add( $"a texture of format {data.Format} is left out" );
		}
		catch ( Exception e )
		{
			problems.Add( $"a texture couldn't be read: {e.Message}" );
		}
		lock ( gate ) return textures[use.Key] = texture;
	}

	/// <summary>The first colour of the palette, as a multiplier. The palette's own pictures are plain RGBA.</summary>
	Vector3 PaletteTint( TextureData palette )
	{
		var data = palette.Data;
		if ( data is null || data.Length < 4 || palette.Format is not ( PixelFormat.Rgba8 or PixelFormat.Rgba8Unorm or PixelFormat.Bgra8 ) ) return Vector3.One;
		return palette.Format == PixelFormat.Bgra8
			? new Vector3( data[2], data[1], data[0] ) / 255f
			: new Vector3( data[0], data[1], data[2] ) / 255f;
	}

	Texture Flat( byte r, byte g, byte b, byte a = 255 )
	{
		string key = $"flat {r} {g} {b} {a}";
		lock ( gate )
		{
			if ( textures.TryGetValue( key, out var known ) ) return known;
			return textures[key] = Texture.Create( 1, 1 ).WithName( $"decimaengine/{Ident}/{key.Replace( ' ', '_' )}" ).WithData( new[] { new Color32( r, g, b, a ) } ).Finish();
		}
	}
}

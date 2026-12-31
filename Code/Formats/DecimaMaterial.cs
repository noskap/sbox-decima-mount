using System;
using System.Collections.Generic;
using System.Linq;

namespace DecimaEngine.Formats
{
	/// <summary>What a picture, or one channel of it, is for. The games' own numbers.</summary>
	public enum TextureRole { None, Color, Alpha, Normal, Reflectance, Occlusion, Roughness, Height, Mask, MaskAlpha, Glow, Diffusion, Translucency, Misc, Curvature, Luminance }

	/// <summary>A picture a material uses.</summary>
	public sealed class TextureUse
	{
		/// <summary>The same for every use of the same picture.</summary>
		public string Key;
		public TextureData Data;
		/// <summary>Which channel holds it, or -1 for a colour or direction taking several.</summary>
		public int Channel = -1;
	}

	/// <summary>
	/// How a surface is drawn, as far as its textures and render states say. The games' materials are compiled shaders with
	/// up to thirty textures, most of them shared effects (rain, dust, damage); this keeps the ones that are the surface's own.
	/// </summary>
	public sealed class DecimaMaterial
	{
		public string Name = "";
		/// <summary>False when it only casts shadows or the like.</summary>
		public bool Drawn = true;
		public bool Cutout, TwoSided, Blended, Glows;
		public readonly Dictionary<TextureRole, TextureUse> Textures = new Dictionary<TextureRole, TextureUse>();
		public string Key;

		public TextureUse this[TextureRole role] => Textures.TryGetValue( role, out var use ) ? use : null;

		/// <summary>The techniques that draw the surface itself, the best to read it from first.</summary>
		static readonly int[] Order = { 4, 5, 9, 13, 6, 7, 17, 18, 16, 0, 20, 21, 23, 1, 12, 10, 11 };

		public static DecimaMaterial Read( IDecimaFiles files, DecimaObject group )
		{
			var result = new DecimaMaterial();
			var effect = files.Follow( group, group.Link( "RenderEffect" ) );
			if ( effect is null ) { result.Key = "none"; return result; }
			var sets = effect.List( "TechniqueSets" );
			var techniques = sets.Length > 0 ? ( (DecimaObject)sets[0] ).List( "RenderTechniques" ).Cast<DecimaObject>().ToList() : new List<DecimaObject>();
			var best = techniques.Where( t => Array.IndexOf( Order, Kind( t, files ) ) >= 0 ).OrderBy( t => Array.IndexOf( Order, Kind( t, files ) ) ).FirstOrDefault();
			if ( best is null ) { result.Drawn = techniques.Count == 0; result.Key = "none"; return result; }

			int kind = Kind( best, files );
			long state = best.Part( "RenderTechniqueState" )?.Int( "PackedData" ) ?? 0;
			result.TwoSided = ( state >> 10 & 3 ) == 0;
			result.Blended = kind is 17 or 18 or 20 or 21 or 23;
			result.Glows = kind == 5;
			bool tested = techniques.Any( t => Kind( t, files ) is 2 or 3 or 4 or 5 && ( t.Part( "RenderTechniqueState" ).Int( "PackedData" ) & 2 ) != 0 );

			var uses = new List<(TextureRole Role, TextureUse Use, int Score, int Place)>();
			string home = Folder( files.NameOf( group ) );
			foreach ( var technique in new[] { best }.Concat( techniques.Where( t => t != best && Kind( t, files ) is 2 or 3 ) ) )
				foreach ( DecimaObject binding in technique.List( "TextureBindings" ) )
				{
					var item = files.Follow( effect, binding.Link( "TextureResource" ) );
					if ( item is null ) continue;
					var role = (TextureRole)( binding.Int( "PackedData" ) >> 2 & 15 );
					string name = files.NameOf( item );
					int score = Score( name, home );
					if ( item.Type.Name == "TextureSet" )
					{
						foreach ( var (own, use) in Set( files, item, name ) )
							if ( own == role ) uses.Add( (own, use, score, uses.Count) );
					}
					else if ( item.Extra is TextureData data )
					{
						if ( role == TextureRole.None ) role = Guess( name );
						if ( role != TextureRole.None ) uses.Add( (role, new TextureUse { Key = item.Id.ToString(), Data = data, Channel = Single( role ) ? 0 : -1 }, score - 1, uses.Count) );
					}
					else if ( item.Extra is TextureData[] { Length: > 0 } list && role != TextureRole.None )
						uses.Add( (role, new TextureUse { Key = item.Id + "0", Data = list[0], Channel = Single( role ) ? 0 : -1 }, score - 2, uses.Count) );
				}

			foreach ( var use in uses.Where( u => u.Score > -50 && u.Use.Data.Kind == 0 ).OrderByDescending( u => u.Score ).ThenBy( u => u.Place ) )
				result.Textures.TryAdd( use.Role, use.Use );
			result.Cutout = tested && !result.Blended && result[TextureRole.Alpha] is not null;
			result.Name = result[TextureRole.Color]?.Key ?? "";
			result.Key = string.Join( ";", result.Textures.OrderBy( t => t.Key ).Select( t => $"{(int)t.Key}:{t.Value.Key}:{t.Value.Channel}" ) )
				+ $";{( result.Cutout ? "c" : "" )}{( result.TwoSided ? "t" : "" )}{( result.Blended ? "b" : "" )}{( result.Glows ? "g" : "" )}";
			return result;
		}

		static int Kind( DecimaObject technique, IDecimaFiles files ) => files.Second ? Second( technique ) : (int)technique.Int( "TechniqueType", -1 );

		/// <summary>The second game packs the technique's kind away with its flags.</summary>
		static int Second( DecimaObject technique ) => (int)( technique.Int( "PackedData" ) & 63 );

		static bool Single( TextureRole role ) => role is not ( TextureRole.Color or TextureRole.Normal or TextureRole.Glow or TextureRole.Mask or TextureRole.Reflectance );

		/// <summary>The pictures of a texture set by what each is for.</summary>
		public static IEnumerable<(TextureRole Role, TextureUse Use)> Set( IDecimaFiles files, DecimaObject set, string name )
		{
			int place = 0;
			foreach ( DecimaObject entry in set.List( "Entries" ) )
			{
				place++;
				var picture = files.Follow( set, entry.Link( "Texture" ) );
				if ( picture?.Extra is not TextureData data ) continue;
				uint packing = (uint)entry.Int( "PackingInfo" );
				for ( int channel = 0; channel < 4; channel++ )
				{
					int code = (byte)( packing >> channel * 8 );
					if ( code is 0x80 or 0 ) continue;
					var role = (TextureRole)( code & 15 );
					if ( code >> 4 == 8 ) yield return (role, new TextureUse { Key = set.Id + "_" + place, Data = data, Channel = channel }); // grey, in one channel
					else if ( code >> 4 == 0 ) yield return (role, new TextureUse { Key = set.Id + "_" + place, Data = data, Channel = Single( role ) ? channel : -1 });
				}
			}
		}

		static string Folder( string path )
		{
			int at = path.IndexOf( "/core/" );
			if ( at < 0 ) at = path.IndexOf( "/components/" );
			if ( at < 0 ) at = path.IndexOf( "/base/" );
			return at < 0 ? path.Substring( 0, Math.Max( 0, path.LastIndexOf( '/' ) ) ) : path.Substring( 0, at );
		}

		/// <summary>How likely a picture is the surface's own rather than an effect every surface shares.</summary>
		static int Score( string name, string home )
		{
			if ( name.StartsWith( "shaders/" ) || name.StartsWith( "system/" ) || name.Contains( "/detail_textures/" ) || name.Contains( "damege" ) || name.Contains( "noise" ) || name.Contains( "dmgmask" ) ) return -100;
			int score = 0;
			if ( home.Length > 0 && name.StartsWith( home + "/" ) ) score += 20;
			if ( name.Contains( "decal" ) ) score -= 10;
			if ( name.Contains( "/common" ) ) score -= 5;
			return score;
		}

		static TextureRole Guess( string name )
		{
			name = name.Substring( name.LastIndexOf( '/' ) + 1 );
			if ( name.EndsWith( "_clr" ) || name.EndsWith( "_col" ) || name.EndsWith( "_color" ) || name.EndsWith( "_alb" ) || name.EndsWith( "_dif" ) ) return TextureRole.Color;
			if ( name.EndsWith( "_nml" ) || name.EndsWith( "_nrm" ) || name.EndsWith( "_normal" ) ) return TextureRole.Normal;
			if ( name.EndsWith( "_rgh" ) || name.EndsWith( "_rough" ) || name.EndsWith( "_rgn" ) ) return TextureRole.Roughness;
			if ( name.EndsWith( "_alp" ) || name.EndsWith( "_alpha" ) || name.EndsWith( "_opc" ) ) return TextureRole.Alpha;
			return TextureRole.None;
		}
	}
}
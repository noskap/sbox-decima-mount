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
		/// <summary>The path of the texture set it is painted with, in the second game.</summary>
		public string SetName = "";
		/// <summary>False when it only casts shadows or the like.</summary>
		public bool Drawn = true;
		public bool Cutout, TwoSided, Blended, Glows, Water;
		/// <summary>How brightly the glow picture is added. The game stores this; 2 is only the fallback.</summary>
		public float GlowScale = 2f;
		/// <summary>Lies on another surface: blended over it, and drawn a hair above it.</summary>
		public bool Decal;
		public readonly Dictionary<TextureRole, TextureUse> Textures = new Dictionary<TextureRole, TextureUse>();
		public string Key;
		/// <summary>Hair: a grey picture of the strands on the first texture coordinates, its colours on the second.</summary>
		public TextureUse Strands;
		/// <summary>The suit's colour mask, and the palette the game tints it from. Null when it isn't recoloured.</summary>
		public TextureUse Mask, Palette;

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
			result.TwoSided = ( state >> ( files.Second ? 6 : 10 ) & 3 ) == 0;
			result.Blended = kind is 17 or 18 or 20 or 21 or 23;
			result.Glows = kind == 5;
			bool tested = techniques.Any( t => Kind( t, files ) is 2 or 3 or 4 or 5 && ( t.Part( "RenderTechniqueState" ).Int( "PackedData" ) & 2 ) != 0 );

			var depth = new HashSet<string>(); // pictures the depth pass cuts the surface out with
			var uses = new List<(TextureRole Role, TextureUse Use, int Score, int Place)>();
			string home = files.Second ? Home( files, effect, best ) : Folder( files.NameOf( group ) );
			DecimaObject painted = null, tint = null;
			TextureUse waterNormal = null;
			// Water keeps its colour in the shader, and its meshes have no texture coordinates
			result.Water = group.Int( "MaterialType" ) is 64 or 68;
			foreach ( DecimaObject set in sets )
				foreach ( DecimaObject technique in ( (DecimaObject)set ).List( "RenderTechniques" ) )
				{
					if ( Kind( technique, files ) == 16 ) result.Water = true;
					foreach ( DecimaObject binding in technique.List( "TextureBindings" ) )
					{
						var item = files.Follow( effect, binding.Link( "TextureResource" ) );
						if ( item?.Extra is not TextureData data ) continue;
						string name = files.NameOf( item );
						if ( name.Contains( "fxt_wtrsrf" ) ) { result.Water = true; waterNormal = new TextureUse { Key = item.Id.ToString(), Data = data }; }
						else if ( result.Water && waterNormal is null && name.Contains( "worleynoise_nmt" ) )
							waterNormal = new TextureUse { Key = item.Id.ToString(), Data = data };
					}
				}
			foreach ( var technique in new[] { best }.Concat( techniques.Where( t => t != best && Kind( t, files ) is 2 or 3 ) ) )
			{
				foreach ( DecimaObject variable in technique.List( "VariableBindings" ) )
					if ( variable.Int( "VariableIDHash" ) == 0x1EC22FC5 )
						result.GlowScale = BitConverter.Int32BitsToSingle( (int)variable.Int( "VariableData0" ) );
				foreach ( DecimaObject binding in technique.List( "TextureBindings" ) )
				{
					var item = files.Follow( effect, binding.Link( "TextureResource" ) );
					if ( item is null ) continue;
					var role = (TextureRole)( binding.Int( "PackedData" ) >> 2 & 15 );
					string name = files.NameOf( item );
					if ( item.Extra is TextureData palette && name.Contains( "color_variation" ) )
						result.Palette = new TextureUse { Key = item.Id.ToString(), Data = palette };
					int score = Score( name, home );
					if ( files.Second && item.Type.Name == "TextureSet" && name.Length == 0 && item.List( "Entries" ).Length > 8 ) continue; // stands in for a set that isn't given
					if ( item.Type.Name == "TextureSet" )
					{
						if ( technique == best && painted is null && score >= 0 ) (painted, result.SetName) = (item, name);
						foreach ( var (own, use) in Set( files, item, name ) )
							{
								// The second game cuts with whatever set its depth pass has, and doesn't say it is for that
								bool cuts = files.Second && own == TextureRole.Alpha && Kind( technique, files ) is 2 or 3;
								if ( own != role && !cuts || cuts && score <= -50 ) continue;
								uses.Add( (own, use, own == role ? score : score - 1, uses.Count) );
								if ( own == TextureRole.Alpha && Kind( technique, files ) is 2 or 3 ) depth.Add( use.Key );
							}
					}
					else if ( item.Extra is TextureData data )
					{
						if ( files.Second && role == TextureRole.None && technique == best && tint is null && data.ColorSpace == 1 && data.Kind == 0 && data.Width >= 64 ) tint = item;
						if ( role == TextureRole.None ) role = Guess( name );
						if ( role != TextureRole.None ) uses.Add( (role, new TextureUse { Key = item.Id.ToString(), Data = data, Channel = Single( role ) ? 0 : -1 }, score - 1, uses.Count) );
					}
					else if ( item.Extra is TextureData[] { Length: > 0 } list && role != TextureRole.None )
						uses.Add( (role, new TextureUse { Key = item.Id + "0", Data = list[0], Channel = Single( role ) ? 0 : -1 }, score - 2, uses.Count) );
				}
			}

			foreach ( var use in uses.Where( u => u.Score > -50 && u.Use.Data.Kind == 0 ).OrderByDescending( u => u.Score ).ThenBy( u => u.Place ) )
				result.Textures.TryAdd( use.Role, use.Use );
			if ( files.Second ) tested = depth.Count > 0;
			// A set can hold the colour even when the drawing technique doesn't bind it as one. Ice does that.
			if ( !result.Textures.ContainsKey( TextureRole.Color ) && painted is not null )
				foreach ( var (own, use) in Set( files, painted, "" ) ) if ( own is TextureRole.Color ) { uses.Add( (own, use, 0, uses.Count) ); result.Textures.TryAdd( own, use ); }
			if ( files.Second && !result.Textures.ContainsKey( TextureRole.Color ) && tint is not null )
				result.Textures[TextureRole.Color] = new TextureUse { Key = tint.Id.ToString(), Data = (TextureData)tint.Extra };
			// A clear film: the wet of an eye, the glass over a lamp. Drawn solid it is a white shell
			if ( result.Blended && result[TextureRole.Color] is null && result[TextureRole.Alpha] is null && result[TextureRole.Glow] is null ) result.Drawn = false;
			if ( files.Second && result.Textures.Count == 0 && techniques.Any( t => Kind( t, files ) is 17 ) ) result.Drawn = false;
			if ( result.Palette is not null ) result.Mask = result[TextureRole.Mask];
			// What is cut out is cut by its own set's alpha: others are masks of frost, blood and holes
			var color = result[TextureRole.Color];
			if ( color is not null && uses.Where( u => u.Role == TextureRole.Alpha && SameSet( u.Use, color ) ).OrderByDescending( u => depth.Contains( u.Use.Key ) ).Select( u => u.Use ).FirstOrDefault() is { } own2 )
				result.Textures[TextureRole.Alpha] = own2;
			else if ( color is not null ) result.Textures.Remove( TextureRole.Alpha );
			result.Cutout = tested && !result.Blended && result[TextureRole.Alpha] is { } alpha && ( depth.Contains( alpha.Key ) || depth.Count == 0 );
			// No depth of its own: painted onto what is under it
			result.Decal = kind is 4 or 5 or 9 && !tested && result.Textures.ContainsKey( TextureRole.Alpha ) && !techniques.Any( t => Kind( t, files ) is 2 or 3 );
			result.Blended |= result.Decal;
			if ( color is { Channel: >= 0 } && uses.Where( u => u.Role == TextureRole.Color && u.Use.Channel < 0 && u.Score > -10 ).Select( u => u.Use ).FirstOrDefault() is { } colours )
			{
				result.Strands = color;
				result.Textures[TextureRole.Color] = colours;
			}
			if ( result.Water && waterNormal is not null ) result.Textures[TextureRole.Normal] = waterNormal;
			result.Name = result[TextureRole.Color]?.Key ?? "";
			result.Key = string.Join( ";", result.Textures.OrderBy( t => t.Key ).Select( t => $"{(int)t.Key}:{t.Value.Key}:{t.Value.Channel}" ) )
				+ $";{result.Strands?.Key};{result.Palette?.Key};{result.GlowScale}{( result.Cutout ? "c" : "" )}{( result.TwoSided ? "t" : "" )}{( result.Decal ? "d" : result.Blended ? "b" : "" )}{( result.Glows ? "g" : "" )}{( result.Water ? "w" : "" )}";
			return result;
		}

		static bool SameSet( TextureUse a, TextureUse b )
		{
			int cut = a.Key.LastIndexOf( '_' );
			return cut > 0 && b.Key.Length > cut && string.CompareOrdinal( a.Key, 0, b.Key, 0, cut + 1 ) == 0;
		}

		static int Kind( DecimaObject technique, IDecimaFiles files ) => files.Second ? Second( technique ) : (int)technique.Int( "TechniqueType", -1 );

		/// <summary>The second game packs the technique's kind away with its flags.</summary>
		static int Second( DecimaObject technique ) => ( technique.Int( "PackedData" ) & 63 ) - 1 is >= 0 and var kind && kind < kinds.Length ? kinds[kind] : -1;

		/// <summary>The first game's numbers for the second's kinds; -1 for those it doesn't have.</summary>
		static readonly int[] kinds = { 0, 1, 2, 3, -1, 4, 4, 5, 8, 7, 8, 10, 11, 9, 13, 14, -1, 15, -1, -1, -1, -1, -1, 16, 17, 18, 19, 20, 20, 17, 21, 23, 24, 25 };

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

		/// <summary>The second game's materials have no names: the folder most of their named sets come from will do.</summary>
		static string Home( IDecimaFiles files, DecimaObject effect, DecimaObject technique ) => technique.List( "TextureBindings" )
			.Select( b => files.Follow( effect, ( (DecimaObject)b ).Link( "TextureResource" ) ) ).Where( t => t is not null ).Select( files.NameOf ).Where( n => n.StartsWith( "ds/models/" ) )
			.Select( Folder ).GroupBy( n => n ).OrderByDescending( n => n.Count() ).FirstOrDefault()?.Key ?? "";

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
			if ( name.StartsWith( "shaders/" ) || name.StartsWith( "system/" ) || name.Contains( "/detail_textures/" ) || name.Contains( "/paint_textures/" ) || name.Contains( "damege" ) || name.Contains( "noise" ) || name.Contains( "dmgmask" ) ) return -100;
			int score = 0;
			if ( home.Length > 0 && name.StartsWith( home + "/" ) ) score += 20;
			string own = name.Substring( name.LastIndexOf( '/' ) + 1 );
			if ( own.Contains( "decal" ) ) score -= 10;
			if ( own.Contains( "mask" ) || own.Contains( "stencil" ) || own.Contains( "frost" ) || own.Contains( "wet" ) || own.Contains( "blood" ) ) score -= 30;
			if ( own.Contains( "wrinkle" ) || own.Contains( "aging" ) ) score -= 12;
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
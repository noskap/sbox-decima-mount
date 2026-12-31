using System;
using System.Collections.Generic;
using System.Linq;

namespace DecimaEngine.Formats
{
	// Named one by one: s&box has types of the same names that would win otherwise
	using Matrix4x4 = System.Numerics.Matrix4x4;
	using Quaternion = System.Numerics.Quaternion;
	using Vector2 = System.Numerics.Vector2;
	using Vector3 = System.Numerics.Vector3;
	using Vector4 = System.Numerics.Vector4;

	/// <summary>What models are built from: the same for both games.</summary>
	public interface IDecimaFiles
	{
		/// <summary>True for the second game, which lays out streamed meshes and draw flags its own way.</summary>
		bool Second { get; }
		/// <summary>The object a link of <paramref name="owner"/>'s leads to, or null.</summary>
		DecimaObject Follow( DecimaObject owner, Link link );
		byte[] Read( DataSource source );
		/// <summary>A name to tell textures apart by and to guess their use from.</summary>
		string NameOf( DecimaObject item );
	}

	public sealed class ModelBone
	{
		public string Name;
		public int Parent = -1;
		/// <summary>From the bone to the model, as the model stands.</summary>
		public Matrix4x4 World;
	}

	/// <summary>Triangles of one material. Metres, x forward, z up.</summary>
	public sealed class ModelMesh
	{
		public string Name;
		/// <summary>The game leaves it out until something asks for it.</summary>
		public bool Hidden;
		public Vector3[] Positions, Normals;
		public Vector4[] Tangents;
		public Vector2[] Uv, Uv2;
		/// <summary>Red in the lowest byte. Null when there are none.</summary>
		public uint[] Colors;
		/// <summary>Four to a vertex, the strongest first; null on a mesh that isn't skinned.</summary>
		public int[] Bones;
		public float[] Weights;
		public int[] Indices;
		public DecimaMaterial Material;
	}

	public sealed class DecimaModel
	{
		public readonly List<ModelMesh> Meshes = new List<ModelMesh>();
		public readonly List<ModelBone> Bones = new List<ModelBone>();
		public readonly List<string> Problems = new List<string>();
		public int Triangles => Meshes.Sum( m => m.Indices.Length / 3 );
	}

	/// <summary>
	/// Puts a model together from its root object: a mesh, its finest level of detail, several placed together, a prefab, or
	/// a person or thing assembled from parts on one skeleton ("ArtParts"). Every part is posed to that skeleton's rest pose,
	/// so the bones and the surface agree whatever pose each part was made in.
	/// </summary>
	public sealed class DecimaModelBuilder
	{
		readonly IDecimaFiles files;
		readonly DecimaModel model = new DecimaModel();
		readonly Dictionary<string, int> bones = new Dictionary<string, int>();
		readonly Dictionary<DecimaObject, DecimaMaterial> materials = new Dictionary<DecimaObject, DecimaMaterial>();
		/// <summary>Rest poses given for a skeleton by the parts on it, by the bone's name.</summary>
		readonly Dictionary<string, Matrix4x4> rest = new Dictionary<string, Matrix4x4>();
		int depth;

		/// <summary>Turns the game's forward (y) to x.</summary>
		static readonly Matrix4x4 Turn = new Matrix4x4( 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 );

		DecimaModelBuilder( IDecimaFiles files ) => this.files = files;

		public static DecimaModel Build( IDecimaFiles files, DecimaObject root )
		{
			var builder = new DecimaModelBuilder( files );
			builder.Add( root, Matrix4x4.Identity, false, "" );
			builder.Finish();
			return builder.model;
		}

		/// <summary>True for an object this can make a model of.</summary>
		public static bool Makes( string type ) => type is "StaticMeshResource" or "RegularSkinnedMeshResource" or "LodMeshResource" or "MultiMeshResource"
			or "PrefabResource" or "ArtPartsDataResource" or "ArtPartsModelResource" or "ModelPartResource" or "SkinnedModelResource";

		/// <summary>The object a file's model is made from, or null when it has none.</summary>
		public static DecimaObject Root( IEnumerable<DecimaObject> objects )
		{
			DecimaObject first = null;
			foreach ( var item in objects )
				if ( item.Type.Name == "ArtPartsDataResource" ) return item;
				else if ( first is null && Makes( item.Type.Name ) ) first = item;
			return first;
		}

		void Add( DecimaObject item, Matrix4x4 place, bool hidden, string name )
		{
			if ( item is null || depth > 24 ) return;
			depth++;
			try
			{
				switch ( item.Type.Name )
				{
					case "StaticMeshResource":
					case "RegularSkinnedMeshResource":
						try { AddMesh( item, place, hidden, name ); }
						catch ( Exception e ) // a wrong length or place in the data shows up as any of several
						{
							model.Problems.Add( $"{item}: {e.Message}" );
						}
						break;

					case "LodMeshResource":
					{
						var levels = item.List( files.Second ? "RuntimeMeshes" : "Meshes" );
						if ( levels.Length > 0 ) Add( files.Follow( item, ( (DecimaObject)levels[0] ).Link( "Mesh" ) ), place, hidden, name );
						break;
					}

					case "MultiMeshResource":
					{
						var meshes = item.List( "Meshes" );
						var places = item.List( "Transforms" );
						for ( int i = 0; i < meshes.Length; i++ )
							Add( files.Follow( item, meshes[i] as Link ), i < places.Length ? Placed( (DecimaObject)places[i] ) * place : place, hidden, name );
						break;
					}

					case "PrefabResource":
						Add( files.Follow( item, item.Link( "ObjectCollection" ) ), place, hidden, name );
						break;

					case "ObjectCollection":
						foreach ( var link in item.List( "Objects" ) ) Add( files.Follow( item, link as Link ), place, hidden, name );
						break;

					case "StaticMeshInstance":
						Add( files.Follow( item, item.Link( "Resource" ) ), Placed( item.Part( "Orientation" ) ) * place, hidden, name );
						break;

					case "PrefabInstance":
						Add( files.Follow( item, item.Link( "Prefab" ) ), Placed( item.Part( "Orientation" ) ) * place, hidden, name );
						break;

					case "ModelPartResource":
					case "ArtPartsSubModelResource":
						AddPart( item, place, hidden, name );
						break;

					case "ArtPartsSubModelWithChildrenResource":
						hidden |= item.Int( "IsHideDefault" ) != 0;
						Add( files.Follow( item, item.Link( "ArtPartsSubModelPartResource" ) ), place, hidden, name );
						foreach ( var link in item.List( "Children" ) ) Add( files.Follow( item, link as Link ), place, hidden, name );
						break;

					case "SkinnedModelResource":
						AddSkeleton( files.Follow( item, item.Link( "InitialRepresentationSkeleton" ) ?? item.Link( "Skeleton" ) ), item );
						Add( files.Follow( item, item.Link( "ArtPartsDataResource" ) ), place, hidden, name );
						if ( item.Link( "ArtPartsDataResource" ) is null )
							foreach ( var link in item.List( "ModelPartResources" ) ) Add( files.Follow( item, link as Link ), place, hidden, name );
						break;

					case "ArtPartsDataResource" when !files.Second:
						AddSkeleton( files.Follow( item, item.Link( "RepresentationSkeleton" ) ?? item.Link( "Skeleton" ) ), item );
						Add( files.Follow( item, item.Link( "RootModel" ) ), place, hidden, "body" );
						foreach ( var link in item.List( "SubModelPartResources" ) ) Add( files.Follow( item, link as Link ), place, hidden, "" );
						break;

					case "ArtPartsDataResource":
						Add( files.Follow( item, item.Link( "MainModelResource" ) ), place, hidden, "body" );
						foreach ( var link in item.List( "CoverModelResources" ) ) Add( files.Follow( item, link as Link ), place, hidden, "" );
						foreach ( var field in new[] { "FacialAModelResource", "HairAModelResource", "ClothAModelResource", "ClothBModelResource", "ClothCModelResource" } )
							Add( files.Follow( item, item.Link( field ) ), place, hidden, field.Substring( 0, field.Length - 14 ).ToLowerInvariant() );
						break;

					case "ArtPartsCoverModelSettingResource":
						Add( files.Follow( item, item.Link( "ModelResource" ) ), place, hidden, name );
						break;

					case "ArtPartsModelResource":
						AddSkeleton( files.Follow( item, item.Link( "RepresentationSkeleton" ) ?? item.Link( "Skeleton" ) ), item );
						foreach ( var link in item.List( "ExpandedModelPartResources" ) ) Add( files.Follow( item, link as Link ), place, hidden, name );
						break;
				}
			}
			finally { depth--; }
		}

		void AddPart( DecimaObject item, Matrix4x4 place, bool hidden, string name )
		{
			hidden |= item.Int( "IsHideDefault" ) != 0 || item.Int( "IsHideAndDisableDefault" ) != 0;
			if ( files.Follow( item, item.Link( "ExtraResource" ) ) is { } pose && pose.Has( "DefaultPoseRotations" ) )
				AddSkeleton( files.Follow( item, item.Link( "Skeleton" ) ), pose );
			var mesh = files.Follow( item, item.Link( "MeshResource" ) );
			if ( item.Part( "LocalOffsetMatrix" ) is { } offset && Matrix( offset ) is var local && local.M44 != 0 && local.GetDeterminant() > 1e-6f ) place = local * place;
			if ( item.String( "HelperNode" ) is { Length: > 0 } helper && bones.TryGetValue( helper, out int bone ) ) hangsOn = bone;
			int before = model.Meshes.Count;
			Add( mesh, place, hidden, mesh is null ? name : PartName( mesh, name ) );
			if ( files.Second && model.Meshes.Skip( before ).Select( m => SetPart( m.Material?.SetName ) ).FirstOrDefault( n => n.Length > 0 ) is { } called )
				for ( int i = before; i < model.Meshes.Count; i++ ) model.Meshes[i].Name = called;
			hangsOn = -1;
		}

		/// <summary>The bone a part that isn't skinned hangs on, or -1.</summary>
		int hangsOn = -1;

		string PartName( DecimaObject mesh, string otherwise )
		{
			string path = files.NameOf( mesh );
			path = path.Substring( path.LastIndexOf( '/' ) + 1 );
			if ( path.StartsWith( "mesh_" ) ) path = path.Substring( 5 );
			if ( path.EndsWith( "_lx" ) ) path = path.Substring( 0, path.Length - 3 );
			return path.Length > 0 ? path : otherwise;
		}

		/// <summary>The second game's parts have no names, but their textures do: "x/sam_glove_def_v00_clr.psd" makes "sam_glove".</summary>
		static string SetPart( string path )
		{
			if ( string.IsNullOrEmpty( path ) || !path.StartsWith( "ds/models/" ) ) return "";
			var words = path.Substring( path.LastIndexOf( '/' ) + 1 ).Split( '.' )[0].Split( '_' ).ToList();
			while ( words.Count > 1 && ( words[^1] is "clr" or "alpha" or "nmt" or "nml" or "def" or "main" || words[^1].Length > 1 && words[^1][0] == 'v' && char.IsDigit( words[^1][1] ) ) ) words.RemoveAt( words.Count - 1 );
			return string.Join( "_", words );
		}

		// ---- Bones

		/// <summary>Adds a skeleton's bones that aren't there yet, standing as the lists of turns and shifts in <paramref name="pose"/> say.</summary>
		void AddSkeleton( DecimaObject skeleton, DecimaObject pose )
		{
			if ( skeleton is null ) return;
			var joints = skeleton.List( "Joints" );
			var turns = pose.List( "DefaultPoseRotations" );
			var shifts = pose.List( "DefaultPoseTranslations" );
			var bind = skeleton.List( "BindPose" );
			var stands = files.Second ? EdgePose( skeleton["EdgeAnimSkeleton"] as byte[], joints.Length ) : null;
			if ( files.Second && stands is null ) return;
			var world = new Matrix4x4[joints.Length];
			var bone = new int[joints.Length];
			var first = Matrix4x4.Identity;
			for ( int i = 0; i < joints.Length; i++ )
			{
				var joint = (DecimaObject)joints[i];
				string name = joint.String( "Name" );
				int parent = (short)joint.Int( "ParentIndex" );
				if ( parent >= i ) parent = -1;
				bool loose = parent < 0 && i > 0; // moved by physics ("_PBD"): it stands in the part's space, which its first bone carries
				var local = Matrix4x4.Identity;
				if ( i < turns.Length ) local = Matrix4x4.CreateFromQuaternion( Quaternion.Normalize( Turned( (DecimaObject)turns[i] ) ) );
				if ( i < shifts.Length ) local.Translation = Vector( (DecimaObject)shifts[i] );
				if ( stands is not null ) local = stands[i];
				else if ( turns.Length == 0 && shifts.Length == 0 )
				{
					if ( i >= bind.Length ) return; // no pose given: the meshes bring theirs
					local = Joint( (DecimaObject)bind[i] );
				}
				if ( loose && Matrix4x4.Invert( first, out var back ) )
				{
					local *= back;
					parent = 0;
				}
				if ( i == 0 ) first = local;
				bone[i] = Known( name, parent < 0 ? null : world[parent], local.Translation, out string free, local );
				world[i] = bone[i] >= 0 ? model.Bones[bone[i]].World : parent >= 0 ? local * world[parent] : local;
				if ( bone[i] < 0 ) bone[i] = AddBone( free, parent < 0 ? -1 : bone[parent], world[i] );
			}
		}

		/// <summary>The second game keeps how a skeleton stands in the animation system's own copy of it ("EdgeAnim").</summary>
		static Matrix4x4[] EdgePose( byte[] data, int count )
		{
			if ( data is null || data.Length < 64 || BitConverter.ToUInt32( data, 0 ) != 0x45533036 || BitConverter.ToUInt16( data, 16 ) < count ) return null;
			int at = BitConverter.ToInt32( data, 24 ) + 24;
			if ( at < 0 || at + count * 48L > data.Length ) return null;
			var result = new Matrix4x4[count];
			for ( int i = 0; i < count; i++, at += 48 )
			{
				float F( int place ) => BitConverter.ToSingle( data, at + place * 4 );
				result[i] = Matrix4x4.CreateFromQuaternion( Quaternion.Normalize( new Quaternion( F( 0 ), F( 1 ), F( 2 ), F( 3 ) ) ) );
				result[i].Translation = new Vector3( F( 4 ), F( 5 ), F( 6 ) );
			}
			return result;
		}

		/// <summary>
		/// The bone of that name, or -1 with a name for a new one. Parts reuse names: hair has "brow" bones of its own, nowhere
		/// near the face's. So a bone only counts as known when it sits on its parent where this one does.
		/// </summary>
		int Known( string name, Matrix4x4? parent, Vector3 local, out string free, Matrix4x4? turned = null )
		{
			free = name;
			if ( !bones.TryGetValue( name, out int found ) ) return -1;
			if ( parent is not { } above || !Matrix4x4.Invert( above, out var under ) ) return found;
			int best = -1;
			float least = 0.02f;
			for ( int copy = 2; ; copy++ )
			{
				float off = Vector3.Distance( Vector3.Transform( model.Bones[found].World.Translation, under ), local );
				if ( off < least && ( turned is not { } turn || Alike( model.Bones[found].World * under, turn ) ) ) (best, least) = (found, off);
				free = $"{name}~{copy}";
				if ( !bones.TryGetValue( free, out found ) ) return best;
			}
		}
		/// <summary>Whether two bones are turned the same way, give or take 15 degrees.</summary>
		static bool Alike( Matrix4x4 a, Matrix4x4 b )
		{
			float trace = a.M11 * b.M11 + a.M12 * b.M12 + a.M13 * b.M13 + a.M21 * b.M21 + a.M22 * b.M22 + a.M23 * b.M23 + a.M31 * b.M31 + a.M32 * b.M32 + a.M33 * b.M33;
			return ( trace - 1 ) / 2 > 0.966f;
		}

		int AddBone( string name, int parent, Matrix4x4 world )
		{
			bones[name] = model.Bones.Count;
			model.Bones.Add( new ModelBone { Name = name, Parent = parent, World = world } );
			return model.Bones.Count - 1;
		}

		int ParentBone( object[] joints, int joint )
		{
			for ( int guard = 0; guard < 512; guard++ )
			{
				joint = (short)( (DecimaObject)joints[joint] ).Int( "ParentIndex" );
				if ( joint < 0 || joint >= joints.Length ) return -1;
				if ( bones.TryGetValue( ( (DecimaObject)joints[joint] ).String( "Name" ), out int bone ) ) return bone;
			}
			return -1;
		}

		/// <summary>
		/// For every joint of the mesh's skeleton, its bone in the model and what carries a vertex from the pose the mesh was
		/// made in to the one the model stands in.
		/// </summary>
		(int[] Bones, Matrix4x4[] Carry) Bind( DecimaObject mesh, DecimaObject skeleton, DecimaObject bindings )
		{
			var joints = skeleton.List( "Joints" );
			var bone = new int[joints.Length];
			var carry = new Matrix4x4[joints.Length];
			var inverse = new Matrix4x4?[joints.Length];
			var list = bindings["JointIndexList"] as ushort[] ?? Array.Empty<ushort>();
			var matrices = bindings.List( "InverseBindMatrices" );
			for ( int i = 0; i < list.Length && i < matrices.Length; i++ )
				if ( list[i] < joints.Length ) inverse[list[i]] = Matrix( (DecimaObject)matrices[i] );

			for ( int i = 0; i < joints.Length; i++ )
			{
				string name = ( (DecimaObject)joints[i] ).String( "Name" );
				int parent = (short)( (DecimaObject)joints[i] ).Int( "ParentIndex" );
				while ( parent >= 0 && parent < i && inverse[parent] is null ) parent = (short)( (DecimaObject)joints[parent] ).Int( "ParentIndex" );
				if ( parent >= i ) parent = -1;
				if ( parent < 0 && i > 0 && inverse[0] is not null ) parent = 0;
				if ( inverse[i] is { } own && Matrix4x4.Invert( own, out var made ) )
				{
					// It stands to its parent as it did when the mesh was made, unless a skeleton has said otherwise
					var local = parent >= 0 ? made * inverse[parent].Value : made;
					bone[i] = Known( name, parent >= 0 ? model.Bones[bone[parent]].World : null, local.Translation, out string free );
					if ( bone[i] < 0 ) bone[i] = AddBone( free, parent >= 0 ? bone[parent] : ParentBone( joints, i ), parent >= 0 ? local * model.Bones[bone[parent]].World : made );
				}
				else if ( !bones.TryGetValue( name, out bone[i] ) )
				{
					int known = ParentBone( joints, i );
					bone[i] = AddBone( name, known, known >= 0 ? model.Bones[known].World : Matrix4x4.Identity );
				}				carry[i] = inverse[i] is { } bind ? bind * model.Bones[bone[i]].World : Matrix4x4.Identity;
			}
			return (bone, carry);
		}

		// ---- Meshes

		static int Align( int value, int to ) => ( value + to - 1 ) / to * to;

		static int StreamAlign( int stride, bool second )
		{
			if ( !second ) return 256;
			int a = stride, b = 16;
			while ( b != 0 ) (a, b) = (b, a % b);
			return stride / a * 16;
		}

		void AddMesh( DecimaObject item, Matrix4x4 place, bool hidden, string name )
		{
			long flags = item.Part( "DrawFlags" ) is { } draw ? files.Second ? DrawFlags2( draw ) : draw.Int( "Data" ) >> 3 & 1 : 0;
			if ( flags != 0 ) return; // only casts a shadow

			var primitives = item.List( "Primitives" );
			var groups = item.List( "ShadingGroups" );
			var source = item.Extra as DataSource;
			byte[] outside = source is { Length: > 0 } ? files.Read( source ) : null;

			(int[] Bones, Matrix4x4[] Carry)? skin = null;
			if ( item.Type.Name == "RegularSkinnedMeshResource" && files.Follow( item, item.Link( "Skeleton" ) ) is { } skeleton
				&& files.Follow( item, item.Link( "SkinnedMeshJointBindings" ) ) is { } bindings )
				skin = Bind( item, skeleton, bindings );

			// Where each array starts among the mesh's own bytes: in the order they are first used
			var starts = new Dictionary<DecimaObject, int>();
			int at = 0;
			var decoded = new Dictionary<DecimaObject, Vertices>();
			for ( int i = 0; i < primitives.Length; i++ )
			{
				var primitive = files.Follow( item, primitives[i] as Link );
				if ( primitive is null ) continue;
				var vertexItem = files.Follow( primitive, primitive.Link( "VertexArray" ) );
				var indexItem = files.Follow( primitive, primitive.Link( "IndexArray" ) );
				if ( vertexItem?.Extra is not VertexArray vertices || indexItem?.Extra is not IndexArray indices ) continue;
				if ( vertices.Streaming && !starts.ContainsKey( vertexItem ) )
				{
					starts[vertexItem] = at;
					foreach ( var stream in vertices.Streams ) at += files.Second ? 0 : Align( stream.Stride * vertices.Count, 256 );
					if ( files.Second )
						foreach ( var stream in vertices.Streams )
						{
							at = Align( at, StreamAlign( stream.Stride, true ) );
							if ( stream == vertices.Streams[0] ) starts[vertexItem] = at;
							at += stream.Stride * vertices.Count;
						}
				}
				if ( indices.Streaming && !starts.ContainsKey( indexItem ) )
				{
					if ( files.Second ) at = Align( at, StreamAlign( indices.Stride, true ) );
					starts[indexItem] = at;
					at += files.Second ? indices.Stride * indices.Count : Align( indices.Stride * indices.Count, 256 );
				}

				var group = i < groups.Length ? files.Follow( item, groups[i] as Link ) : null;
				var material = Material( group );
				if ( material is { Drawn: false } ) continue;

				if ( !decoded.TryGetValue( vertexItem, out var points ) )
					decoded[vertexItem] = points = Vertices.Read( vertices, outside, starts.GetValueOrDefault( vertexItem ), files.Second );
				int first = (int)primitive.Int( "StartIndex" ), end = (int)primitive.Int( "EndIndex" );
				if ( end <= first || end > indices.Count ) (first, end) = (0, indices.Count);
				var data = indices.Data ?? outside;
				if ( data is null ) throw new System.IO.InvalidDataException( "Its triangles are nowhere" );
				int from = indices.Data is null ? starts[indexItem] : 0;
				var mesh = Cut( item, points, data, from, indices.Stride, first, ( end - first ) / 3 * 3, skin, place );
				if ( mesh is null ) continue;
				mesh.Name = name;
				mesh.Hidden = hidden;
				mesh.Material = material;
				model.Meshes.Add( mesh );
			}
		}

		static long DrawFlags2( DecimaObject draw ) => draw.Part( "General" ) is { } general ? general.Int( "Data" ) >> 4 & 3 : draw.Int( "Data" ) >> 4 & 3;

		/// <summary>The triangles of one primitive with only the vertices they use, where the model has them.</summary>
		ModelMesh Cut( DecimaObject item, Vertices points, byte[] data, int from, int stride, int first, int count, (int[] Bones, Matrix4x4[] Carry)? skin, Matrix4x4 place )
		{
			var map = new int[points.Count];
			var used = new List<int>();
			var triangles = new List<int>( count );
			Span<int> corner = stackalloc int[3];
			for ( int t = 0; t < count; t += 3 )
			{
				bool good = true;
				for ( int k = 0; k < 3; k++ )
				{
					int at = from + ( first + t + k ) * stride;
					corner[k] = stride == 2 ? BitConverter.ToUInt16( data, at ) : BitConverter.ToInt32( data, at );
					if ( corner[k] < 0 || corner[k] >= points.Count ) good = false;
				}
				if ( !good ) { model.Problems.Add( $"{item}: a triangle uses a vertex that isn't there" ); return null; }
				if ( corner[0] == corner[1] || corner[1] == corner[2] || corner[0] == corner[2] ) continue;
				for ( int k = 0; k < 3; k++ )
				{
					if ( map[corner[k]] == 0 ) { used.Add( corner[k] ); map[corner[k]] = used.Count; }
					triangles.Add( map[corner[k]] - 1 );
				}
			}
			if ( triangles.Count == 0 ) return null;

			var mesh = new ModelMesh
			{
				Positions = new Vector3[used.Count], Normals = new Vector3[used.Count], Tangents = new Vector4[used.Count], Uv = new Vector2[used.Count], Uv2 = new Vector2[used.Count],
				Colors = points.Colors is null ? null : new uint[used.Count], Indices = triangles.ToArray(),
			};
			var scale = item.Part( "PositionBoundsScale" ) is { } s ? Vector( s ) : Vector3.One;
			var offset = item.Part( "PositionBoundsOffset" ) is { } o ? Vector( o ) : Vector3.Zero;
			if ( scale == Vector3.Zero ) scale = Vector3.One;
			bool skinned = skin is not null && points.Bones is not null;
			int hung = !skinned ? hangsOn : -1;
			if ( hung >= 0 ) place *= model.Bones[hung].World;
			if ( skinned || hung >= 0 ) { mesh.Bones = new int[used.Count * 4]; mesh.Weights = new float[used.Count * 4]; }
			int sets = points.Sets;
			bool mirrored = place.GetDeterminant() < 0;
			var best = new (float Weight, int Bone)[4];

			for ( int v = 0; v < used.Count; v++ )
			{
				int p = used[v];
				var position = points.Positions[p] * scale + offset;
				var carry = place;
				if ( skinned )
				{
					// Up to twelve influences pose the vertex; the four strongest stay with it
					var (bone, by) = skin.Value;
					var sum = new Matrix4x4();
					float total = 0;
					Array.Clear( best );
					for ( int k = 0; k < sets * 4; k++ )
					{
						float weight = points.Weights[p * sets * 4 + k];
						int joint = points.Bones[p * sets * 4 + k];
						if ( weight <= 0 || joint >= bone.Length ) continue;
						sum += by[joint] * weight;
						total += weight;
						for ( int b = 0; b < 4; b++ )
						{
							if ( weight <= best[b].Weight ) continue;
							for ( int m = 3; m > b; m-- ) best[m] = best[m - 1];
							best[b] = (weight, bone[joint]);
							break;
						}
					}
					if ( total > 0 ) carry = sum * ( 1 / total );
					float kept = best[0].Weight + best[1].Weight + best[2].Weight + best[3].Weight;
					for ( int b = 0; b < 4; b++ )
					{
						mesh.Bones[v * 4 + b] = best[b].Bone;
						mesh.Weights[v * 4 + b] = kept > 0 ? best[b].Weight / kept : b == 0 ? 1 : 0;
					}
				}
				else if ( hung >= 0 )
				{
					mesh.Bones[v * 4] = hung;
					mesh.Weights[v * 4] = 1;
				}
				mesh.Positions[v] = Vector3.Transform( position, carry );
				mesh.Normals[v] = Direction( Vector3.TransformNormal( points.Normals[p], carry ), Vector3.UnitZ );
				var tangent = points.Tangents[p];
				mesh.Tangents[v] = new Vector4( Direction( Vector3.TransformNormal( new Vector3( tangent.X, tangent.Y, tangent.Z ), carry ), Vector3.UnitX ), mirrored ? -tangent.W : tangent.W );
				mesh.Uv[v] = points.Uv[p];
				mesh.Uv2[v] = points.Uv2[p];
				if ( mesh.Colors is not null ) mesh.Colors[v] = points.Colors[p];
			}
			if ( mirrored )
				for ( int i = 0; i < mesh.Indices.Length; i += 3 ) (mesh.Indices[i + 1], mesh.Indices[i + 2]) = (mesh.Indices[i + 2], mesh.Indices[i + 1]);
			return mesh;
		}

		static Vector3 Direction( Vector3 v, Vector3 otherwise ) => v.LengthSquared() > 1e-12f ? Vector3.Normalize( v ) : otherwise;

		DecimaMaterial Material( DecimaObject group )
		{
			if ( group is null ) return null;
			if ( materials.TryGetValue( group, out var known ) ) return known;
			return materials[group] = DecimaMaterial.Read( files, group );
		}

		/// <summary>Turns everything to face x, and drops the bones nothing uses or hangs from.</summary>
		void Finish()
		{
			Merge();
			foreach ( var mesh in model.Meshes )
				for ( int v = 0; v < mesh.Positions.Length; v++ )
				{
					mesh.Positions[v] = Turned( mesh.Positions[v] );
					mesh.Normals[v] = Turned( mesh.Normals[v] );
					var tangent = mesh.Tangents[v];
					mesh.Tangents[v] = new Vector4( tangent.Y, -tangent.X, tangent.Z, tangent.W );
				}
			if ( model.Bones.Count == 0 ) return;

			var keep = new bool[model.Bones.Count];
			foreach ( var mesh in model.Meshes )
				if ( mesh.Bones is not null )
					for ( int i = 0; i < mesh.Bones.Length; i++ )
						if ( mesh.Weights[i] > 0 ) keep[mesh.Bones[i]] = true;
			for ( int i = keep.Length - 1; i >= 0; i-- )
				for ( int bone = i, guard = 0; keep[i] && guard < 512 && bone >= 0; bone = model.Bones[bone].Parent, guard++ ) keep[bone] = true;

			if ( keep.Count( k => k ) > MaxBones ) Thin( keep );

			// Parents first
			var place = new int[keep.Length];
			var sorted = new List<ModelBone>();
			Array.Fill( place, -1 );
			void Place( int bone )
			{
				if ( place[bone] >= 0 ) return;
				var item = model.Bones[bone];
				if ( item.Parent >= 0 ) Place( item.Parent );
				place[bone] = sorted.Count;
				sorted.Add( new ModelBone { Name = item.Name, Parent = item.Parent < 0 ? -1 : place[item.Parent], World = item.World * Turn } );
			}
			for ( int i = 0; i < keep.Length; i++ ) if ( keep[i] ) Place( i );
			foreach ( var mesh in model.Meshes )
				if ( mesh.Bones is not null )
					for ( int i = 0; i < mesh.Bones.Length; i++ ) mesh.Bones[i] = mesh.Weights[i] > 0 ? place[mesh.Bones[i]] : 0;
			model.Bones.Clear();
			model.Bones.AddRange( sorted );
		}

		/// <summary>Joins the meshes of one part that are drawn alike: a building repeats its pieces hundreds of times.</summary>
		void Merge()
		{
			var groups = model.Meshes.GroupBy( m => (m.Material?.Key, m.Name, m.Hidden, m.Bones is null, m.Colors is null) ).ToList();
			if ( groups.Count == model.Meshes.Count ) return;
			var merged = new List<ModelMesh>();
			foreach ( var group in groups )
			{
				var all = group.ToList();
				if ( all.Count == 1 ) { merged.Add( all[0] ); continue; }
				var mesh = new ModelMesh
				{
					Name = all[0].Name, Hidden = all[0].Hidden, Material = all[0].Material,
					Positions = Join( all, m => m.Positions ), Normals = Join( all, m => m.Normals ), Tangents = Join( all, m => m.Tangents ),
					Uv = Join( all, m => m.Uv ), Uv2 = Join( all, m => m.Uv2 ), Colors = Join( all, m => m.Colors ), Bones = Join( all, m => m.Bones ), Weights = Join( all, m => m.Weights ),
					Indices = Join( all, m => m.Indices ),
				};
				int at = 0, first = 0;
				foreach ( var part in all )
				{
					for ( int i = 0; i < part.Indices.Length; i++ ) mesh.Indices[at++] += first;
					first += part.Positions.Length;
				}
				merged.Add( mesh );
			}
			model.Meshes.Clear();
			model.Meshes.AddRange( merged );
		}

		static T[] Join<T>( List<ModelMesh> meshes, Func<ModelMesh, T[]> from )
		{
			if ( from( meshes[0] ) is null ) return null;
			var result = new T[meshes.Sum( m => from( m ).Length )];
			int at = 0;
			foreach ( var mesh in meshes ) { var part = from( mesh ); part.CopyTo( result, at ); at += part.Length; }
			return result;
		}

		/// <summary>As many bones as s&box can skin with.</summary>
		public const int MaxBones = 255;

		/// <summary>Gives what the least used outermost bones carry to their parents until few enough are left.</summary>
		void Thin( bool[] keep )
		{
			var load = new float[keep.Length];
			var children = new int[keep.Length];
			var into = new int[keep.Length];
			for ( int i = 0; i < keep.Length; i++ )
			{
				into[i] = i;
				if ( keep[i] && model.Bones[i].Parent >= 0 ) children[model.Bones[i].Parent]++;
			}
			foreach ( var mesh in model.Meshes )
				if ( mesh.Bones is not null )
					for ( int i = 0; i < mesh.Bones.Length; i++ ) load[mesh.Bones[i]] += mesh.Weights[i];
			for ( int left = keep.Count( k => k ); left > MaxBones; left-- )
			{
				int least = -1;
				for ( int i = 0; i < keep.Length; i++ )
					if ( keep[i] && children[i] == 0 && model.Bones[i].Parent >= 0 && ( least < 0 || load[i] < load[least] ) ) least = i;
				if ( least < 0 ) return;
				int parent = model.Bones[least].Parent;
				keep[least] = false;
				children[parent]--;
				load[parent] += load[least];
				into[least] = parent;
			}
			foreach ( var mesh in model.Meshes )
				if ( mesh.Bones is not null )
					for ( int i = 0; i < mesh.Bones.Length; i++ )
						while ( into[mesh.Bones[i]] != mesh.Bones[i] ) mesh.Bones[i] = into[mesh.Bones[i]];
		}

		static Vector3 Turned( Vector3 v ) => new Vector3( v.Y, -v.X, v.Z );

		// ---- Values

		static Vector3 Vector( DecimaObject v ) => new Vector3( v.Float( "X" ), v.Float( "Y" ), v.Float( "Z" ) );
		static Quaternion Turned( DecimaObject q ) => new Quaternion( q.Float( "X" ), q.Float( "Y" ), q.Float( "Z" ), q.Float( "W" ) );

		static Matrix4x4 Joint( DecimaObject joint )
		{
			var result = Matrix4x4.Identity;
			foreach ( var value in joint.Values )
				if ( value is DecimaObject part && part.Has( "W" ) && part.Has( "X" ) ) result = Matrix4x4.CreateFromQuaternion( Quaternion.Normalize( Turned( part ) ) );
			foreach ( var value in joint.Values )
				if ( value is DecimaObject part && !part.Has( "W" ) && part.Has( "X" ) ) { result.Translation = Vector( part ); break; }
			return result;
		}

		/// <summary>A matrix of columns, as one that takes a vector from the left.</summary>
		static Matrix4x4 Matrix( DecimaObject m )
		{
			var (a, b, c, d) = (m.Part( "Col0" ), m.Part( "Col1" ), m.Part( "Col2" ), m.Part( "Col3" ));
			if ( a is null || b is null || c is null || d is null ) return default;
			return new Matrix4x4(
				a.Float( "X" ), a.Float( "Y" ), a.Float( "Z" ), 0, b.Float( "X" ), b.Float( "Y" ), b.Float( "Z" ), 0,
				c.Float( "X" ), c.Float( "Y" ), c.Float( "Z" ), 0, d.Float( "X" ), d.Float( "Y" ), d.Float( "Z" ), d.Float( "W" ) );
		}

		static Matrix4x4 Placed( DecimaObject place )
		{
			if ( place is null ) return Matrix4x4.Identity;
			if ( place.Part( "Row0" ) is { } x && place.Part( "Row1" ) is { } y && place.Part( "Row2" ) is { } z )
				return new Matrix4x4(
					x.Float( "X" ), y.Float( "X" ), z.Float( "X" ), 0, x.Float( "Y" ), y.Float( "Y" ), z.Float( "Y" ), 0,
					x.Float( "Z" ), y.Float( "Z" ), z.Float( "Z" ), 0, x.Float( "W" ), y.Float( "W" ), z.Float( "W" ), 1 );
			if ( place.Part( "Orientation" ) is { } turn && place.Part( "Position" ) is { } at
				&& turn.Part( "Col0" ) is { } a && turn.Part( "Col1" ) is { } b && turn.Part( "Col2" ) is { } c )
				return new Matrix4x4(
					a.Float( "X" ), a.Float( "Y" ), a.Float( "Z" ), 0, b.Float( "X" ), b.Float( "Y" ), b.Float( "Z" ), 0,
					c.Float( "X" ), c.Float( "Y" ), c.Float( "Z" ), 0, at.Float( "X" ), at.Float( "Y" ), at.Float( "Z" ), 1 );
			return Matrix4x4.Identity;
		}
	}

	/// <summary>A vertex array spread out into plain lists.</summary>
	public sealed class Vertices
	{
		public int Count;
		public Vector3[] Positions, Normals;
		public Vector4[] Tangents;
		public Vector2[] Uv, Uv2;
		public uint[] Colors;
		/// <summary>Four to a set.</summary>
		public int Sets;
		public int[] Bones;
		public float[] Weights;

		public static Vertices Read( VertexArray array, byte[] outside, int at, bool second )
		{
			int count = array.Count;
			var result = new Vertices
			{
				Count = count, Positions = new Vector3[count], Normals = new Vector3[count], Tangents = new Vector4[count], Uv = new Vector2[count], Uv2 = new Vector2[count],
			};
			Vector3[] binormals = null;
			bool uv2 = false;
			int sets = 0;
			foreach ( var stream in array.Streams )
				foreach ( var element in stream.Elements )
					sets = Math.Max( sets, element.Use switch { 17 => 1, 19 => 2, 21 => 3, _ => 0 } );
			result.Sets = sets;
			int boneSlots = array.Streams.Sum( s => s.Elements.Where( e => e.Use is 17 or 19 or 21 ).Sum( e => e.Slots ) ), weightSlots = array.Streams.Sum( s => s.Elements.Where( e => e.Use is 16 or 18 or 20 ).Sum( e => e.Slots ) );
			if ( sets > 0 ) { result.Bones = new int[count * sets * 4]; result.Weights = new float[count * sets * 4]; }
			bool weighted = false;

			foreach ( var stream in array.Streams )
			{
				var data = stream.Data;
				int from = 0;
				if ( data is null )
				{
					data = outside ?? throw new System.IO.InvalidDataException( "Its vertices are nowhere" );
					if ( second ) { int a = stream.Stride, b = 16; while ( b != 0 ) (a, b) = (b, a % b); int to = stream.Stride / a * 16; at = ( at + to - 1 ) / to * to; }
					from = at;
					at += second ? stream.Stride * count : ( stream.Stride * count + 255 ) / 256 * 256;
				}
				foreach ( var element in stream.Elements )
				{
					int use = element.Use;
					for ( int v = 0, p = from + element.Offset; v < count; v++, p += stream.Stride )
					{
						if ( use is 17 or 19 or 21 )
						{
							int set = ( use - 17 ) / 2;
							for ( int k = 0; k < Math.Min( element.Slots, 4 ); k++ )
								result.Bones[( v * sets + set ) * 4 + k] = element.Storage == 7 || element.Storage == 4 ? data[p + k] : BitConverter.ToUInt16( data, p + k * 2 );
							continue;
						}
						var value = Value( data, p, element );
						switch ( use )
						{
							case 0: result.Positions[v] = new Vector3( value.X, value.Y, value.Z ); break;
							case 1: result.Tangents[v] = new Vector4( value.X, value.Y, value.Z, value.W > 0.5f ? 1 : -1 ); break; // cross( normal, tangent ) * w runs down the picture
							case 2: result.Tangents[v] = new Vector4( value.X, value.Y, value.Z, 1 ); break;
							case 3: ( binormals ??= new Vector3[count] )[v] = new Vector3( value.X, value.Y, value.Z ); break;
							case 4: result.Normals[v] = new Vector3( value.X, value.Y, value.Z ); break;
							case 5:
								( result.Colors ??= new uint[count] )[v] = (uint)Math.Clamp( value.X * 255 + 0.5f, 0, 255 ) | (uint)Math.Clamp( value.Y * 255 + 0.5f, 0, 255 ) << 8
									| (uint)Math.Clamp( value.Z * 255 + 0.5f, 0, 255 ) << 16 | (uint)Math.Clamp( ( element.Slots > 3 ? value.W : 1 ) * 255 + 0.5f, 0, 255 ) << 24;
								break;
							case 6: result.Uv[v] = new Vector2( value.X, 1 - value.Y ); break; // counted from the bottom of the picture
							case 7: result.Uv2[v] = new Vector2( value.X, 1 - value.Y ); uv2 = true; break;
							case 16 or 18 or 20 when sets > 0:
							{
								int set = ( use - 16 ) / 2;
								if ( set >= sets ) break;
								weighted = true;
								for ( int k = 0; k < Math.Min( element.Slots, 4 ); k++ )
									result.Weights[( v * sets + set ) * 4 + k] = k switch { 0 => value.X, 1 => value.Y, 2 => value.Z, _ => value.W };
								break;
							}
						}
					}
				}
			}
			// The first bone's weight is left out when there is one weight fewer than bones: it is what the others leave
			if ( sets > 0 && ( !weighted || weightSlots < boneSlots ) )
				for ( int v = 0; v < count; v++ )
				{
					int first = v * sets * 4;
					float rest = 1;
					for ( int k = sets * 4 - 1; k > 0; k-- ) rest -= result.Weights[first + k] = result.Weights[first + k - 1];
					result.Weights[first] = Math.Max( 0, rest );
				}
			if ( !uv2 ) result.Uv2 = result.Uv;
			if ( binormals is not null )
				for ( int v = 0; v < count; v++ )
				{
					var t = result.Tangents[v];
					t.W = Vector3.Dot( Vector3.Cross( result.Normals[v], new Vector3( t.X, t.Y, t.Z ) ), binormals[v] ) < 0 ? -1 : 1;
					result.Tangents[v] = t;
				}
			return result;
		}

		static Vector4 Value( byte[] data, int at, VertexElement element )
		{
			if ( element.Storage is 6 or 11 )
			{
				uint packed = BitConverter.ToUInt32( data, at );
				if ( element.Storage == 11 ) return new Vector4( ( packed & 1023 ) / 1023f, ( packed >> 10 & 1023 ) / 1023f, ( packed >> 20 & 1023 ) / 1023f, ( packed >> 30 ) / 3f );
				static float Signed( uint bits ) => Math.Max( -1, ( (int)( bits << 22 ) >> 22 ) / 511f );
				return new Vector4( Signed( packed ), Signed( packed >> 10 ), Signed( packed >> 20 ), (int)packed >> 30 );
			}
			Span<float> values = stackalloc float[4];
			values.Clear();
			for ( int k = 0; k < Math.Min( element.Slots, 4 ); k++ )
				values[k] = element.Storage switch
				{
					1 => Math.Max( -1, BitConverter.ToInt16( data, at + k * 2 ) / 32767f ),
					2 => BitConverter.ToSingle( data, at + k * 4 ),
					3 => (float)BitConverter.ToHalf( data, at + k * 2 ),
					4 or 10 => data[at + k] / 255f,
					5 => BitConverter.ToInt16( data, at + k * 2 ),
					7 => data[at + k],
					8 => BitConverter.ToUInt16( data, at + k * 2 ),
					9 => BitConverter.ToUInt16( data, at + k * 2 ) / 65535f,
					_ => 0,
				};
			return new Vector4( values[0], values[1], values[2], values[3] );
		}
	}
}
using System;
using System.Collections.Generic;
using System.Linq;

namespace DecimaEngine.Formats
{
	using Vector3 = System.Numerics.Vector3;

	/// <summary>One physics body of a ragdoll: a capsule carried by a bone. Points are metres, relative to the bone, in model space.</summary>
	public sealed class RagdollBody
	{
		public int Bone;
		public string Role;
		public Vector3 A, B;
		public float Radius;
		public float Mass;
		public int Parent = -1;
		public Vector3 JointAxis = Vector3.UnitZ;
		public float Swing, TwistMin, TwistMax;
	}

	/// <summary>
	/// A ragdoll laid out from a model's skeleton and skin. People use the shared JNT_ bones. Creatures, whose bones are
	/// named their own way, get a body on every bone whose skin is large enough.
	/// </summary>
	public sealed class DecimaRagdoll
	{
		public readonly List<RagdollBody> Bodies = new();
		public float TotalMass;
		public bool Named;

		const float SmallestPart = 0.12f;
		const float ThinnestRadius = 0.02f;

		sealed class Role
		{
			public string Name;
			public string[] Bones;
			public float Share, Swing, Twist;
			public string Towards;
			public string[] Across;

			public Role( string name, float share, float swing, float twist, string towards, params string[] bones )
			{
				Name = name;
				Share = share;
				Swing = swing;
				Twist = twist;
				Towards = towards;
				Bones = bones;
			}
		}

		static readonly Role[] Roles =
		{
			new Role( "pelvis", 14.2f, 20, 10, null, "Hips" ) { Across = new[] { "thigh_l", "thigh_r" } },
			new Role( "spine", 13.9f, 20, 15, "chest", "Spine" ),
			new Role( "chest", 21.6f, 20, 15, "neck", "Chest" ),
			new Role( "neck", 2.0f, 30, 20, "head", "Neck" ),
			new Role( "head", 6.1f, 40, 40, null, "Head" ),
			new Role( "upperarm_l", 2.8f, 75, 40, "forearm_l", "upperarm_l" ),
			new Role( "forearm_l", 1.6f, 70, 10, "hand_l", "forearm_l" ),
			new Role( "hand_l", 0.6f, 45, 20, null, "hand_l" ),
			new Role( "upperarm_r", 2.8f, 75, 40, "forearm_r", "upperarm_r" ),
			new Role( "forearm_r", 1.6f, 70, 10, "hand_r", "forearm_r" ),
			new Role( "hand_r", 0.6f, 45, 20, null, "hand_r" ),
			new Role( "thigh_l", 10.0f, 60, 20, "calf_l", "thigh_l" ),
			new Role( "calf_l", 4.65f, 70, 5, "foot_l", "calf_l" ),
			new Role( "foot_l", 1.45f, 30, 10, null, "foot_l" ),
			new Role( "thigh_r", 10.0f, 60, 20, "calf_r", "thigh_r" ),
			new Role( "calf_r", 4.65f, 70, 5, "foot_r", "calf_r" ),
			new Role( "foot_r", 1.45f, 30, 10, null, "foot_r" ),
		};

		public static DecimaRagdoll Build( DecimaModel model )
		{
			var ragdoll = new DecimaRagdoll();
			var bones = model.Bones;
			if ( bones.Count < 6 || model.Meshes.All( m => m.Bones is null ) ) return ragdoll;

			var skin = new List<Vector3>[bones.Count];
			for ( int i = 0; i < skin.Length; i++ ) skin[i] = new List<Vector3>();
			foreach ( var mesh in model.Meshes )
			{
				if ( mesh.Hidden || mesh.Bones is null || mesh.Material is { Decal: true } ) continue;
				for ( int v = 0; v < mesh.Positions.Length; v++ )
				{
					int bone = mesh.Bones[v * 4];
					if ( bone >= 0 && bone < bones.Count ) skin[bone].Add( mesh.Positions[v] );
				}
			}

			var roleOf = new Role[bones.Count];
			int named = 0;
			foreach ( var role in Roles )
			{
				int bone = FindBone( bones, role );
				if ( bone < 0 || roleOf[bone] != null ) continue;
				roleOf[bone] = role;
				named++;
			}
			ragdoll.Named = named >= 10 && FindRole( roleOf, "upperarm_l" ) >= 0 && FindRole( roleOf, "thigh_l" ) >= 0;
			var isBody = new bool[bones.Count];
			if ( ragdoll.Named )
				for ( int b = 0; b < bones.Count; b++ ) isBody[b] = roleOf[b] != null;
			else
				PickByShape( model, skin, isBody );

			int rootBody = -1;
			for ( int b = 0; b < bones.Count && rootBody < 0; b++ ) if ( isBody[b] ) rootBody = b;
			if ( rootBody < 0 ) { isBody[0] = true; rootBody = 0; }

			var cloud = new List<Vector3>[bones.Count];
			for ( int b = 0; b < bones.Count; b++ )
			{
				if ( skin[b].Count == 0 ) continue;
				int owner = -1;
				foreach ( int at in Ancestry( bones, b ) ) if ( isBody[at] ) { owner = at; break; }
				if ( owner < 0 ) owner = rootBody;
				( cloud[owner] ??= new List<Vector3>() ).AddRange( skin[b] );
			}

			int neck = FindRole( roleOf, "neck" ), head = FindRole( roleOf, "head" );
			if ( ragdoll.Named && neck >= 0 && head >= 0 && Vector3.Distance( At( bones[neck] ), At( bones[head] ) ) < 0.12f )
			{
				isBody[neck] = false;
				if ( cloud[neck] != null ) ( cloud[head] ??= new List<Vector3>() ).AddRange( cloud[neck] );
				cloud[neck] = null;
			}

			var bodyOfBone = new int[bones.Count];
			Array.Fill( bodyOfBone, -1 );
			for ( int b = 0; b < bones.Count; b++ )
			{
				if ( !isBody[b] || cloud[b] == null || cloud[b].Count < 4 ) continue;
				var role = ragdoll.Named ? roleOf[b] : null;
				var body = new RagdollBody { Bone = b, Role = role?.Name ?? "part" };
				int from = -1, to = -1;
				if ( role?.Across != null ) { from = FindRole( roleOf, role.Across[0] ); to = FindRole( roleOf, role.Across[1] ); }
				else if ( role?.Towards != null )
				{
					from = b;
					to = FindRole( roleOf, role.Towards );
					if ( role.Towards == "neck" && ( to < 0 || !isBody[to] ) ) to = FindRole( roleOf, "head" );
				}
				if ( from >= 0 && to >= 0 && Vector3.Distance( At( bones[from] ), At( bones[to] ) ) > 0.03f )
					FitSegment( cloud[b], At( bones[from] ), At( bones[to] ), At( bones[b] ), body );
				else
					Fit( cloud[b], At( bones[b] ), body );

				int parent = -1;
				foreach ( int at in Ancestry( bones, bones[b].Parent ) ) if ( bodyOfBone[at] >= 0 ) { parent = bodyOfBone[at]; break; }
				body.Parent = parent;
				if ( parent >= 0 )
				{
					var axis = ( body.A + body.B ) * 0.5f;
					body.JointAxis = axis.LengthSquared() > 1e-8f ? Vector3.Normalize( axis ) : Vector3.UnitZ;
					body.Swing = role?.Swing ?? 35;
					body.TwistMin = -( role?.Twist ?? 15 );
					body.TwistMax = role?.Twist ?? 15;
				}
				bodyOfBone[b] = ragdoll.Bodies.Count;
				ragdoll.Bodies.Add( body );
			}
			for ( int i = 1; i < ragdoll.Bodies.Count; i++ ) if ( ragdoll.Bodies[i].Parent < 0 ) ragdoll.Bodies[i].Parent = 0;

			SplitMass( ragdoll, model );
			return ragdoll;
		}

		static int FindBone( List<ModelBone> bones, Role role )
		{
			for ( int i = 0; i < bones.Count; i++ )
				if ( Matches( bones, i, role.Bones[0] ) ) return i;
			return -1;
		}

		static bool Matches( List<ModelBone> bones, int index, string role )
		{
			string name = bones[index].Name ?? "";
			return role switch
			{
				"Hips" => Ends( name, "_Hips" ) || Ends( name, "hipsBone" ),
				"Spine" => FirstSpine( bones, index ),
				"Chest" => LastSpine( bones, index ),
				"Neck" => FirstNamed( bones, index, "_Neck" ),
				"Head" => Ends( name, "_Head" ) || Ends( name, "_head_0_sjnt" ),
				"upperarm_l" => Limb( name, "L", "_001_Arm" ),
				"forearm_l" => Limb( name, "L", "_002_Arm" ),
				"hand_l" => Limb( name, "L", "_003_Hand" ),
				"upperarm_r" => Limb( name, "R", "_001_Arm" ),
				"forearm_r" => Limb( name, "R", "_002_Arm" ),
				"hand_r" => Limb( name, "R", "_003_Hand" ),
				"thigh_l" => Limb( name, "L", "_100_Leg" ),
				"calf_l" => Limb( name, "L", "_101_Leg" ),
				"foot_l" => Limb( name, "L", "_102_Foot" ),
				"thigh_r" => Limb( name, "R", "_100_Leg" ),
				"calf_r" => Limb( name, "R", "_101_Leg" ),
				"foot_r" => Limb( name, "R", "_102_Foot" ),
				_ => false
			};
		}

		static bool FirstSpine( List<ModelBone> bones, int index )
		{
			if ( !Ends( bones[index].Name, "_Spine" ) ) return false;
			for ( int i = 0; i < index; i++ ) if ( Ends( bones[i].Name, "_Spine" ) ) return false;
			return true;
		}

		static bool LastSpine( List<ModelBone> bones, int index )
		{
			if ( !Ends( bones[index].Name, "_Spine" ) ) return false;
			for ( int i = index + 1; i < bones.Count; i++ ) if ( Ends( bones[i].Name, "_Spine" ) ) return false;
			return bones.Count( b => Ends( b.Name, "_Spine" ) ) > 1;
		}

		static bool FirstNamed( List<ModelBone> bones, int index, string tail )
		{
			if ( !Ends( bones[index].Name, tail ) ) return false;
			for ( int i = 0; i < index; i++ ) if ( Ends( bones[i].Name, tail ) ) return false;
			return true;
		}

		static bool Limb( string name, string side, string tail ) =>
			name.Contains( $"_{side}_", StringComparison.OrdinalIgnoreCase ) && Ends( name, tail ) && !name.Contains( "_PRO", StringComparison.OrdinalIgnoreCase );

		static bool Ends( string name, string tail ) => name != null && name.EndsWith( tail, StringComparison.OrdinalIgnoreCase );

		static int FindRole( Role[] roleOf, string name )
		{
			for ( int b = 0; b < roleOf.Length; b++ ) if ( roleOf[b] != null && roleOf[b].Name == name ) return b;
			return -1;
		}

		static IEnumerable<int> Ancestry( List<ModelBone> bones, int bone )
		{
			for ( int at = bone, guard = 0; at >= 0 && guard < 512; at = bones[at].Parent, guard++ ) yield return at;
		}

		static Vector3 At( ModelBone bone ) => bone.World.Translation;

		static void PickByShape( DecimaModel model, List<Vector3>[] skin, bool[] isBody )
		{
			var bones = model.Bones;
			var bounds = Bounds( model );
			float smallest = MathF.Max( Vector3.Distance( bounds.Min, bounds.Max ) * SmallestPart, 0.1f );
			var merged = new List<Vector3>[bones.Count];
			for ( int b = 0; b < bones.Count; b++ ) merged[b] = new List<Vector3>( skin[b] );
			for ( int b = bones.Count - 1; b > 0; b-- )
			{
				if ( merged[b].Count == 0 ) continue;
				if ( Span( merged[b] ) >= smallest ) continue;
				int parent = bones[b].Parent >= 0 ? bones[b].Parent : 0;
				merged[parent].AddRange( merged[b] );
				merged[b].Clear();
			}
			for ( int b = 0; b < bones.Count; b++ ) isBody[b] = merged[b].Count >= 4;
		}

		static float Span( List<Vector3> points )
		{
			var min = new Vector3( float.MaxValue );
			var max = new Vector3( float.MinValue );
			foreach ( var p in points ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
			return Vector3.Distance( min, max );
		}

		static void Fit( List<Vector3> points, Vector3 origin, RagdollBody body )
		{
			var center = Vector3.Zero;
			foreach ( var p in points ) center += p;
			center /= points.Count;

			var axis = Vector3.Normalize( new Vector3( 0.3f, 0.2f, 1f ) );
			for ( int i = 0; i < 24; i++ )
			{
				var next = Vector3.Zero;
				foreach ( var p in points ) next += ( p - center ) * Vector3.Dot( p - center, axis );
				if ( next.LengthSquared() < 1e-12f ) break;
				axis = Vector3.Normalize( next );
			}

			var along = new float[points.Count];
			var across = new float[points.Count];
			for ( int i = 0; i < points.Count; i++ )
			{
				var d = points[i] - center;
				float t = Vector3.Dot( d, axis );
				along[i] = t;
				across[i] = ( d - axis * t ).Length();
			}
			Array.Sort( along );
			Array.Sort( across );
			float radius = MathF.Max( Percentile( across, 0.6f ), ThinnestRadius );
			float start = Percentile( along, 0.05f ) + radius, end = Percentile( along, 0.95f ) - radius;
			if ( start > end ) start = end = ( start + end ) * 0.5f;
			body.A = center + axis * start - origin;
			body.B = center + axis * end - origin;
			body.Radius = radius;
		}

		static void FitSegment( List<Vector3> points, Vector3 from, Vector3 to, Vector3 origin, RagdollBody body )
		{
			var axis = to - from;
			float length = axis.Length();
			axis /= length;
			var distances = new List<float>( points.Count );
			foreach ( var p in points )
			{
				float t = Vector3.Dot( p - from, axis );
				if ( t < 0 || t > length ) continue;
				distances.Add( ( p - from - axis * t ).Length() );
			}
			var sorted = distances.ToArray();
			Array.Sort( sorted );
			float radius = sorted.Length >= 4 ? Percentile( sorted, 0.5f ) : length * 0.15f;
			radius = Math.Clamp( radius, ThinnestRadius, MathF.Max( length * 0.6f, ThinnestRadius ) );
			float inset = MathF.Min( radius * 0.5f, length * 0.25f );
			body.A = from + axis * inset - origin;
			body.B = to - axis * inset - origin;
			body.Radius = radius;
		}

		static float Percentile( float[] sorted, float share ) => sorted.Length == 0 ? 0 : sorted[(int)( ( sorted.Length - 1 ) * share )];

		static void SplitMass( DecimaRagdoll ragdoll, DecimaModel model )
		{
			if ( ragdoll.Bodies.Count == 0 ) return;
			var bounds = Bounds( model );
			float height = MathF.Max( bounds.Max.Z - bounds.Min.Z, 0.2f );
			int head = ragdoll.Bodies.FindIndex( b => b.Role == "head" );
			int pelvis = ragdoll.Bodies.FindIndex( b => b.Role == "pelvis" );
			bool upright = head >= 0 && pelvis >= 0 && At( model.Bones[ragdoll.Bodies[head].Bone] ).Z - At( model.Bones[ragdoll.Bodies[pelvis].Bone] ).Z > 0.25f * height;
			float total = upright ? 75f * MathF.Pow( height / 1.75f, 3 ) : 0;
			if ( !upright )
			{
				foreach ( var body in ragdoll.Bodies )
				{
					float r = body.Radius, length = Vector3.Distance( body.A, body.B );
					total += 1000f * MathF.PI * r * r * ( length + r * 4f / 3f );
				}
			}
			total = Math.Clamp( total, 5f, 2000f );
			if ( ragdoll.Named )
			{
				float shares = ragdoll.Bodies.Sum( b => Roles.FirstOrDefault( r => r.Name == b.Role )?.Share ?? 1f );
				foreach ( var body in ragdoll.Bodies )
					body.Mass = MathF.Max( 1f, total * ( Roles.FirstOrDefault( r => r.Name == body.Role )?.Share ?? 1f ) / shares );
			}
			else
			{
				float volume = 0;
				foreach ( var body in ragdoll.Bodies )
				{
					float r = body.Radius, length = Vector3.Distance( body.A, body.B );
					volume += MathF.PI * r * r * ( length + r * 4f / 3f );
				}
				foreach ( var body in ragdoll.Bodies )
				{
					float r = body.Radius, length = Vector3.Distance( body.A, body.B );
					float part = MathF.PI * r * r * ( length + r * 4f / 3f );
					body.Mass = MathF.Max( 1f, total * part / MathF.Max( volume, 0.001f ) );
				}
			}
			ragdoll.TotalMass = ragdoll.Bodies.Sum( b => b.Mass );
		}

		static (Vector3 Min, Vector3 Max) Bounds( DecimaModel model )
		{
			var min = new Vector3( float.MaxValue );
			var max = new Vector3( float.MinValue );
			foreach ( var mesh in model.Meshes )
				if ( !mesh.Hidden )
					foreach ( var p in mesh.Positions ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
			return (min, max);
		}
	}
}

using System.Buffers.Binary;
using System.IO;

namespace DecimaEngine.Formats
{
	/// <summary>
	/// Steps over what the physics engine (Jolt) saved in Death Stranding 2's objects. None of it is kept, but it says
	/// nowhere how long it is, and the next object starts where it ends.
	/// </summary>
	sealed class JoltSkipper
	{
		readonly ObjectReader reader;
		int shapes, filters;

		public JoltSkipper( ObjectReader reader ) => this.reader = reader;

		void Array( int size ) => reader.Skip( checked( (int)(reader.I64() * size) ) );

		/// <summary>A physics shape's own: a shape and those within it, each saved once.</summary>
		public void ShapeTree()
		{
			shapes = 1;
			Shared();
		}

		void Shared()
		{
			int id = reader.I32();
			if ( id < shapes ) return;
			Shape();
			shapes = id + 1;
			for ( int left = Few(); left > 0; left-- ) Shared();
			reader.Skip( Few() * 4 ); // materials
		}

		int Few()
		{
			int count = reader.I32();
			if ( count < 0 || count > 1 << 20 ) throw new InvalidDataException( $"a physics shape of {count} parts" );
			return count;
		}

		void Shape()
		{
			int kind = reader.U8();
			reader.Skip( 8 );
			switch ( kind )
			{
				case 0: reader.Skip( 4 + 4 ); break; // sphere
				case 1: reader.Skip( 4 + 16 ); break; // box
				case 3: reader.Skip( 4 + 8 ); break; // capsule
				case 4: reader.Skip( 4 + 12 + 28 ); break; // tapered capsule
				case 5: reader.Skip( 4 + 12 ); break; // cylinder
				case 6: // convex hull
					reader.Skip( 4 + 12 + 64 + 24 );
					Array( 32 );
					Array( 4 );
					Array( 16 );
					Array( 1 );
					reader.Skip( 12 );
					break;
				case 7: // compound
					reader.Skip( 12 + 24 + 4 );
					Array( 28 );
					Array( 64 );
					break;
				case 9: reader.Skip( 28 ); break; // moved
				case 10 or 11: reader.Skip( 12 ); break; // scaled, off centre
				case 12: Array( 1 ); break; // mesh
				case 13: // height field
					reader.Skip( 12 + 12 + 8 + 1 + 4 );
					Array( 16 );
					Array( 1 );
					Array( 1 );
					Array( 1 );
					reader.Skip( 4 );
					break;
				default: throw new InvalidDataException( $"a physics shape of kind {kind}" );
			}
		}

		public void Ragdoll()
		{
			for ( int joints = Few(); joints > 0; joints-- )
			{
				Array( 1 );
				reader.Skip( 4 );
				Array( 1 );
			}
			for ( int parts = Few(); parts > 0; parts-- )
			{
				reader.Skip( 12 + 16 + 12 + 12 + 8 + 2 + 4 + 7 * 4 + 1 + 4 + 68 );
				OwnShape();
				int filter = reader.I32();
				if ( filter != -1 && filter >= filters )
				{
					filters++;
					reader.Skip( 4 + 4 ); // its type, groups
					Array( 1 );
				}
				if ( reader.U8() != 0 ) Constraint();
			}
		}

		void OwnShape()
		{
			int id = reader.I32();
			if ( id == -1 || id < shapes ) return;
			Shape();
			shapes++;
			for ( int left = Few(); left > 0; left-- ) OwnShape();
			if ( Few() != 0 ) throw new InvalidDataException( "a ragdoll with materials" );
		}

		static uint Name( string name )
		{
			ulong hash = 0xCBF29CE484222325;
			foreach ( char letter in name ) hash = unchecked( (hash ^ letter) * 0x100000001B3 );
			return (uint)(hash ^ hash >> 32);
		}

		static readonly uint hinge = Name( "HingeConstraintSettings" ), point = Name( "PointConstraintSettings" ), swing = Name( "SwingTwistConstraintSettings" ), slider = Name( "SliderConstraintSettings" );

		void Constraint()
		{
			uint kind = (uint)reader.I32();
			reader.Skip( 1 + 16 );
			const int motor = 24;
			if ( kind == hinge ) reader.Skip( 72 + 12 + motor );
			else if ( kind == point ) reader.Skip( 12 );
			else if ( kind == swing ) reader.Skip( 72 + 20 + motor * 2 );
			else if ( kind == slider ) reader.Skip( 12 + 12 + motor );
			else throw new InvalidDataException( "a physics joint of an unknown kind" );
		}
	}

	/// <summary>Steps over a face rig ("RigLogic"), whose numbers are the other way round.</summary>
	sealed class FaceRigSkipper
	{
		readonly ObjectReader reader;
		public FaceRigSkipper( ObjectReader reader ) => this.reader = reader;

		int Count() => BinaryPrimitives.ReverseEndianness( reader.I32() );
		void Arrays( int size, int count ) { for ( ; count > 0; count-- ) reader.Skip( checked( Count() * size ) ); }

		void Table()
		{
			Arrays( 2, 3 );
			Arrays( 4, 4 );
			reader.Skip( 4 );
		}

		public void Skip()
		{
			reader.Skip( 4 );
			bool joints = reader.U8() != 0, shapes = reader.U8() != 0, maps = reader.U8() != 0;
			reader.Skip( 1 + 16 );
			Table();
			reader.Skip( 2 );
			Arrays( 2, 2 );
			Arrays( 4, 1 );
			if ( joints )
			{
				Arrays( 2, 3 );
				Arrays( 12, 1 );
				Arrays( 32, 1 );
			}
			Arrays( 4, 1 );
			for ( int lists = Count(); lists > 0; lists-- ) Arrays( 2, 1 );
			reader.Skip( 2 );
			if ( shapes ) Arrays( 2, 3 );
			if ( maps )
			{
				Arrays( 2, 1 );
				Table();
			}
		}
	}
}

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DecimaEngine.Formats
{
	/// <summary>An object's name in the game: 16 bytes.</summary>
	public readonly struct ObjectId : IEquatable<ObjectId>
	{
		public readonly ulong Low, High;
		public ObjectId( ulong low, ulong high ) => (Low, High) = (low, high);
		public bool Equals( ObjectId other ) => Low == other.Low && High == other.High;
		public override bool Equals( object other ) => other is ObjectId id && Equals( id );
		public override int GetHashCode() => (int)(Low ^ Low >> 32 ^ High ^ High >> 32);
		public override string ToString() => $"{Low:x16}{High:x16}";
	}

	/// <summary>Where a field points. Null in an object when it points nowhere.</summary>
	public sealed class Link
	{
		/// <summary>The target's name, when the file gives it.</summary>
		public ObjectId Id;

		/// <summary>The first game: the target's file without its extension, or null for the same file.</summary>
		public string Path;

		/// <summary>The second game: the target's group, and its place in it.</summary>
		public int Group = -1, Index = -1;
	}

	public enum FieldKind : byte { I8, U8, I16, U16, I32, U32, I64, U64, U128, F16, F32, F64, String, WideString, Hash, Vector72, Ref, StreamingRef, IdRef, Compound, Array, HashArray }

	public sealed class FieldType
	{
		public FieldKind Kind;
		/// <summary>What an array holds.</summary>
		public FieldType Item;
		public TypeInfo Compound;
	}

	public sealed class TypeInfo
	{
		public string Name;
		public ulong Hash;
		/// <summary>The type reads more after its fields, in a way of its own.</summary>
		public bool Binary;
		public string[] FieldNames;
		public FieldType[] Fields;
		readonly Dictionary<string, int> places = new Dictionary<string, int>();

		internal void Index() { for ( int i = 0; i < FieldNames.Length; i++ ) places[FieldNames[i]] = i; }
		public int Find( string field ) => places.TryGetValue( field, out int place ) ? place : -1;
		public override string ToString() => Name;
	}

	/// <summary>
	/// The layouts of a game's objects, from the tables tools/make_types.py makes. A type is worked out when first asked for:
	/// the second game has ten thousand.
	/// </summary>
	public sealed class TypeSet
	{
		readonly Dictionary<string, string> lines = new Dictionary<string, string>();
		readonly Dictionary<ulong, string> names = new Dictionary<ulong, string>();
		readonly Dictionary<string, TypeInfo> types = new Dictionary<string, TypeInfo>();

		public TypeSet( string packed )
		{
			using var source = new MemoryStream( Convert.FromBase64String( packed ) );
			using var inflate = new DeflateStream( source, CompressionMode.Decompress );
			using var reader = new StreamReader( inflate, Encoding.UTF8 );
			while ( reader.ReadLine() is { } line )
			{
				int bar = line.IndexOf( '|' );
				string name = line.Substring( 0, bar );
				lines[name] = line;
				if ( line[bar + 1] != '|' ) names[Convert.ToUInt64( line.Substring( bar + 1, 16 ), 16 )] = name;
			}
		}

		/// <summary>The type of an object by its hash, or null when it isn't in the tables.</summary>
		public TypeInfo Find( ulong hash )
		{
			lock ( types ) return names.TryGetValue( hash, out var name ) ? Get( name ) : null;
		}

		public TypeInfo Get( string name )
		{
			lock ( types )
			{
				if ( types.TryGetValue( name, out var type ) ) return type;
				if ( !lines.TryGetValue( name, out var line ) ) throw new InvalidDataException( $"No layout for type {name}" );
				var parts = line.Split( '|' );
				type = new TypeInfo { Name = name, Hash = parts[1].Length > 0 ? Convert.ToUInt64( parts[1], 16 ) : 0, Binary = parts[2] == "b" };
				types[name] = type;
				var fields = parts[3].Length > 0 ? parts[3].Split( ' ' ) : Array.Empty<string>();
				type.FieldNames = new string[fields.Length];
				type.Fields = new FieldType[fields.Length];
				for ( int i = 0; i < fields.Length; i++ )
				{
					int colon = fields[i].LastIndexOf( ':' );
					type.FieldNames[i] = fields[i].Substring( 0, colon );
					type.Fields[i] = Parse( fields[i].Substring( colon + 1 ) );
				}
				type.Index();
				return type;
			}
		}

		readonly Dictionary<string, FieldType> kinds = new Dictionary<string, FieldType>();

		FieldType Parse( string code )
		{
			if ( kinds.TryGetValue( code, out var known ) ) return known;
			var field = new FieldType();
			kinds[code] = field;
			switch ( code[0] )
			{
				case '[': field.Kind = FieldKind.Array; field.Item = Parse( code.Substring( 1 ) ); return field;
				case '{': field.Kind = FieldKind.HashArray; field.Item = Parse( code.Substring( 1 ) ); return field;
				case '@': field.Kind = FieldKind.Compound; field.Compound = Get( code.Substring( 1 ) ); return field;
			}
			field.Kind = code switch
			{
				"i8" => FieldKind.I8, "u8" => FieldKind.U8, "i16" => FieldKind.I16, "u16" => FieldKind.U16, "i32" => FieldKind.I32, "u32" => FieldKind.U32,
				"i64" => FieldKind.I64, "u64" => FieldKind.U64, "u128" => FieldKind.U128, "f16" => FieldKind.F16, "f32" => FieldKind.F32, "f64" => FieldKind.F64,
				"str" => FieldKind.String, "wstr" => FieldKind.WideString, "hash" => FieldKind.Hash, "vecn" => FieldKind.Vector72,
				"ref" => FieldKind.Ref, "sref" => FieldKind.StreamingRef, "uref" => FieldKind.IdRef,
				_ => throw new InvalidDataException( $"Unknown field kind {code}" ),
			};
			return field;
		}
	}

	/// <summary>
	/// An object, or part of one, as read. Whole numbers come as long, others as double, arrays of plain numbers as arrays of
	/// their type and other arrays as object[].
	/// </summary>
	public sealed class DecimaObject
	{
		public TypeInfo Type;
		public object[] Values;
		/// <summary>What the type read after its fields.</summary>
		public object Extra;
		/// <summary>The second game: its group and place in it.</summary>
		public int Group = -1, Index = -1;
		/// <summary>The first game: the file it is in.</summary>
		public CoreFile File;

		static readonly object[] None = Array.Empty<object>();

		public object this[string field] => Type.Find( field ) is >= 0 and var place ? Values[place] : null;
		public bool Has( string field ) => Type.Find( field ) >= 0;
		public long Int( string field, long otherwise = 0 ) => this[field] is long value ? value : otherwise;
		public float Float( string field, float otherwise = 0 ) => this[field] is double value ? (float)value : otherwise;
		public string String( string field ) => this[field] as string ?? "";
		public Link Link( string field ) => this[field] as Link;
		public DecimaObject Part( string field ) => this[field] as DecimaObject;
		public object[] List( string field ) => this[field] as object[] ?? None;
		public ObjectId Id => this["ObjectUUID"] is ObjectId id ? id : default;
		public override string ToString() => $"{Type?.Name} {Id}";
	}

	/// <summary>Reads objects field by field. What a pointer looks like and what follows the fields differ between the games.</summary>
	public abstract class ObjectReader
	{
		public byte[] Data;
		public int At;
		public int End;

		protected ObjectReader( byte[] data, int at, int end ) => (Data, At, End) = (data, at, end);

		public int Left => End - At;

		ReadOnlySpan<byte> Next( int count )
		{
			if ( count < 0 || count > End - At ) throw new InvalidDataException( $"An object reads {count} bytes where {End - At} are left" );
			var span = Data.AsSpan( At, count );
			At += count;
			return span;
		}

		public byte U8() => Next( 1 )[0];
		public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian( Next( 2 ) );
		public int I32() => BinaryPrimitives.ReadInt32LittleEndian( Next( 4 ) );
		public long I64() => BinaryPrimitives.ReadInt64LittleEndian( Next( 8 ) );
		public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian( Next( 8 ) );
		public ObjectId Id() => new ObjectId( U64(), U64() );
		public byte[] Bytes( int count ) => Next( count ).ToArray();
		public void Skip( int count ) => Next( count );

		public string String()
		{
			int length = I32();
			if ( length == 0 ) return "";
			Skip( 4 ); // checksum
			return Encoding.UTF8.GetString( Next( length ) );
		}

		protected abstract object ReadPointer( FieldKind kind );

		/// <summary>Reads what a type with <see cref="TypeInfo.Binary"/> has after its fields.</summary>
		protected abstract void ReadExtra( DecimaObject target );

		protected virtual void Finished( DecimaObject target ) { }

		public DecimaObject Read( TypeInfo type )
		{
			var target = new DecimaObject { Type = type, Values = new object[type.Fields.Length] };
			Fill( target );
			return target;
		}

		public void Fill( DecimaObject target )
		{
			var type = target.Type;
			for ( int i = 0; i < type.Fields.Length; i++ ) target.Values[i] = Read( type.Fields[i] );
			if ( type.Binary ) ReadExtra( target );
			Finished( target );
		}

		object Read( FieldType field )
		{
			switch ( field.Kind )
			{
				case FieldKind.I8: return (long)(sbyte)U8();
				case FieldKind.U8: return (long)U8();
				case FieldKind.I16: return (long)(short)U16();
				case FieldKind.U16: return (long)U16();
				case FieldKind.I32: return (long)I32();
				case FieldKind.U32: return (long)(uint)I32();
				case FieldKind.I64: return I64();
				case FieldKind.U64: return I64();
				case FieldKind.U128: return Id();
				case FieldKind.F16: return (double)BinaryPrimitives.ReadHalfLittleEndian( Next( 2 ) );
				case FieldKind.F32: return (double)BinaryPrimitives.ReadSingleLittleEndian( Next( 4 ) );
				case FieldKind.F64: return BinaryPrimitives.ReadDoubleLittleEndian( Next( 8 ) );
				case FieldKind.String: return String();
				case FieldKind.WideString: return Encoding.Unicode.GetString( Next( I32() * 2 ) );
				case FieldKind.Hash:
					if ( I32() != 4 ) throw new InvalidDataException( "A string hash of the wrong size" );
					return (long)(uint)I32();
				case FieldKind.Vector72: Skip( 72 * 4 ); return null;
				case FieldKind.Compound:
					// Names are read as one, being everywhere
					if ( field.Compound.Name == "GGUUID" ) return Id();
					return Read( field.Compound );
				case FieldKind.Array: return ReadArray( field.Item );
				case FieldKind.HashArray:
				{
					int count = Count( 4 );
					var items = new object[count];
					for ( int i = 0; i < count; i++ )
					{
						Skip( 4 );
						items[i] = Read( field.Item );
					}
					return items;
				}
				default: return ReadPointer( field.Kind );
			}
		}

		int Count( int least )
		{
			int count = I32();
			if ( count < 0 || (long)count * least > End - At ) throw new InvalidDataException( $"An array of {count} where {End - At} bytes are left" );
			return count;
		}

		object ReadArray( FieldType item )
		{
			switch ( item.Kind )
			{
				case FieldKind.U8 or FieldKind.I8: return Bytes( Count( 1 ) );
				case FieldKind.U16 or FieldKind.I16:
				{
					var items = new ushort[Count( 2 )];
					for ( int i = 0; i < items.Length; i++ ) items[i] = U16();
					return items;
				}
				case FieldKind.I32 or FieldKind.U32:
				{
					var items = new int[Count( 4 )];
					for ( int i = 0; i < items.Length; i++ ) items[i] = I32();
					return items;
				}
				case FieldKind.I64 or FieldKind.U64:
				{
					var items = new ulong[Count( 8 )];
					for ( int i = 0; i < items.Length; i++ ) items[i] = U64();
					return items;
				}
				case FieldKind.F32:
				{
					var items = new float[Count( 4 )];
					for ( int i = 0; i < items.Length; i++ ) items[i] = BinaryPrimitives.ReadSingleLittleEndian( Next( 4 ) );
					return items;
				}
				default:
				{
					// A type without fields takes no room
					var items = new object[Count( item.Kind == FieldKind.Compound && item.Compound.Fields.Length == 0 ? 0 : 1 )];
					for ( int i = 0; i < items.Length; i++ ) items[i] = Read( item );
					return items;
				}
			}
		}
	}
}

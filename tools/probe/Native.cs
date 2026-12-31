using System;
using System.IO;
using System.Runtime.InteropServices;

// The game's own Oodle, only to check ours against
static unsafe class NativeOodle
{
	static delegate* unmanaged<byte*, long, byte*, long, int, int, int, void*, long, void*, void*, void*, long, int, long> run;
	public static void Load( string game )
	{
		var library = NativeLibrary.Load( Path.Combine( game, "oo2core_7_win64.dll" ) );
		run = (delegate* unmanaged<byte*, long, byte*, long, int, int, int, void*, long, void*, void*, void*, long, int, long>)NativeLibrary.GetExport( library, "OodleLZ_Decompress" );
	}
	public static void Decompress( byte[] source, byte[] target )
	{
		fixed ( byte* s = source ) fixed ( byte* t = target )
		{
			long n = run( s, source.Length, t, target.Length, 1, 0, 0, null, 0, null, null, null, 0, 3 );
			if ( n != target.Length ) throw new InvalidDataException( $"Oodle gave {n} of {target.Length}" );
		}
	}
}
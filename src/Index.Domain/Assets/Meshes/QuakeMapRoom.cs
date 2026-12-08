using System.Globalization;
using System.Numerics;

namespace Index.Domain.Assets.Meshes;

// Patch geometry does not seal a map. Supply structural bounds for the BSP compiler.
internal sealed class QuakeMapRoom
{
  private Vector3 min = new( float.PositiveInfinity );
  private Vector3 max = new( float.NegativeInfinity );
  private float largestFloor;
  private Vector3 spawn;

  public void Include( Vector3 a, Vector3 b, Vector3 c )
  {
    min = Vector3.Min( min, Vector3.Min( a, Vector3.Min( b, c ) ) );
    max = Vector3.Max( max, Vector3.Max( a, Vector3.Max( b, c ) ) );
    var normal = Vector3.Cross( b - a, c - a );
    if ( normal.Z > largestFloor && normal.Z >= 0.8f * normal.Length() )
    {
      largestFloor = normal.Z;
      spawn = (a + b + c) / 3 + new Vector3( 0, 0, 48 );
    }
  }

  public void Finish( TextWriter writer, MeshExportFormat format )
  {
    const int padding = 96, wall = 16;
    var lo = new Vector3( MathF.Floor( min.X ), MathF.Floor( min.Y ), MathF.Floor( min.Z ) ) - new Vector3( padding );
    var hi = new Vector3( MathF.Ceiling( max.X ), MathF.Ceiling( max.Y ), MathF.Ceiling( max.Z ) ) + new Vector3( padding );
    var outerLo = lo - new Vector3( wall );
    var outerHi = hi + new Vector3( wall );
    Box( writer, format, outerLo, new Vector3( lo.X, outerHi.Y, outerHi.Z ) );
    Box( writer, format, new Vector3( hi.X, outerLo.Y, outerLo.Z ), outerHi );
    Box( writer, format, new Vector3( lo.X, outerLo.Y, outerLo.Z ), new Vector3( hi.X, lo.Y, outerHi.Z ) );
    Box( writer, format, new Vector3( lo.X, hi.Y, outerLo.Z ), new Vector3( hi.X, outerHi.Y, outerHi.Z ) );
    Box( writer, format, new Vector3( lo.X, lo.Y, outerLo.Z ), new Vector3( hi.X, hi.Y, lo.Z ) );
    Box( writer, format, new Vector3( lo.X, lo.Y, hi.Z ), new Vector3( hi.X, hi.Y, outerHi.Z ) );
    writer.WriteLine( "}" );

    if ( largestFloor == 0 )
      spawn = (min + max) * 0.5f;
    writer.WriteLine( "{" );
    writer.WriteLine( format == MeshExportFormat.Quake3Map
      ? "\"classname\" \"info_player_deathmatch\"" : "\"classname\" \"info_player_start\"" );
    writer.WriteLine( $"\"origin\" \"{Coords( spawn )}\"" );
    writer.WriteLine( "}" );
  }

  private static void Box( TextWriter writer, MeshExportFormat format, Vector3 lo, Vector3 hi )
  {
    writer.WriteLine( "{" );
    if ( format == MeshExportFormat.Quake4Map )
      writer.WriteLine( "brushDef3\n{" );
    Plane( Vector3.UnitX, hi, Vector3.UnitZ, Vector3.UnitY );
    Plane( -Vector3.UnitX, lo, Vector3.UnitY, Vector3.UnitZ );
    Plane( Vector3.UnitY, hi, Vector3.UnitX, Vector3.UnitZ );
    Plane( -Vector3.UnitY, lo, Vector3.UnitZ, Vector3.UnitX );
    Plane( Vector3.UnitZ, hi, Vector3.UnitY, Vector3.UnitX );
    Plane( -Vector3.UnitZ, lo, Vector3.UnitX, Vector3.UnitY );
    if ( format == MeshExportFormat.Quake4Map )
      writer.WriteLine( "}" );
    writer.WriteLine( "}" );

    void Plane( Vector3 n, Vector3 p, Vector3 u, Vector3 v )
    {
      if ( format == MeshExportFormat.Quake3Map )
        writer.WriteLine( $"( {Coords( p )} ) ( {Coords( p + u * 16 )} ) ( {Coords( p + v * 16 )} ) common/caulk 0 0 0 0.5 0.5 0 0 0" );
      else
        writer.WriteLine( string.Create( CultureInfo.InvariantCulture,
          $"( {Coords( n )} {-Vector3.Dot( n, p ):0.######} ) ( ( 0.03125 0 0 ) ( 0 0.03125 0 ) ) \"textures/common/caulk\"" ) );
    }
  }

  private static string Coords( Vector3 v ) => string.Create( CultureInfo.InvariantCulture,
    $"{v.X:0.######} {v.Y:0.######} {v.Z:0.######}" );
}

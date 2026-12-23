using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Index.Profiles.QuakeChampions.GameData;

internal sealed record LinkPoint( float[] Local, float[] World );
internal sealed record ItemClue( string Actor, string Evidence, float[] World );
internal sealed record NavLink( string Actor, string? MovementType, bool? IsEnabledAtoB, bool? IsEnabledBtoA,
  float? CostAtoB, float? CostBtoA, bool? ForceAlign, float[] Transform,
  LinkPoint? EdgeA1, LinkPoint? EdgeA2, LinkPoint? EdgeB1, LinkPoint? EdgeB2 );

internal static class QCNavLinks
{
  // CD_LIST stores names, world transforms and optional actor overrides in parallel arrays.
  public static List<NavLink> Read( Stream stream, List<ItemClue>? clues = null )
  {
    using var reader = new BinaryReader( stream );
    if ( !reader.ReadBytes( 11 ).AsSpan().SequenceEqual( "1SERcd_list"u8 ) )
      throw new InvalidDataException( "Expected a QC scene actor list." );
    stream.Position = 60;
    stream.Position = 64L + reader.ReadUInt32();
    int count = reader.ReadInt32();
    if ( count < 0 || count > (stream.Length - stream.Position) / 4 )
      throw new InvalidDataException( "Invalid QC actor count." );
    reader.ReadInt32();
    string String()
    {
      int length = reader.ReadInt32();
      if ( length < 0 || length > stream.Length - stream.Position )
        throw new InvalidDataException( "Invalid QC actor string length." );
      return Encoding.UTF8.GetString( reader.ReadBytes( length ) );
    }

    var names = new string[count];
    if ( !reader.ReadBoolean() ) throw new InvalidDataException( "Missing QC actor names." );
    for ( int i = 0; i < count; i++ ) names[i] = String();
    if ( reader.ReadByte() != 0 || !reader.ReadBoolean() ) throw new InvalidDataException( "Missing QC actor transforms." );
    var matrices = new float[count][];
    for ( int i = 0; i < count; i++ )
    {
      matrices[i] = new float[16];
      for ( int j = 0; j < 16; j++ ) matrices[i][j] = reader.ReadSingle();
    }
    if ( reader.ReadBoolean() )
      for ( int i = 0; i < count; i++ ) String(); // affixes
    var links = new List<NavLink>();
    int maskSize = (count + 7) / 8;
    var scriptMask = reader.ReadBoolean() ? reader.ReadBytes( maskSize ) : new byte[maskSize];
    if ( scriptMask.Length != maskSize ) throw new EndOfStreamException();
    for ( int i = 0; i < count; i++ )
    {
      string? evidence = names[i].Contains( "pickup", StringComparison.OrdinalIgnoreCase ) ? "pickup in actor name" : null;
      bool hasRecords = (scriptMask[i / 8] & (1 << (i % 8))) != 0;
      while ( hasRecords )
      {
        int kind = reader.ReadUInt16();
        int end = reader.ReadInt32();
        if ( kind == ushort.MaxValue ) break;
        if ( kind != 0 || end < stream.Position || end > stream.Length )
          throw new InvalidDataException( "Unsupported QC actor record." );
        var script = String();
        if ( stream.Position != end ) throw new InvalidDataException( "Unexpected QC actor record size." );
        if ( script.Contains( "ItemsPreset", StringComparison.Ordinal ) ) evidence = "ItemsPreset";
        else if ( script.Contains( "pickup", StringComparison.OrdinalIgnoreCase ) ) evidence ??= "pickup in actor properties";
        if ( script.Contains( "__type = \"nav_link_creator\"", StringComparison.Ordinal ) )
          links.Add( ReadLink( names[i], matrices[i], script ) );
      }
      if ( clues != null && evidence != null )
      {
        var position = matrices[i][12..15];
        if ( !position.All( float.IsFinite ) ) throw new InvalidDataException( "Invalid scene actor position." );
        clues.Add( new( names[i], evidence, position ) );
      }
    }
    return links;
  }

  private static NavLink ReadLink( string name, float[] matrix, string script )
  {
    var world = new Matrix4x4( matrix[0], matrix[1], matrix[2], matrix[3], matrix[4], matrix[5], matrix[6], matrix[7],
      matrix[8], matrix[9], matrix[10], matrix[11], matrix[12], matrix[13], matrix[14], matrix[15] );
    var properties = Regex.Matches( script, @"(?m)^\s*(\w+)[ \t]*=[ \t]*([^{}\r\n]+?)[ \t]*\r?$" )
      .ToLookup( m => m.Groups[1].Value, m => m.Groups[2].Value );
    bool? Boolean( string key ) => properties[key].FirstOrDefault() is string s ? bool.Parse( s ) : null;
    float? Cost( string key ) => properties[key].FirstOrDefault() is string s ? ParseNumber( s ) : null;
    var points = new Dictionary<string, LinkPoint>();
    foreach ( Match match in Regex.Matches( script, @"\b(edge[AB][12])\s*=\s*\{([^{}]*)\}" ) )
    {
      var components = Regex.Matches( match.Groups[2].Value, @"(?m)^\s*([xyz])\s*=\s*([-+.eE\d]+)" )
        .ToDictionary( m => m.Groups[1].Value, m => ParseNumber( m.Groups[2].Value ) );
      var local = new Vector3( components["x"], components["y"], components["z"] );
      var point = Vector3.Transform( local, world );
      points.Add( match.Groups[1].Value, new( [local.X, local.Y, local.Z], [point.X, point.Y, point.Z] ) );
    }
    return new( name, properties["botMovementLinkType"].FirstOrDefault()?.Trim( '"' ),
      Boolean( "isEnabledAtoB" ), Boolean( "isEnabledBtoA" ), Cost( "costAtoB" ), Cost( "costBtoA" ),
      Boolean( "forceAlign" ), matrix, points.GetValueOrDefault( "edgeA1" ), points.GetValueOrDefault( "edgeA2" ),
      points.GetValueOrDefault( "edgeB1" ), points.GetValueOrDefault( "edgeB2" ) );
  }

  private static float ParseNumber( string value ) => float.Parse( value, NumberStyles.Float, CultureInfo.InvariantCulture );
}

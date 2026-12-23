using System.Numerics;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Index.Profiles.QuakeChampions.GameData;

internal sealed record SceneActor( string Name, string? Type, string? Template, [property: JsonIgnore] float[] Transform )
{
  public float[] World => Transform[12..15];
  [JsonIgnore]
  public Matrix4x4 Matrix => new( Transform[0], Transform[1], Transform[2], Transform[3],
    Transform[4], Transform[5], Transform[6], Transform[7], Transform[8], Transform[9], Transform[10], Transform[11],
    Transform[12], Transform[13], Transform[14], Transform[15] );
}

internal sealed record SceneClass( string Name, string? Type, string? Template );
internal sealed record SceneBinding( string Target, string Template );

internal static class QCSceneLists
{
  // The byte count at 60 precedes a variable resource header. In 25461848
  // the actor and class counts are at 96, while sm_tpl_tbl starts at 64.
  internal static int ReadHeader( BinaryReader reader, ReadOnlySpan<byte> signature )
  {
    var stream = reader.BaseStream;
    if ( stream.Length < 68 || !reader.ReadBytes( signature.Length ).AsSpan().SequenceEqual( signature ) )
      throw new InvalidDataException( "Unexpected QC scene list header." );
    stream.Position = 60;
    long offset = 64L + reader.ReadUInt32();
    if ( offset > stream.Length - 4 ) throw new InvalidDataException( "Truncated QC resource header." );
    stream.Position = offset;
    int count = reader.ReadInt32();
    if ( count is < 0 or > 100_000 || count > (stream.Length - stream.Position) / 4 )
      throw new InvalidDataException( "Invalid QC scene entry count." );
    return count;
  }

  internal static string ReadString( BinaryReader reader )
  {
    int size = reader.ReadInt32();
    if ( size < 0 || size > reader.BaseStream.Length - reader.BaseStream.Position || size > 16 * 1024 * 1024 )
      throw new InvalidDataException( "Invalid QC scene string length." );
    return Encoding.UTF8.GetString( reader.ReadBytes( size ) );
  }

  // Top-level type only. Nested __type declarations describe effects and properties.
  private static readonly Regex ActorType = new( "(?m)^__type[ \\t]*=[ \\t]*\"([^\"\\r\\n]+)\"" );
  private static readonly Regex NameTpl = new( "(?m)^[ \\t]*nameTpl[ \\t]*=[ \\t]*\"([^\"\\r\\n]+)\"" );
  internal static string? TypeOf( string text ) => ActorType.Match( text ) is { Success: true } match ? match.Groups[1].Value : null;
  internal static string? TemplateOf( string text ) => NameTpl.Match( text ) is { Success: true } match ? match.Groups[1].Value : null;

  internal static SceneClass[] ReadClasses( Stream stream )
  {
    using var reader = new BinaryReader( stream );
    int count = ReadHeader( reader, "1SERclass_list"u8 );
    if ( reader.ReadInt32() != 2 || !reader.ReadBoolean() ) throw new InvalidDataException( "Missing QC class names." );
    var names = new string[count];
    for ( int i = 0; i < count; i++ ) names[i] = ReadString( reader );
    if ( !reader.ReadBoolean() ) throw new InvalidDataException( "Missing QC class descriptions." );
    var classes = new SceneClass[count];
    for ( int i = 0; i < count; i++ )
    {
      var properties = ReadString( reader );
      classes[i] = new( names[i], TypeOf( properties ), TemplateOf( properties ) );
    }
    return classes;
  }

  internal static SceneBinding[] ReadBindings( Stream stream )
  {
    using var reader = new BinaryReader( stream );
    int count = ReadHeader( reader, "1SERsm_tpl_tbl"u8 );
    var bindings = new SceneBinding[count];
    for ( int i = 0; i < count; i++ ) bindings[i] = new( ReadString( reader ), ReadString( reader ) );
    return bindings;
  }
}

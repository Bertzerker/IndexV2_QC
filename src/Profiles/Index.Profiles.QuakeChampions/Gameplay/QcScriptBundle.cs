using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Index.Profiles.QuakeChampions.Gameplay;

internal sealed record ScriptMember( string Name, int Slot, string Kind, string Type, int? EnumValue );
internal sealed record ScriptClass( string Name, string Base, bool IsEnum, ScriptMember[] Members );
internal sealed record ScriptModule( string Name, string[] Imports, ScriptClass[] Classes, string[] Symbols, ReadOnlyMemory<byte> Compiled )
{
  internal object Describe() => new { module = Name, imports = Imports, classes = Classes, symbols = Symbols,
    format = "SSLB", byteLength = Compiled.Length, sha256 = Convert.ToHexString( SHA256.HashData( Compiled.Span ) ),
    compiledSslbBase64 = Convert.ToBase64String( Compiled.Span ) };
}

internal static class QcScriptBundle
{
  internal static Dictionary<string, ReadOnlyMemory<byte>> Read( byte[] data )
  {
    var r = new GameDataReader( data );
    r.Expect( "S3DB"u8 );
    r.Read( 7 );
    int count = r.Count( 100000 );
    r.Read( 5 );
    string[] names = Enumerable.Range( 0, count ).Select( _ => r.String() ).ToArray();
    if ( r.Byte() != 1 ) throw new InvalidDataException( "Unsupported S3DB directory." );
    int[] sizes = Enumerable.Range( 0, count ).Select( _ => r.Count( data.Length ) ).ToArray();
    var modules = new Dictionary<string, ReadOnlyMemory<byte>>( StringComparer.Ordinal );
    for ( int i = 0; i < count; i++ ) modules.Add( names[i], r.Read( sizes[i] ) );
    if ( r.Remaining != 0 ) throw new InvalidDataException( "Trailing S3DB payload." );
    return modules;
  }

  private sealed record Wire( int Tag, ulong Number, ReadOnlyMemory<byte> Data );
  private static List<Wire> Fields( ReadOnlyMemory<byte> message )
  {
    var reader = new GameDataReader( message );
    var result = new List<Wire>();
    while ( reader.Remaining > 0 )
    {
      ulong key = reader.Varint();
      int wire = (int)(key & 7), tag = checked((int)(key >> 3));
      if ( tag == 0 ) throw new InvalidDataException( "Invalid SSLB field." );
      if ( wire == 0 ) result.Add( new( tag, reader.Varint(), default ) );
      else
      {
        int size = wire switch { 1 => 8, 2 => checked((int)reader.Varint()), 5 => 4,
          _ => throw new InvalidDataException( "Unsupported SSLB wire type." ) };
        result.Add( new( tag, 0, reader.Read( size ) ) );
      }
    }
    return result;
  }

  private static int Num( this List<Wire> fields, int tag, int fallback = -1 ) =>
    fields.FirstOrDefault( f => f.Tag == tag ) is { } field ? unchecked((int)field.Number) : fallback;
  private static List<Wire> Child( this List<Wire> fields, int tag ) =>
    fields.FirstOrDefault( f => f.Tag == tag ) is { } field ? Fields( field.Data ) : new();
  private static List<List<Wire>> Children( this List<Wire> fields, int tag ) =>
    fields.Where( f => f.Tag == tag ).Select( f => Fields( f.Data ) ).ToList();

  internal static ScriptModule Decode( string name, ReadOnlyMemory<byte> raw )
  {
    var reader = new GameDataReader( raw );
    reader.Expect( "SSLB"u8 ); reader.Read( 8 );
    int size = reader.Int();
    if ( size != reader.Remaining ) throw new InvalidDataException( "Invalid SSLB module length." );
    var root = Fields( reader.Read( size ) );
    var symbols = root.Where( f => f.Tag == 6 ).Select( f => Encoding.UTF8.GetString( f.Data.Span ) ).ToArray();
    string Symbol( int index ) => (uint)index < symbols.Length ? symbols[index] : "";
    var local = root.Children( 7 );
    var external = root.Child( 4 ).Children( 1 ).Select( f => Symbol( f.Num( 1 ) ) ).ToArray();
    var types = root.Children( 5 );
    string TypeName( int i, int depth = 0 )
    {
      if ( (uint)i >= types.Count || depth > 12 ) return "";
      var type = types[i];
      int idx = type.Num( 2 );
      switch ( type.Num( 1 ) )
      {
        case 1: return (uint)idx < local.Count ? Symbol( local[idx].Num( 1 ) ) : "";
        case 3: return (uint)idx < external.Length ? external[idx] : "";
        case 4:
          idx = type.Child( 9 ).Num( 1 );
          return (uint)idx < external.Length ? external[idx] : "";
        case 10:
          var generic = type.Child( 6 );
          return TypeName( generic.Num( 1 ), depth + 1 ) + "<" + TypeName( generic.Num( 3 ), depth + 1 ) + ">";
        default: return "";
      }
    }

    var classes = new List<ScriptClass>();
    foreach ( var cls in local )
    {
      var members = new List<ScriptMember>();
      foreach ( var field in cls.Children( 3 ) )
      {
        int kind = field.Num( 3 );
        string type = TypeName( field.Num( 4, field.Child( 8 ).Num( 1 ) ) );
        var literal = field.Child( 5 );
        int? enumValue = kind == 6 && literal.Num( 1 ) == 1 ? literal.Num( 2 ) : null;
        string label = kind switch { 2 => "method", 3 => "event", 4 or 5 => "field", 6 => "constant", _ => $"member-{kind}" };
        members.Add( new( Symbol( field.Num( 1 ) ), field.Num( 2 ), label, type, enumValue ) );
      }
      classes.Add( new( Symbol( cls.Num( 1 ) ), TypeName( cls.Num( 2 ) ), cls.Num( 10 ) == 1, members.ToArray() ) );
    }
    return new( name, root.Where( f => f.Tag == 2 ).Select( f => Symbol( unchecked((int)f.Number) ) ).ToArray(),
      classes.ToArray(), symbols, raw );
  }
}

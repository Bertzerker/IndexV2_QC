using System.Buffers.Binary;
using System.Text;

namespace Index.Profiles.QuakeChampions.Gameplay;

// BIND stores one schema per class, then a link directory of object IDs. A field
// inherits its name and type from the matching SSL class slot, including base classes.
internal sealed class QcGameplayBindings
{
  private static readonly byte[] RecordEnd = { 0xae, 0xee, 0xef, 0xec };
  private static readonly byte[] FieldEnd = { 0xcc, 0xee, 0xff, 0xef };
  private readonly byte[] _data;
  private readonly int[] _offsets;
  private readonly Dictionary<string, int[]> _slots = new( StringComparer.Ordinal );
  private readonly IReadOnlyDictionary<string, ScriptClass> _classes;
  private readonly Dictionary<int, object> _resolved = new();

  internal QcGameplayBindings( byte[] data, IReadOnlyDictionary<string, ScriptClass> classes )
  {
    _data = data; _classes = classes;
    var r = new GameDataReader( data );
    int types = r.Count( 50000 );
    for ( int i = 0; i < types; i++ )
    {
      string name = r.String();
      var slots = new int[r.Count( 4096 )];
      for ( int j = 0; j < slots.Length; j++ ) slots[j] = r.Int();
      r.Read( checked( 4 * r.Count( 4096 ) ) );
      _slots[name] = slots;
    }
    r.Expect( RecordEnd ); r.Expect( new byte[] { 1, 0 } );
    int end = r.Int();
    int count = r.Count( 2_000_000 ), groups = r.Count( 4096 );
    for ( int i = 0; i < groups; i++ ) SkipRecord( r, end );
    r.Expect( RecordEnd );
    _offsets = new int[count];
    for ( int i = 0; i < count; i++ )
    {
      _offsets[i] = r.Position;
      SkipRecord( r, end );
    }
    if ( r.Position != end ) throw new InvalidDataException( "Invalid BIND object directory." );
    r.Expect( RecordEnd );
    if ( r.Remaining != 0 ) throw new InvalidDataException( "Trailing BIND data." );
  }

  private static void SkipRecord( GameDataReader r, int end )
  {
    r.Read( 2 );
    int next = r.Int();
    if ( next < r.Position || next > end || next - r.Position > r.Remaining )
      throw new InvalidDataException( "Invalid BIND record offset." );
    r.Position = next;
  }

  // Simple values and enum records use a different header. Only consider known
  // typed objects by their length-prefixed UTF-8 class name at the record boundary.
  internal IEnumerable<int> ObjectsOfType( string type )
  {
    var name = Encoding.UTF8.GetBytes( type );
    for ( int i = 0; i < _offsets.Length; i++ )
    {
      int pos = _offsets[i] + 6;
      if ( pos + 4 + name.Length <= _data.Length &&
           BinaryPrimitives.ReadInt32LittleEndian( _data.AsSpan( pos ) ) == name.Length &&
           _data.AsSpan( pos + 4, name.Length ).SequenceEqual( name ) ) yield return i;
    }
  }

  private (string Type, int[] Slots, ReadOnlyMemory<byte> Values) ReadHeader( int id, bool pickup = false )
  {
    if ( (uint)id >= _offsets.Length ) throw new InvalidDataException( $"Invalid BIND object ID {id}." );
    int start = _offsets[id];
    int end = BinaryPrimitives.ReadInt32LittleEndian( _data.AsSpan( start + 2 ) );
    var r = new GameDataReader( _data.AsMemory( start + 6, end - start - 6 ) );
    string type = r.String();
    if ( !_slots.TryGetValue( type, out var slots ) ) throw new InvalidDataException( $"Unknown BIND class {type}." );
    int count = r.Count( 4096 );
    r.Read( count ); r.Expect( RecordEnd );
    // Pickup actor overrides may have two extra flags and a component trailer.
    // Do not change the strict layout used for the fully resolved preset records.
    if ( r.Int() != slots.Length || (count != slots.Length && !(pickup && count == slots.Length + 2)) )
      throw new InvalidDataException( $"BIND slot mismatch for {type}." );
    var values = r.Read( r.Remaining - RecordEnd.Length );
    r.Expect( RecordEnd );
    return (type, slots, values);
  }

  private static ReadOnlyMemory<byte> NextField( ref ReadOnlyMemory<byte> values )
  {
    int length = values.Span.IndexOf( FieldEnd );
    if ( length < 0 ) throw new InvalidDataException( "Missing BIND field delimiter." );
    var field = values[..length];
    values = values[(length + FieldEnd.Length)..];
    return field;
  }

  internal sealed record PickupTemplate( int ObjectId, string Type, string Field, string Value );

  // Build 25461848. Read only the two known string slots from descriptor metadata.
  // A component trailer is never interpreted as a coordinate or another field.
  internal IEnumerable<PickupTemplate> PickupTemplates()
  {
    foreach ( var type in _slots.Keys.Order( StringComparer.Ordinal ) )
    {
      bool spawner = type is "PickupSpawnerBase" or "PickupSpawnerSmall" or "PickupSpawnerBig";
      if ( !spawner && !(type.StartsWith( "PickupItem", StringComparison.Ordinal ) &&
        type.EndsWith( "Client", StringComparison.Ordinal )) ) continue;
      int label = spawner ? 41 : 104;
      if ( !_slots[type].Contains( label ) ) continue;
      foreach ( int id in ObjectsOfType( type ) )
      {
        var (_, slots, values) = ReadHeader( id, pickup: true );
        foreach ( int slot in slots )
        {
          var field = NextField( ref values );
          if ( slot != label ) continue;
          var reader = new GameDataReader( field );
          string value = reader.String();
          if ( reader.Remaining != 0 || value.Length > 128 || value.Any( char.IsControl ) )
            throw new InvalidDataException( $"Invalid pickup label for {type}." );
          yield return new( id, type, spawner ? "pickupItem" : "backendId", value );
          break;
        }
      }
    }
  }

  private (string Type, Dictionary<string, (string Type, ReadOnlyMemory<byte> Raw)> Fields) ReadObject( int id )
  {
    var (type, slots, values) = ReadHeader( id );
    var members = new Dictionary<int, ScriptMember>();
    string current = type;
    for ( int depth = 0; depth < 32 && _classes.TryGetValue( current, out var cls ); depth++ )
    {
      foreach ( var member in cls.Members ) members.TryAdd( member.Slot, member );
      if ( current == cls.Base ) break;
      current = cls.Base;
    }
    var result = new Dictionary<string, (string, ReadOnlyMemory<byte>)>();
    foreach ( int slot in slots )
    {
      members.TryGetValue( slot, out var member );
      result.Add( member?.Name ?? $"slot{slot}", (member?.Type ?? "", NextField( ref values )) );
    }
    if ( !values.IsEmpty ) throw new InvalidDataException( "Unexpected BIND fields." );
    return (type, result);
  }

  internal Dictionary<string, int> References( int id, string field )
  {
    var raw = ReadObject( id ).Fields[field].Raw;
    var r = new GameDataReader( raw );
    int count = r.Count( 100000 );
    var refs = new Dictionary<string, int>();
    for ( int i = 0; i < count; i++ ) refs.Add( r.String(), r.Int() );
    if ( r.Remaining != 0 ) throw new InvalidDataException( "Invalid BIND reference dictionary." );
    return refs;
  }

  internal object? DecodeField( int id, string name )
  {
    var field = ReadObject( id ).Fields[name];
    return DecodeField( field.Type, field.Raw, new HashSet<int>() );
  }

  internal object Resolve( int id ) => Resolve( id, new HashSet<int>() );

  private object Resolve( int id, HashSet<int> route )
  {
    if ( _resolved.TryGetValue( id, out var cached ) ) return cached;
    if ( route.Count > 64 || !route.Add( id ) ) return new { objectRef = id };
    var (type, fields) = ReadObject( id );
    var result = new Dictionary<string, object?> { ["class"] = type, ["objectId"] = id };
    foreach ( var (name, field) in fields ) result[name] = DecodeField( field.Type, field.Raw, route );
    route.Remove( id );
    _resolved.Add( id, result );
    return result;
  }

  private object? DecodeField( string type, ReadOnlyMemory<byte> bytes, HashSet<int> route )
  {
    if ( type == "" || !CanRead( type ) )
      return new { declaredType = type, encodedBase64 = Convert.ToBase64String( bytes.Span ) };
    var r = new GameDataReader( bytes );
    object? value = ReadValue( type, r, route );
    if ( r.Remaining != 0 ) throw new InvalidDataException( $"Unexpected bytes in {type} field." );
    return value;
  }

  private bool CanRead( string type ) => type is "bool" or "int" or "float" or "string" ||
    _classes.ContainsKey( type ) || _slots.ContainsKey( type ) ||
    ((type.StartsWith( "array<" ) || type.StartsWith( "dict<" )) && type.EndsWith( '>' ) &&
      CanRead( type[(type.IndexOf( '<' ) + 1)..^1] ));

  private object? ReadValue( string type, GameDataReader r, HashSet<int> route )
  {
    switch ( type )
    {
      case "bool": return r.Byte() switch { 0 => false, 1 => true, _ => throw new InvalidDataException( "Invalid BIND boolean." ) };
      case "int": return r.Int();
      case "float": return r.Float();
      case "string": return r.String();
    }
    if ( type.StartsWith( "array<" ) || type.StartsWith( "dict<" ) )
    {
      int count = r.Count( 100000 );
      string element = type[(type.IndexOf( '<' ) + 1)..^1];
      if ( type.StartsWith( "array<" ) )
      {
        var items = new object?[count];
        for ( int i = 0; i < count; i++ ) items[i] = ReadValue( element, r, route );
        return items;
      }
      var dictionary = new Dictionary<string, object?>();
      for ( int i = 0; i < count; i++ ) dictionary.Add( r.String(), ReadValue( element, r, route ) );
      return dictionary;
    }
    int number = r.Int();
    if ( _classes.TryGetValue( type, out var cls ) && cls.IsEnum )
      return cls.Members.FirstOrDefault( m => m.EnumValue == number )?.Name is { } enumName ? enumName : number;
    return number == -1 ? null : Resolve( number, route );
  }
}

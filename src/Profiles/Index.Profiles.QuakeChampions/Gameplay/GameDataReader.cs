using System.Buffers.Binary;
using System.Text;

namespace Index.Profiles.QuakeChampions.Gameplay;

// All sizes and offsets in the QC descriptor and SSL bundle formats are little endian.
internal sealed class GameDataReader( ReadOnlyMemory<byte> data )
{
  internal int Position { get; set; }
  internal int Remaining => data.Length - Position;
  internal ReadOnlyMemory<byte> Read( int size )
  {
    if ( size < 0 || size > Remaining ) throw new InvalidDataException( "Truncated QC gameplay record." );
    var result = data.Slice( Position, size );
    Position += size;
    return result;
  }

  internal byte Byte() => Read( 1 ).Span[0];
  internal int Int() => BinaryPrimitives.ReadInt32LittleEndian( Read( 4 ).Span );
  internal float Float() => BinaryPrimitives.ReadSingleLittleEndian( Read( 4 ).Span );
  internal int Count( int limit )
  {
    int value = Int();
    if ( value < 0 || value > limit ) throw new InvalidDataException( "Invalid QC gameplay count." );
    return value;
  }
  internal string String() => Encoding.UTF8.GetString( Read( Count( Remaining ) ).Span );
  internal void Expect( ReadOnlySpan<byte> expected )
  {
    if ( !Read( expected.Length ).Span.SequenceEqual( expected ) )
      throw new InvalidDataException( "Invalid QC gameplay record marker." );
  }
  internal ulong Varint()
  {
    ulong value = 0;
    for ( int shift = 0; shift < 64; shift += 7 )
    {
      byte part = Byte();
      if ( shift == 63 && part > 1 ) break;
      value |= (ulong)(part & 127) << shift;
      if ( part < 128 ) return value;
    }
    throw new InvalidDataException( "Invalid protobuf integer." );
  }
}

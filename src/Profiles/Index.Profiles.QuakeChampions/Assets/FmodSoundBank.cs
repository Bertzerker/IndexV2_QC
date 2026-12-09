using System.Buffers.Binary;
using System.Text;

namespace Index.Profiles.QuakeChampions.Assets;

internal static class FmodSoundBank
{
  // Read only RIFF/FSB5 metadata. The encoded waveform data may be hundreds
  // of megabytes and is not needed to show the sample list.
  internal readonly record struct Section( long Offset, long Length, int FirstSample, int SampleCount );

  internal static List<string> ReadSampleNames( Stream bank, List<Section>? sections = null )
  {
    using var reader = new BinaryReader( bank, Encoding.UTF8, leaveOpen: true );
    if ( reader.ReadUInt32() != 0x46464952 ) // RIFF
      throw new InvalidDataException( "Missing RIFF header." );
    long riffEnd = 8L + reader.ReadUInt32();
    if ( riffEnd < 12 || riffEnd > bank.Length || reader.ReadUInt32() != 0x20564546 ) // FEV
      throw new InvalidDataException( "Invalid FMOD bank header." );

    var samples = new List<string>();
    while ( bank.Position + 8 <= riffEnd )
    {
      var chunkId = reader.ReadUInt32();
      long chunkSize = reader.ReadUInt32();
      long chunkEnd = bank.Position + chunkSize;
      if ( chunkEnd > riffEnd )
        throw new InvalidDataException( "Truncated FMOD chunk." );
      if ( chunkId == 0x20444E53 ) // SND
        ReadSampleTable( reader, chunkEnd, samples, sections );
      bank.Position = chunkEnd + (chunkSize & 1);
    }
    return samples;
  }

  private static void ReadSampleTable( BinaryReader reader, long chunkEnd, List<string> samples, List<Section>? sections )
  {
    var stream = reader.BaseStream;
    // The FSB payload follows up to 31 zero bytes of alignment padding.
    long header = stream.Position;
    long limit = Math.Min( header + 32, chunkEnd - 3 );
    while ( header < limit && reader.ReadByte() == 0 )
      header++;
    stream.Position = header;
    if ( header + 24 > chunkEnd || reader.ReadUInt32() != 0x35425346 ) // FSB5
      throw new InvalidDataException( "Unsupported sound payload." );

    var version = reader.ReadUInt32();
    if ( version > 1 )
      throw new InvalidDataException( $"Unsupported FSB5 version {version}." );
    var count = reader.ReadUInt32();
    var headerSize = reader.ReadUInt32();
    var namesSize = reader.ReadUInt32();
    var dataSize = reader.ReadUInt32();
    long namesStart = header + (version == 0 ? 64 : 60) + headerSize;
    if ( count > 100_000 || samples.Count + count > 100_000 ||
         namesSize > 16 * 1024 * 1024 || namesStart + namesSize + dataSize > chunkEnd ||
         (namesSize > 0 && namesSize < count * 4L) )
      throw new InvalidDataException( "Invalid FSB5 sample table." );

    sections?.Add( new( header, namesStart + namesSize + dataSize - header, samples.Count, (int)count ) );
    stream.Position = namesStart;
    var names = reader.ReadBytes( (int)namesSize );
    for ( int index = 0; index < count; index++ )
    {
      string name = string.Empty;
      if ( names.Length > 0 )
      {
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian( names.AsSpan( index * 4 ) );
        if ( offset < count * 4L || offset >= names.Length )
          throw new InvalidDataException( "Invalid FSB5 sample name offset." );
        int end = Array.IndexOf( names, (byte)0, (int)offset );
        if ( end < 0 )
          throw new InvalidDataException( "Unterminated FSB5 sample name." );
        name = Encoding.UTF8.GetString( names, (int)offset, end - (int)offset );
      }
      samples.Add( string.IsNullOrEmpty( name ) ? $"Sample {samples.Count + 1}" : name );
    }
  }
}

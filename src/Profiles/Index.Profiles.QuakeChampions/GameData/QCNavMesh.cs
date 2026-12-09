using System.Security.Cryptography;

namespace Index.Profiles.QuakeChampions.GameData;

internal sealed record NavFace( int FirstEdge, int EdgeCount, int ClusterIndex, int FaceData );
internal sealed record NavEdge( int StartVertex, int EndVertex, int OppositeEdge, int OppositeFace, int Flags, int EdgeData );
internal sealed record QCNavMesh( float[][] Vertices, NavFace[] Faces, NavEdge[] Edges, float[] BoundsMin, float[] BoundsMax )
{
  // The Havok 2014 binary tagfile embeds its type definitions before the object.
  // All supported maps use this schema. A different schema needs its own reader.
  private const int SchemaBytes = 792;
  private const string SchemaHash = "C8FDE02E963986F191A211DDC12B470601F031F86C19AAF00E1893615E422EC2";

  public static QCNavMesh Read( Stream stream )
  {
    using var reader = new BinaryReader( stream );
    if ( !reader.ReadBytes( 6 ).AsSpan().SequenceEqual( "1SERai"u8 ) )
      throw new InvalidDataException( "Expected a QC AI navigation resource." );
    stream.Position = 60;
    var resourceHeaderSize = reader.ReadUInt32();
    stream.Position = 64L + resourceHeaderSize + 14;
    var blockLength = reader.ReadUInt32();
    var blockEnd = stream.Position + blockLength;
    if ( blockLength < SchemaBytes || blockEnd > stream.Length ||
      Convert.ToHexString( SHA256.HashData( reader.ReadBytes( SchemaBytes ) ) ) != SchemaHash )
      throw new InvalidDataException( "Unsupported Havok navigation mesh schema." );

    int Integer()
    {
      uint value = 0;
      for ( var shift = 0; shift <= 28; shift += 7 )
      {
        var b = reader.ReadByte();
        if ( shift == 28 && (b & 0xF0) != 0 ) break;
        value |= (uint)(b & 127) << shift;
        if ( b < 128 ) return (value & 1) != 0 ? -(int)(value >> 1) : (int)(value >> 1);
      }
      throw new InvalidDataException( "Invalid Havok packed integer." );
    }

    void Expect( bool condition )
    {
      if ( !condition ) throw new InvalidDataException( $"Invalid navigation mesh at byte {stream.Position}." );
    }
    int Count( int minimumBytesPerRecord )
    {
      int count = Integer();
      Expect( count > 0 && count <= (blockEnd - stream.Position) / minimumBytesPerRecord );
      return count;
    }
    int[] Column( int count )
    {
      Expect( Integer() == 4 );
      var values = new int[count];
      for ( int i = 0; i < count; i++ ) values[i] = Integer();
      return values;
    }
    float[] Vector()
    {
      var xyz = new[] { reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() };
      Expect( float.IsFinite( reader.ReadSingle() ) && xyz.All( float.IsFinite ) );
      return xyz;
    }

    Expect( reader.ReadUInt32() == 0x05EE0608 );
    var faceCount = Count( 4 );
    var mask = reader.ReadByte();
    Expect( mask is 0x36 or 0x37 );
    var firstEdges = (mask & 1) == 1 ? Column( faceCount ) : new int[faceCount];
    Column( faceCount ); // startUserEdgeIndex
    var lengths = Column( faceCount );
    var clusters = Column( faceCount );
    Column( faceCount ); // padding

    var edgeCount = Count( 5 );
    Expect( reader.ReadByte() == 0x1F );
    var starts = Column( edgeCount );
    var ends = Column( edgeCount );
    var oppositeEdges = Column( edgeCount );
    var oppositeFaces = Column( edgeCount );
    var flags = reader.ReadBytes( edgeCount );
    Expect( flags.Length == edgeCount );
    var vertexCount = Count( 16 );
    Expect( Integer() == 4 );
    var vertices = new float[vertexCount][];
    for ( int i = 0; i < vertices.Length; i++ ) vertices[i] = Vector();

    Expect( Integer() == faceCount );
    var faceData = Column( faceCount );
    Expect( Integer() == edgeCount );
    var edgeData = Column( edgeCount );
    Expect( Integer() == 1 && Integer() == 1 && reader.ReadByte() == 3 );
    var min = Vector();
    var max = Vector();
    Expect( reader.ReadByte() == 14 && stream.Position == blockEnd );

    var faces = new NavFace[faceCount];
    var edges = new NavEdge[edgeCount];
    for ( int f = 0; f < faceCount; f++ )
    {
      int start = firstEdges[f], count = lengths[f];
      Expect( count >= 3 && start >= 0 && (long)start + count <= edgeCount );
      faces[f] = new( start, count, clusters[f], faceData[f] );
      for ( int offset = 0; offset < count; offset++ )
      {
        int i = start + offset, opposite = oppositeEdges[i], neighbor = oppositeFaces[i];
        Expect( (uint)starts[i] < vertexCount && ends[i] == starts[start + (offset + 1) % count] );
        Expect( opposite == -1 ? neighbor == -1 : (uint)opposite < edgeCount &&
          (uint)neighbor < faceCount && oppositeEdges[opposite] == i && oppositeFaces[opposite] == f );
        Expect( edges[i] is null );
        edges[i] = new( starts[i], ends[i], opposite, neighbor, flags[i], edgeData[i] );
      }
    }
    Expect( edges.All( e => e is not null ) );
    return new( vertices, faces, edges, min, max );
  }
}

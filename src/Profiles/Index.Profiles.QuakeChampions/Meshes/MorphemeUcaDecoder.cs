using System.Buffers.Binary;
using Assimp;

namespace Index.Profiles.QuakeChampions.Meshes;

internal static class MorphemeUcaDecoder
{
  public static Animation Decode( ReadOnlyMemory<byte> data, string fileName, IReadOnlyList<string> channelNames, Scene scene )
  {
    void Check( bool valid )
    {
      if ( !valid ) throw new InvalidDataException( $"Invalid UCA animation layout in {fileName}." );
    }
    int Int( int offset ) => BinaryPrimitives.ReadInt32LittleEndian( data.Span.Slice( offset, 4 ) );
    int Offset( int field, int origin = 0 )
    {
      var value = BinaryPrimitives.ReadUInt64LittleEndian( data.Span.Slice( field, 8 ) );
      Check( value <= (ulong)(data.Length - origin) );
      return origin + (int)value;
    }
    float Float( int offset )
    {
      float value = BinaryPrimitives.ReadSingleLittleEndian( data.Span.Slice( offset, 4 ) );
      Check( float.IsFinite( value ) );
      return value;
    }
    Vector3D Position( int offset ) => new( Float( offset ), Float( offset + 4 ), Float( offset + 8 ) );

    Check( data.Length >= 0x90 && Int( 4 ) == 4 );
    var seconds = Float( 0x18 );
    var rate = Float( 0x1C );
    int section = Offset( 0x20 ), count = Int( 0x28 ), stride = Int( 0x2C ), positionCount = Int( 0x38 );
    Check( section <= data.Length - 48 && count > 0 && stride == ((count + 3L) & ~3L) &&
      positionCount >= 0 && positionCount <= count );
    int frames = Int( section );
    Check( frames > 0 && rate > 0 && seconds >= 0 && Math.Abs( seconds * rate - frames + 1 ) < 0.01 &&
      Int( section + 4 ) == stride && Int( section + 16 ) == positionCount );
    int staticPositions = Offset( 0x40 ), positionIndices = Offset( 0x50 );
    int rotations = Offset( section + 8, section ), positions = Offset( section + 24, section );
    int scalarTracks = Offset( section + 40, section );
    Check( staticPositions + 16L * count <= section && positionIndices + 2L * positionCount <= section &&
      rotations + (long)frames * stride * 16 == positions &&
      positions + (long)frames * positionCount * 16 == scalarTracks );

    var sampled = new Dictionary<int, int>();
    for ( int i = 0; i < positionCount; i++ )
    {
      int channel = BinaryPrimitives.ReadUInt16LittleEndian( data.Span.Slice( positionIndices + i * 2, 2 ) );
      Check( channel < count && sampled.TryAdd( channel, i ) );
    }

    var clip = new Animation { Name = Path.GetFileNameWithoutExtension( fileName ), DurationInTicks = frames - 1, TicksPerSecond = rate };
    var boundNames = new HashSet<string>( StringComparer.Ordinal );
    // UCA slot zero holds the world transform. The first NMB animation channel uses slot one.
    for ( int slot = 1; slot < count && slot <= channelNames.Count; slot++ )
    {
      var name = channelNames[slot-1];
      if ( string.IsNullOrEmpty( name ) ) continue;
      var node = scene.RootNode.FindNode( name );
      if ( node is null || !boundNames.Add( name ) ) throw new InvalidDataException( $"Unresolved UCA rig node {name}." );
      var track = new NodeAnimationChannel { NodeName = name };
      node.Transform.Decompose( out var scale, out _, out _ );
      track.ScalingKeys.Add( new VectorKey( 0, scale ) );
      bool moving = sampled.TryGetValue( slot, out int positionChannel );
      if ( !moving ) track.PositionKeys.Add( new VectorKey( 0, Position( staticPositions + slot * 16 ) ) );
      for ( int frame = 0; frame < frames; frame++ )
      {
        int q = rotations + (frame * stride + slot) * 16;
        var xyz = Position( q );
        var rotation = new Quaternion( Float( q + 12 ), xyz.X, xyz.Y, xyz.Z );
        var lengthSquared = xyz.X * xyz.X + xyz.Y * xyz.Y + xyz.Z * xyz.Z + rotation.W * rotation.W;
        Check( Math.Abs( lengthSquared - 1 ) < 0.01f );
        track.RotationKeys.Add( new QuaternionKey( frame, rotation ) );
        if ( moving ) track.PositionKeys.Add( new VectorKey( frame, Position( positions + (frame * positionCount + positionChannel) * 16 ) ) );
      }
      clip.NodeAnimationChannels.Add( track );
    }
    if ( clip.NodeAnimationChannelCount == 0 ) throw new InvalidDataException( $"No mapped UCA animation channels in {fileName}." );
    return clip;
  }
}

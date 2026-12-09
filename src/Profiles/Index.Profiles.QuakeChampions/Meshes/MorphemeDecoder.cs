using System.Buffers.Binary;
using Assimp;
using V3 = System.Numerics.Vector3;
using Quat = System.Numerics.Quaternion;

namespace Index.Profiles.QuakeChampions.Meshes;

internal static class MorphemeDecoder
{
  internal static Animation Decode( ReadOnlyMemory<byte> data, string fileName, IReadOnlyList<string> channelNames, Scene scene )
  {
    if ( data.Length < 8 ) throw new InvalidDataException( "Truncated Morpheme animation." );
    return BinaryPrimitives.ReadInt32LittleEndian( data.Span[4..] ) switch
    {
      2 => new Nsa( data, fileName ).Decode( channelNames, scene ),
      4 => MorphemeUcaDecoder.Decode( data, fileName, channelNames, scene ),
      _ => throw new InvalidDataException( $"Unsupported Morpheme animation in {fileName}." )
    };
  }

  private readonly record struct Quantization( V3 Offset, V3 Scale )
  {
    internal V3 Expand( V3 sample ) => Offset + Scale * sample;
  }

  // QC NSA stores a single sampled section and separate static channels. The third
  // group in each section contains scalar/user channels, independent of the skeletal rig.
  private sealed class Nsa( ReadOnlyMemory<byte> data, string fileName )
  {
    private void Check( bool valid )
    {
      if ( !valid ) throw new InvalidDataException( $"Invalid NSA animation layout in {fileName}." );
    }
    private ReadOnlySpan<byte> Bytes( int offset, int length )
    {
      Check( offset >= 0 && length >= 0 && offset <= data.Length - length );
      return data.Span.Slice( offset, length );
    }
    private int Int( int offset ) => BinaryPrimitives.ReadInt32LittleEndian( Bytes( offset, 4 ) );
    private ushort U16( int offset ) => BinaryPrimitives.ReadUInt16LittleEndian( Bytes( offset, 2 ) );
    private float Float( int offset )
    {
      float value = BinaryPrimitives.ReadSingleLittleEndian( Bytes( offset, 4 ) );
      Check( float.IsFinite( value ) ); return value;
    }
    private int Offset( int field, int origin = 0 )
    {
      ulong value = BinaryPrimitives.ReadUInt64LittleEndian( Bytes( field, 8 ) );
      Check( value <= (ulong)(data.Length - origin) );
      return value == 0 ? 0 : checked( origin + (int)value );
    }
    private V3 Vector( int p ) => new( Float( p ), Float( p + 4 ), Float( p + 8 ) );
    private Quantization Quant( int p ) => new( Vector( p ), Vector( p + 12 ) );
    private V3 ShortVector( int p ) => new( U16( p ), U16( p + 2 ), U16( p + 4 ) );

    internal Animation Decode( IReadOnlyList<string> names, Scene scene )
    {
      Check( data.Length >= 0xC0 );
      float seconds = Float( 0x18 ), rate = Float( 0x1C );
      int count = Int( 0x20 );
      Check( count is > 0 and <= 4096 && rate > 0 && seconds >= 0 && seconds * rate < 1_000_000 );
      int intervals = checked((int)Math.Round( seconds * rate ));
      var clip = new Animation { Name = Path.GetFileNameWithoutExtension( fileName ), TicksPerSecond = rate, DurationInTicks = intervals };
      var tracks = new NodeAnimationChannel?[count];
      var bound = new HashSet<string>( StringComparer.Ordinal );
      for ( int i = 0; i < Math.Min( count, names.Count ); i++ )
      {
        if ( string.IsNullOrEmpty( names[i] ) || !bound.Add( names[i] ) ) continue;
        var node = scene.RootNode.FindNode( names[i] );
        if ( node == null ) continue;
        var track = new NodeAnimationChannel { NodeName = node.Name };
        node.Transform.Decompose( out var scale, out _, out _ );
        track.ScalingKeys.Add( new VectorKey( 0, scale ) );
        tracks[i] = track;
        clip.NodeAnimationChannels.Add( track );
      }
      Check( clip.NodeAnimationChannelCount > 0 );

      int fixedBlock = Offset( 0xA0 ), section = Offset( 0xA8 );
      if ( fixedBlock != 0 )
      {
        ReadStatic( false, fixedBlock, tracks );
        ReadStatic( true, fixedBlock, tracks );
      }
      if ( section != 0 )
      {
        int frames = Int( section );
        Check( frames == intervals + 1 );
        ReadSampled( false, section, frames, tracks );
        ReadSampled( true, section, frames, tracks );
      }
      foreach ( var track in clip.NodeAnimationChannels )
        Check( track.PositionKeyCount > 0 && track.RotationKeyCount > 0 );
      return clip;
    }

    private int[] Map( int header, int expected, int channelCount )
    {
      var offset = Offset( header );
      Check( expected >= 0 && expected <= channelCount && offset != 0 && U16( offset ) == expected );
      var result = new int[expected];
      var seen = new HashSet<int>();
      for ( int i = 0; i < expected; i++ )
      {
        int channel = U16( offset + 2 + i * 2 );
        Check( channel < channelCount && seen.Add( channel ) );
        result[i] = channel;
      }
      return result;
    }

    private void ReadStatic( bool rotation, int block, NodeAnimationChannel?[] tracks )
    {
      int count = Int( block + (rotation ? 4 : 0) );
      if ( count == 0 ) return;
      var map = Map( rotation ? 0x30 : 0x28, count, tracks.Length );
      var quant = Quant( block + (rotation ? 36 : 12) );
      var samples = Offset( block + (rotation ? 80 : 72), block );
      Check( samples > 0 );
      for ( int i = 0; i < count; i++ )
      {
        var track = tracks[map[i]];
        if ( track == null ) continue;
        var value = quant.Expand( ShortVector( samples + 6 * i ) );
        if ( rotation ) AddRotation( track, 0, TangentQuaternion( value ) );
        else AddPosition( track, 0, value );
      }
    }

    private void ReadSampled( bool rotation, int block, int frames, NodeAnimationChannel?[] tracks )
    {
      int count = Int( block + (rotation ? 8 : 4) );
      if ( count == 0 ) return;
      int[] map = Map( rotation ? 0x48 : 0x40, count, tracks.Length );
      int dataAt = Offset( block + (rotation ? 32 : 16), block );
      int metaAt = Offset( block + (rotation ? 40 : 24), block );
      int width = rotation ? 6 : 4, stride = (width * count + 3) & ~3;
      Check( dataAt > 0 && dataAt + (long)frames * stride == metaAt );
      int setCount = Int( rotation ? 0x7C : 0x78 ), setStart = Offset( rotation ? 0x90 : 0x88 );
      Check( setCount is > 0 and <= 256 && setStart > 0 && setStart + 24L * setCount <= data.Length );
      var sets = Enumerable.Range( 0, setCount ).Select( i => Quant( setStart + i * 24 ) ).ToArray();
      var posMean = Quant( 0x58 );
      for ( int i = 0; i < count; i++ )
      {
        var track = tracks[map[i]];
        if ( track == null ) continue;
        Check( rotation ? track.RotationKeyCount == 0 : track.PositionKeyCount == 0 );
        var meta = Bytes( metaAt + i * 6, 6 );
        var mean = new V3( meta[0], meta[1], meta[2] );
        Check( meta[3] < setCount && meta[4] < setCount && meta[5] < setCount );
        Quantization sx = sets[meta[3]], sy = sets[meta[4]], sz = sets[meta[5]];
        var quant = new Quantization( new( sx.Offset.X, sy.Offset.Y, sz.Offset.Z ), new( sx.Scale.X, sy.Scale.Y, sz.Scale.Z ) );
        var positionMean = posMean.Expand( mean );
        var rotationMean = TangentQuaternion( mean * (2f / 255f) - V3.One );
        for ( int frame = 0; frame < frames; frame++ )
        {
          int p = dataAt + frame * stride + i * width;
          if ( rotation )
            AddRotation( track, frame, rotationMean * TangentQuaternion( quant.Expand( ShortVector( p ) ) ) );
          else
          {
            uint packed = BinaryPrimitives.ReadUInt32LittleEndian( Bytes( p, 4 ) );
            var sample = new V3( packed >> 21, (packed >> 10) & 2047, packed & 1023 );
            AddPosition( track, frame, positionMean + quant.Expand( sample ) );
          }
        }
      }
    }

    private static Quat TangentQuaternion( V3 t )
    {
      float norm = t.LengthSquared(), factor = 2f / (1f + norm);
      return new Quat( factor * t, (1f - norm) / (1f + norm) );
    }

    private void AddPosition( NodeAnimationChannel track, int frame, V3 v )
    {
      Check( float.IsFinite( v.X ) && float.IsFinite( v.Y ) && float.IsFinite( v.Z ) );
      track.PositionKeys.Add( new VectorKey( frame, new Vector3D( v.X, v.Y, v.Z ) ) );
    }

    private void AddRotation( NodeAnimationChannel track, int frame, Quat q )
    {
      Check( Math.Abs( q.LengthSquared() - 1f ) < 0.001f );
      track.RotationKeys.Add( new QuaternionKey( frame, new Assimp.Quaternion( q.W, q.X, q.Y, q.Z ) ) );
    }
  }
}

using Assimp;
using System.Numerics;
using Matrix = System.Numerics.Matrix4x4;
using Quat = System.Numerics.Quaternion;

namespace Index.Domain.Assets.Meshes;

/// <summary>Evaluates local Assimp node transforms in source coordinates using row-vector matrices.</summary>
public sealed class ModelAnimationSampler
{
  private readonly Dictionary<string,NodeAnimationChannel> tracks;
  public Animation Clip { get; }
  public int Frames { get; }
  public double FrameRate { get; }

  public ModelAnimationSampler( Animation clip )
  {
    Clip = clip;
    if ( !(clip.TicksPerSecond > 0) || !double.IsFinite( clip.TicksPerSecond ) ||
         clip.DurationInTicks < 0 || !double.IsFinite( clip.DurationInTicks ) )
      throw new InvalidDataException( $"Invalid timing for clip {clip.Name}." );
    var rate = clip.TicksPerSecond <= 120 ? clip.TicksPerSecond : 60;
    var seconds = clip.DurationInTicks / clip.TicksPerSecond;
    var intervals = checked((int)Math.Round( seconds * rate ));
    if ( seconds > 0 ) intervals = Math.Max( 1, intervals );
    Frames = checked( intervals + 1 );
    FrameRate = seconds > 0 ? intervals / seconds : rate;
    tracks = clip.NodeAnimationChannels.ToDictionary( t => t.NodeName );
  }

  public double FrameTick( int frame ) => Frames > 1 ? Clip.DurationInTicks * frame / (Frames-1) : 0;
  public bool HasTrack( string name ) => tracks.ContainsKey( name );

  public Matrix LocalAt( Node node, double tick )
  {
    var a = node.Transform;
    var bind = new Matrix( a.A1,a.B1,a.C1,a.D1, a.A2,a.B2,a.C2,a.D2, a.A3,a.B3,a.C3,a.D3, a.A4,a.B4,a.C4,a.D4 );
    if ( !tracks.TryGetValue( node.Name, out var track ) ) return bind;
    if ( !Matrix.Decompose( bind, out var scale, out var rotation, out var pos ) )
      throw new InvalidDataException( $"Invalid animation bind transform: {node.Name}" );
    return Matrix.CreateScale( VectorAt( track.ScalingKeys, tick, scale ) )
      * Matrix.CreateFromQuaternion( RotationAt( track.RotationKeys, tick, rotation ) )
      * Matrix.CreateTranslation( VectorAt( track.PositionKeys, tick, pos ) );
  }

  private static Vector3 VectorAt( List<VectorKey> keys, double tick, Vector3 fallback )
  {
    if ( keys.Count == 0 ) return fallback;
    var (a,b,t) = Range( keys, tick, static k => k.Time );
    var first = keys[a].Value; var last = keys[b].Value;
    return Vector3.Lerp( new Vector3( first.X,first.Y,first.Z ), new Vector3( last.X,last.Y,last.Z ), t );
  }

  private static Quat RotationAt( List<QuaternionKey> keys, double tick, Quat fallback )
  {
    if ( keys.Count == 0 ) return fallback;
    var (a,b,t) = Range( keys, tick, static k => k.Time );
    var first = keys[a].Value; var last = keys[b].Value;
    return Quat.Slerp( Quat.Normalize( new Quat( first.X,first.Y,first.Z,first.W ) ),
      Quat.Normalize( new Quat( last.X,last.Y,last.Z,last.W ) ), t );
  }

  private static (int A, int B, float T) Range<T>( List<T> keys, double tick, Func<T,double> time )
  {
    int lo = 0, hi = keys.Count - 1;
    while ( lo < hi )
    {
      int mid = (lo + hi) / 2;
      if ( time( keys[mid] ) < tick ) lo = mid + 1;
      else hi = mid;
    }
    if ( lo == 0 || time( keys[lo] ) <= tick ) return (lo,lo,0);
    var a = time( keys[lo-1] );
    return (lo-1,lo,(float)((tick-a) / (time( keys[lo] ) - a)));
  }
}

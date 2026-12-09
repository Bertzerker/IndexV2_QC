using Assimp;
using System.Numerics;
using Matrix = System.Numerics.Matrix4x4;
using Quat = System.Numerics.Quaternion;

namespace Index.Domain.Assets.Meshes;

public static partial class IqmModelWriter
{
  private readonly record struct Sections( int Poses, int Anims, int Count, int Channels, int Frames, int Bounds );
  private struct Extents
  {
    public Vector3 Min, Max;
    public bool Used;
    public void Add( Vector3 value )
    {
      Min = Used ? Vector3.Min( Min, value ) : value;
      Max = Used ? Vector3.Max( Max, value ) : value;
      Used = true;
    }
    public void IncludeTransformed( Extents box, Matrix transform )
    {
      if ( !box.Used ) return;
      var c = (box.Min + box.Max) * 0.5f;
      var r = (box.Max - box.Min) * 0.5f;
      var center = Vector3.Transform( c, transform );
      var half = new Vector3(
        Math.Abs(transform.M11)*r.X + Math.Abs(transform.M21)*r.Y + Math.Abs(transform.M31)*r.Z,
        Math.Abs(transform.M12)*r.X + Math.Abs(transform.M22)*r.Y + Math.Abs(transform.M32)*r.Z,
        Math.Abs(transform.M13)*r.X + Math.Abs(transform.M23)*r.Y + Math.Abs(transform.M33)*r.Z );
      Add( center-half ); Add( center+half );
    }
  }

  private static Sections WriteAnimations( BinaryWriter w, Dictionary<string,int> names, List<Vertex> vertices,
    List<Joint> joints, IReadOnlyList<Animation> clips, CancellationToken cancellation )
  {
    if ( clips.Count == 0 ) return default;
    if ( joints.Count == 0 ) throw new InvalidDataException( "The selected model surfaces have no joints for animation." );
    var samplers = clips.Select( c => new ModelAnimationSampler( c ) ).ToArray();
    int totalFrames = samplers.Sum( s => s.Frames ), n = joints.Count;
    var chains = new Node[n][];
    for ( var i = 0; i < n; i++ )
    {
      var nodes = new List<Node>();
      var parent = joints[i].Parent < 0 ? null : joints[joints[i].Parent].Node;
      for ( var node = joints[i].Node; node != parent; node = node.Parent ) nodes.Add( node );
      chains[i] = nodes.ToArray();
    }
    foreach ( var s in samplers )
      if ( !chains.Any( chain => chain.Any( node => s.HasTrack( node.Name ) ) ) )
        throw new InvalidDataException( $"Clip {s.Clip.Name} has no channels bound to the selected geometry." );
    var boxes = new Extents[n];
    foreach ( var vertex in vertices )
      for ( int k = 0; k < 4; k++ )
      {
        if ( (vertex.Weights >> (8*k) & 255) == 0 ) continue;
        int joint = (int)(vertex.Joints >> (8*k) & 255);
        boxes[joint].Add( Vector3.Transform( vertex.Position, joints[joint].InverseBind ) );
      }
    var min = Enumerable.Repeat( float.PositiveInfinity, n*10 ).ToArray();
    var max = Enumerable.Repeat( float.NegativeInfinity, n*10 ).ToArray();
    var step = new float[n*10];
    var values = new float[n*10];
    var bounds = vertices.Count == 0 ? Array.Empty<Extents>() : new Extents[totalFrames];
    var world = new Matrix[n];
    var previous = new Quat[n];
    Matrix.Invert( ToQuake, out var fromQuake );
    int Offset() => checked((int)w.BaseStream.Position);
    SampleFrames( true );
    int poses = Offset(), channels = 0;
    for ( int i = 0; i < n; i++ )
    {
      w.Write( joints[i].Parent );
      int mask = 0;
      for ( int k = 0; k < 10; k++ )
      {
        int c = i*10+k;
        if ( max[c] <= min[c] ) continue;
        step[c] = (max[c]-min[c]) / ushort.MaxValue;
        if ( step[c] == 0 ) continue;
        mask |= 1 << k;
        channels++;
      }
      w.Write( mask );
      for ( int k=0; k<10; k++ ) w.Write( min[i*10+k] );
      for ( int k=0; k<10; k++ ) w.Write( step[i*10+k] );
    }
    int anims = Offset(), first = 0;
    foreach ( var sampler in samplers )
    {
      w.Write( names[sampler.Clip.Name] ); w.Write( first ); w.Write( sampler.Frames );
      w.Write( (float)sampler.FrameRate ); w.Write( 0 ); // Loop policy is not recorded on Assimp clips.
      first += sampler.Frames;
    }
    int frames = Offset();
    SampleFrames( false );
    if ( (Offset() & 3) != 0 ) w.Write( (ushort)0 );
    int boundOffset = bounds.Length > 0 ? Offset() : 0;
    foreach ( var b in bounds )
    {
      w.Write( b.Min.X ); w.Write( b.Min.Y ); w.Write( b.Min.Z );
      w.Write( b.Max.X ); w.Write( b.Max.Y ); w.Write( b.Max.Z );
      var far = Vector3.Max( Vector3.Abs( b.Min ), Vector3.Abs( b.Max ) );
      w.Write( new Vector2( far.X,far.Y ).Length() ); w.Write( far.Length() );
    }
    return new( poses,anims,totalFrames,channels,frames,boundOffset );

    void SampleFrames( bool measure )
    {
      int frame = 0;
      foreach ( var sampler in samplers )
      {
        for ( int i = 0; i < n; i++ ) previous[i] = joints[i].Rotation;
        for ( int f = 0; f < sampler.Frames; f++,frame++ )
        {
          cancellation.ThrowIfCancellationRequested();
          var tick = sampler.FrameTick( f );
          for ( int i = 0; i < n; i++ )
          {
            var source = Matrix.Identity;
            foreach ( var node in chains[i] ) source *= sampler.LocalAt( node,tick );
            var local = fromQuake * source * ToQuake;
            if ( !Matrix.Decompose( local, out var s, out var q, out var p ) )
              throw new InvalidDataException( $"Invalid pose in {sampler.Clip.Name}, joint {joints[i].Name}, frame {f}." );
            q = Quat.Normalize( q );
            if ( Quat.Dot( previous[i],q ) < 0 ) q = Quat.Negate( q );
            previous[i] = q;
            int c = 10*i;
            values[c]=p.X; values[c+1]=p.Y; values[c+2]=p.Z;
            values[c+3]=q.X; values[c+4]=q.Y; values[c+5]=q.Z; values[c+6]=q.W;
            values[c+7]=s.X; values[c+8]=s.Y; values[c+9]=s.Z;
            if ( measure && bounds.Length > 0 )
            {
              world[i] = joints[i].Parent < 0 ? local : local * world[joints[i].Parent];
              bounds[frame].IncludeTransformed( boxes[i],world[i] );
            }
          }
          for ( int c = 0; c < values.Length; c++ )
          {
            if ( measure )
            {
              if ( !float.IsFinite( values[c] ) ) throw new InvalidDataException( $"Non-finite pose value in {sampler.Clip.Name}." );
              min[c] = Math.Min( min[c],values[c] );
              max[c] = Math.Max( max[c],values[c] );
            }
            else if ( step[c] != 0 )
              w.Write( (ushort)Math.Clamp( Math.Round( (values[c]-min[c])/step[c] ),0,ushort.MaxValue ) );
          }
        }
      }
    }
  }
}

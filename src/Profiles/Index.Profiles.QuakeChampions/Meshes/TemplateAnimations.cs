using Assimp;
using Index.Domain.Assets.Meshes;
using LibSaber.QuakeChampions.Structures;
using LibSaber.Shared.Structures;
using Serilog;
using NQuat = System.Numerics.Quaternion;
using NVec = System.Numerics.Vector3;

namespace Index.Profiles.QuakeChampions.Meshes;

internal static class TemplateAnimations
{
  internal static bool HasTimeline(animTPL template)
  {
    var track = template.trackAnim;
    return track?.seqList?.Count > 0 || track?.objAnimList?.Any(a =>
      HasPackedKeys(a.pTranslation) || HasPackedKeys(a.pRotation) ||
      HasPackedKeys(a.pScale) || HasPackedKeys(a.pVisibility)) == true;
  }

  private static bool HasPackedKeys(m3dSPL? curve) => curve is { IsCompressed: true, Count: > 1 };

  public static void AddToScene( animTPL tpl, SceneContext scene )
  {
    var track = tpl.trackAnim;
    if ( !HasTimeline(tpl) || track.objAnimList is null ) return;
    var channels = new List<(Node Node, animOBJ_ANIM Anim)>();
    var names = scene.Nodes.Values.GroupBy( n => n.Name ).ToDictionary( g => g.Key, g => g.Count() );
    foreach ( var obj in tpl.GeometryGraph.objects )
    {
      if ( (uint)obj.animNmb >= track.objAnimList.Count || !scene.Nodes.TryGetValue( obj.id, out var node ) ) continue;
      var anim = track.objAnimList[obj.animNmb];
      if ( anim.pTranslation == null && anim.pRotation == null && anim.pScale == null && anim.pVisibility == null ) continue;
      if ( names[node.Name] != 1 || !Valid( anim.pTranslation, 4, SplineType.Linear3D ) ||
           !Valid( anim.pRotation, 5, SplineType.Quat ) || !Valid( anim.pScale, 4, SplineType.Linear3D ) ||
           !Valid( anim.pVisibility, 2, SplineType.Linear1D ) )
      {
        Log.Debug( "Template {Template} uses unsupported curves or ambiguous node {Node}", scene.Name, node.Name );
        return;
      }
      channels.Add( (node, anim) );
    }
    if ( channels.Count == 0 ) return;
    if (channels.Any(c => c.Anim.pTranslation?.IsCompressed == true || c.Anim.pRotation?.IsCompressed == true ||
        c.Anim.pScale?.IsCompressed == true || c.Anim.pVisibility?.IsCompressed == true))
      foreach (var (node, _) in channels)
        node.Metadata.Add(IMeshAsset.AnimationLocator,new Metadata.Entry(MetaDataType.Bool,true));
    IEnumerable<animSEQ> sequences = track.seqList ?? new List<animSEQ>();
    if (track.seqList?.Count is not > 0)
    {
      // Packed TPL keys use a frame index. An unnamed track has no sequence duration.
      float start = float.PositiveInfinity, end = float.NegativeInfinity;
      bool varies = false;
      foreach (var (_, anim) in channels)
        foreach (var curve in new[] { anim.pTranslation, anim.pRotation, anim.pScale, anim.pVisibility })
        {
          if (curve == null || curve.Count < 2) continue;
          var keys = curve.DecodedKeys.Span;
          int stride = keys.Length / checked((int)curve.Count);
          for (int i = stride; i < keys.Length && !varies; i += stride)
            varies = !keys.Slice(i + 1, stride - 1).SequenceEqual(keys.Slice(1, stride - 1));
          start = Math.Min(start, keys[0]);
          end = Math.Max(end, keys[keys.Length - stride]);
        }
      if (!varies) return;
      sequences = new[] { new animSEQ { name = "Timeline (30 fps assumed)", startFrame = start, endFrame = end,
        timeSec = (end - start) / 30f } };
    }
    foreach ( var seq in sequences )
    {
      if ( !float.IsFinite( seq.startFrame ) || !float.IsFinite( seq.endFrame ) ||
           seq.endFrame < seq.startFrame || seq.endFrame - seq.startFrame > 100_000 ||
           seq.timeSec < 0 || !float.IsFinite( seq.timeSec ) || string.IsNullOrEmpty( seq.name ) ) continue;
      var intervals = (int)Math.Ceiling( seq.endFrame - seq.startFrame );
      if ( intervals == 0 ) continue;
      string name = seq.name;
      double rate;
      if ( seq.timeSec == 0 )
      {
        // A reset can have authored frames but no playback duration. Preserve every
        // frame and label the display/export rate used to play this interval.
        var rates = sequences.Where( s => s.timeSec > 0 && s.endFrame > s.startFrame )
          .Select( s => (s.endFrame - (double)s.startFrame) / s.timeSec )
          .Where( r => r > 0 && double.IsFinite( r ) ).ToArray();
        bool consistent = rates.Length > 0 && rates.Max() - rates.Min() <= rates[0] * 0.001;
        rate = consistent ? rates.Average() : 30;
        string origin = consistent ? "from sibling sequence" : "assumed";
        name = FormattableString.Invariant( $"{seq.name} (zero source duration, {rate:0.###} fps {origin})" );
      }
      else
        rate = intervals / (double)seq.timeSec;
      var clip = new Animation { Name = name, DurationInTicks = intervals, TicksPerSecond = rate };
      foreach ( var (node, anim) in channels )
      {
        System.Numerics.Matrix4x4.Decompose( System.Numerics.Matrix4x4.Transpose(
          Common.AssimpHelper.ToNumerics( node.Transform ) ), out var scale, out var rotation, out var position );
        var channel = new NodeAnimationChannel { NodeName = node.Name };
        for ( int f = 0; f <= intervals; f++ )
        {
          float t = seq.startFrame + (seq.endFrame - seq.startFrame) * f / intervals;
          var pos = Vector( anim.pTranslation, t, position );
          var rot = Quaternion( anim.pRotation, t, rotation );
          var scl = Vector( anim.pScale, t, scale );
          // Both target formats have scale channels. A zero scale hides a rigid part at its source pivot.
          if ( anim.pVisibility != null )
          {
            var visibility = anim.pVisibility.DecodedKeys.Span;
            var (a,b,factor) = Range( visibility, 2, t );
            scl *= visibility[a+1] + (visibility[b+1] - visibility[a+1]) * factor;
          }
          channel.PositionKeys.Add( new VectorKey( f, new Vector3D( pos.X,pos.Y,pos.Z ) ) );
          channel.RotationKeys.Add( new QuaternionKey( f, new Assimp.Quaternion( rot.W,rot.X,rot.Y,rot.Z ) ) );
          channel.ScalingKeys.Add( new VectorKey( f, new Vector3D( scl.X,scl.Y,scl.Z ) ) );
        }
        clip.NodeAnimationChannels.Add( channel );
      }
      scene.Scene.Animations.Add( clip );
    }
  }

  private static bool Valid( m3dSPL? curve, int stride, SplineType type )
  {
    if ( curve is null ) return true;
    var keys = curve.DecodedKeys.Span;
    if ( curve.Type != type || keys.Length == 0 || (long)curve.Count * stride != keys.Length ) return false;
    for ( int i = 0; i < keys.Length; i++ )
      if ( !float.IsFinite( keys[i] ) || i >= stride && i % stride == 0 && keys[i] <= keys[i-stride] ) return false;
    if ( stride == 5 )
      for ( int i = 0; i < keys.Length; i += stride )
        if ( ReadRotation( keys, i ).LengthSquared() < 1e-8f ) return false;
    return true;
  }

  private static (int A, int B, float T) Range( ReadOnlySpan<float> keys, int stride, float time )
  {
    int lo = 0, hi = keys.Length / stride - 1;
    while ( lo < hi )
    {
      var mid = (lo + hi) / 2;
      if ( keys[mid*stride] < time ) lo = mid + 1;
      else hi = mid;
    }
    var b = lo * stride;
    if ( b == 0 || keys[b] <= time ) return (b,b,0);
    var a = b - stride;
    return (a,b,(time-keys[a]) / (keys[b]-keys[a]));
  }

  private static NVec Vector( m3dSPL? curve, float time, NVec fallback )
  {
    if ( curve == null ) return fallback;
    var keys = curve.DecodedKeys.Span;
    var (a,b,t) = Range( keys, 4, time );
    return NVec.Lerp( new NVec( keys[a+1],keys[a+2],keys[a+3] ), new NVec( keys[b+1],keys[b+2],keys[b+3] ), t );
  }

  // TPL stores scalar-first inverse rotations. Conjugation matches the graph's local bind matrices.
  private static NQuat ReadRotation( ReadOnlySpan<float> keys, int i ) => new( -keys[i+2],-keys[i+3],-keys[i+4],keys[i+1] );
  private static NQuat Quaternion( m3dSPL? curve, float time, NQuat fallback )
  {
    if ( curve == null ) return fallback;
    var keys = curve.DecodedKeys.Span;
    var (a,b,t) = Range( keys, 5, time );
    return NQuat.Slerp( NQuat.Normalize( ReadRotation( keys, a ) ), NQuat.Normalize( ReadRotation( keys, b ) ), t );
  }
}

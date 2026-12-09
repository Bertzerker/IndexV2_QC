using System.Buffers.Binary;
using System.Numerics;
using Assimp;
using Quat = System.Numerics.Quaternion;
using Matrix = System.Numerics.Matrix4x4;

namespace Index.Profiles.QuakeChampions.Meshes;

internal sealed class MorphemeRig
{
  internal readonly record struct Bone( string Name, int Parent, Vector3 Position, Quat Rotation, Quat WorldRotation );
  internal Bone[] Bones { get; }
  private static int Offset( ReadOnlySpan<byte> b, int p ) => checked((int)BinaryPrimitives.ReadUInt64LittleEndian( b[p..] ));
  private static int Int( ReadOnlySpan<byte> b, int p ) => BinaryPrimitives.ReadInt32LittleEndian( b[p..] );
  private static float Float( ReadOnlySpan<byte> b, int p ) => BinaryPrimitives.ReadSingleLittleEndian( b[p..] );

  internal MorphemeRig( ReadOnlySpan<byte> b, string[] names )
  {
    var hierarchy = b[Offset(b,48)..];
    var parents = hierarchy[Offset(hierarchy,8)..];
    var bind = b[Offset(b,72)..];
    var buffer = bind[Offset(bind,16)..];
    if ( Int(hierarchy,0) != names.Length || Int(buffer,8) != names.Length || Int(buffer,16) != 2 )
      throw new InvalidDataException( "Morpheme bind-pose dimensions disagree with the rig." );
    var elements = buffer[Offset(buffer,32)..];
    var positions = buffer[Offset(elements,0)..];
    var rotations = buffer[Offset(elements,8)..];
    Bones = new Bone[names.Length];
    for ( int i = 0; i < Bones.Length; i++ )
    {
      int p = i*16, parent = Int(parents,4*i);
      var position = new Vector3( Float(positions,p),Float(positions,p+4),Float(positions,p+8) );
      var rotation = new Quat( Float(rotations,p),Float(rotations,p+4),Float(rotations,p+8),Float(rotations,p+12) );
      if ( parent < -1 || parent >= i || !float.IsFinite(position.LengthSquared()) || !(Math.Abs(rotation.LengthSquared()-1)<0.001f) )
        throw new InvalidDataException( $"Invalid Morpheme bind transform for {names[i]}." );
      rotation = Quat.Normalize(rotation);
      Bones[i] = new( names[i],parent,position,rotation,parent < 0 ? rotation : Quat.Normalize(Bones[parent].WorldRotation*rotation) );
    }
  }
}

internal sealed class MorphemeRetarget
{
  internal readonly record struct TargetBone( Node Node, Vector3 Position, Quat Rotation, Quat ParentWorld );
  private readonly record struct Correction( Vector3 From, Vector3 To, Quat ParentBasis, Quat BoneBasis, bool Move, bool Rotate );
  private readonly Dictionary<string,Correction> adjustments = new(StringComparer.Ordinal);
  internal string[] ChannelNames { get; }
  internal int Matches { get; private set; }
  internal int ExactBindMatches { get; private set; }

  internal static Dictionary<string,TargetBone> ReadTarget( Node root )
  {
    var result = new Dictionary<string,TargetBone>(StringComparer.OrdinalIgnoreCase);
    var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    void Visit( Node node, Quat parentWorld )
    {
      var m = Matrix.Transpose( Common.AssimpHelper.ToNumerics(node.Transform) );
      if ( !Matrix.Decompose(m,out _,out var q,out var p) ) return;
      q = Quat.Normalize(q);
      // Geometry instances frequently repeat names. Rig targets are hierarchy nodes.
      if ( !node.HasMeshes && !result.TryAdd(node.Name,new(node,p,q,parentWorld)) ) ambiguous.Add(node.Name);
      var world = Quat.Normalize(parentWorld*q);
      foreach ( var child in node.Children ) Visit(child,world);
    }
    Visit(root,Quat.Identity);
    foreach ( var name in ambiguous ) result.Remove(name);
    return result;
  }

  internal MorphemeRetarget( MorphemeRig rig, Dictionary<string,TargetBone> model )
  {
    ChannelNames = new string[rig.Bones.Length];
    System.Array.Fill(ChannelNames,string.Empty);
    for ( int i = 0; i < rig.Bones.Length; i++ )
    {
      var bone = rig.Bones[i];
      if ( bone.Parent < 0 || !model.TryGetValue(bone.Name,out var target) ) continue;
      var parent = rig.Bones[bone.Parent];
      // The NMB has a synthetic world transform above ROOT; that node is absent in TPL.
      if ( parent.Parent >= 0 && !string.Equals(parent.Name,target.Node.Parent?.Name,StringComparison.OrdinalIgnoreCase) ) continue;
      ChannelNames[i] = target.Node.Name;
      Matches++;
      bool samePosition = Vector3.DistanceSquared(bone.Position,target.Position) < 1e-8f;
      bool sameRotation = Math.Abs(Quat.Dot(bone.Rotation,target.Rotation)) > 0.999999f;
      if ( samePosition && sameRotation ) ExactBindMatches++;
      var left = Quat.Normalize(Quat.Conjugate(target.ParentWorld)*parent.WorldRotation);
      var right = Quat.Normalize(Quat.Conjugate(bone.WorldRotation)*target.ParentWorld*target.Rotation);
      bool sameAxes = Math.Abs(left.W)>0.999999f;
      bool move = !samePosition || !sameAxes, rotate = !sameRotation || !sameAxes;
      if ( move || rotate )
        adjustments[target.Node.Name] = new(bone.Position,target.Position,left,right,move,rotate);
    }
  }

  internal Animation Apply( Animation clip )
  {
    foreach ( var track in clip.NodeAnimationChannels )
    {
      if ( !adjustments.TryGetValue(track.NodeName,out var bind) ) continue;
      if ( bind.Move )
        for ( int i=0; i<track.PositionKeyCount; i++ )
        {
          var key=track.PositionKeys[i]; var v=key.Value;
          var p=bind.To+Vector3.Transform(new Vector3(v.X,v.Y,v.Z)-bind.From,bind.ParentBasis);
          track.PositionKeys[i]=new VectorKey(key.Time,new Vector3D(p.X,p.Y,p.Z));
        }
      if ( bind.Rotate )
        for ( int i=0; i<track.RotationKeyCount; i++ )
        {
          var key=track.RotationKeys[i]; var v=key.Value;
          var q=Quat.Normalize(bind.ParentBasis*new Quat(v.X,v.Y,v.Z,v.W)*bind.BoneBasis);
          track.RotationKeys[i]=new QuaternionKey(key.Time,new Assimp.Quaternion(q.W,q.X,q.Y,q.Z));
        }
    }
    return clip;
  }
}

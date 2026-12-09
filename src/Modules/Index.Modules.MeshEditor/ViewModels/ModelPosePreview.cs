using System;
using System.Linq;
using System.Collections.Generic;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.SharpDX.Core.Model.Scene;
using Index.Domain.Assets.Meshes;
using SharpDX;

namespace Index.Modules.MeshEditor.ViewModels;

internal sealed class ModelPosePreview
{
  private readonly SceneNode root;
  private readonly (GroupNode Node, Assimp.Node Source, Matrix Bind)[] groups;
  private readonly (BoneSkinMeshNode Mesh, SceneNode[] Joints, Matrix[] InverseBind)[] skins;

  public ModelPosePreview(SceneNode root)
  {
    this.root = root;
    root.ForceUpdateTransformsAndBounds();
    groups = root.Traverse().OfType<GroupNode>().Where(n => n.Tag is Assimp.Node)
      .Select(n => (n, (Assimp.Node)n.Tag, n.ModelMatrix)).ToArray();
    var joints = groups.GroupBy(g => g.Source.Name).ToDictionary(g => g.Key, g => (SceneNode)g.First().Node);
    skins = root.Traverse().OfType<BoneSkinMeshNode>().Where(m => m.Bones?.Length > 0)
      .Select(m =>
      {
        var linked = m.Bones.Select(b => joints.GetValueOrDefault(b.Name)).ToArray();
        var offsets = linked.Select(j => j == null ? Matrix.Identity :
          m.TotalModelMatrix * Matrix.Invert(j.TotalModelMatrix)).ToArray();
        return (m, linked, offsets);
      }).ToArray();
  }

  public void Apply(ModelAnimationSampler sampler, double seconds)
  {
    foreach (var (node, source, bind) in groups)
    {
      if (sampler == null || !sampler.HasTrack(source.Name)) { node.ModelMatrix = bind; continue; }
      var m = sampler.LocalAt(source, seconds * sampler.Clip.TicksPerSecond);
      node.ModelMatrix = new Matrix(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,
        m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);
    }
    root.ForceUpdateTransformsAndBounds();
    foreach (var (mesh, joints, offsets) in skins)
    {
      var inverseMesh = Matrix.Invert(mesh.TotalModelMatrix);
      var transforms = new Matrix[joints.Length];
      for (int i = 0; i < transforms.Length; ++i)
        transforms[i] = joints[i] == null || sampler == null ? Matrix.Identity :
          offsets[i] * joints[i].TotalModelMatrix * inverseMesh;
      mesh.BoneMatrices = transforms;
    }
    root.InvalidateRender();
  }
}

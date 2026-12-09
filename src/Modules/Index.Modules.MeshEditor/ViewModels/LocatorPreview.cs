using System;
using System.Collections.Generic;
using System.Linq;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.SharpDX.Core.Model;
using HelixToolkit.SharpDX.Core.Model.Scene;
using Index.Domain.Assets.Meshes;
using SharpDX;

namespace Index.Modules.MeshEditor.ViewModels;

internal static class LocatorPreview
{
  // Effect attachment points and cameras can move independently of the visible meshes.
  // The orientation markers exist exclusively in the Helix scene.
  public static BoundingBox? Add(Assimp.Scene scene, SceneNode root, ICollection<ModelNodeViewModel> items)
  {
    var clips = scene.Animations.Select(a => new ModelAnimationSampler(a)).ToArray();
    var weighted = scene.Meshes.SelectMany(m => m.Bones).Where(b => b.HasVertexWeights)
      .Select(b => b.Name).ToHashSet();
    var locators = root.Traverse().OfType<GroupNode>().Where(n => n.Tag is Assimp.Node source &&
      (!scene.HasMeshes || source.Metadata.ContainsKey(IMeshAsset.AnimationLocator)) &&
      clips.Any(c => c.HasTrack(n.Name)) && !weighted.Contains(n.Name) &&
      !n.Traverse().OfType<MeshNode>().Any()).ToArray();
    if (locators.Length == 0) return null;
    root.ForceUpdateTransformsAndBounds();
    var first = locators[0].TotalModelMatrix.TranslationVector;
    var bounds = new BoundingBox(first,first);
    foreach (var group in locators)
    {
      bounds = BoundingBox.Merge(bounds,new BoundingBox(group.TotalModelMatrix.TranslationVector,group.TotalModelMatrix.TranslationVector));
      var source = (Assimp.Node)group.Tag;
      foreach (var clip in clips)
      {
        int steps = Math.Min(clip.Frames - 1,256);
        for (int i = 0; i <= steps; i++)
        {
          double time = steps == 0 ? 0 : clip.Clip.DurationInTicks * i / steps;
          var world = System.Numerics.Matrix4x4.Identity;
          for (var n = source; n != null; n = n.Parent) world *= clip.LocalAt(n,time);
          var point = new Vector3(world.M41,world.M42,world.M43);
          bounds = BoundingBox.Merge(bounds,new BoundingBox(point,point));
        }
      }
    }

    float radius = Math.Max(0.1f, bounds.Size.Length() * 0.035f);
    var line = new LineBuilder();
    line.AddLine(Vector3.Zero,Vector3.UnitX);
    line.AddLine(Vector3.Zero,Vector3.UnitY * 0.7f);
    line.AddLine(Vector3.Zero,Vector3.UnitZ * 1.4f);
    line.AddLine(Vector3.UnitZ * 1.4f,new Vector3(0.2f,0,1));
    line.AddLine(Vector3.UnitZ * 1.4f,new Vector3(-0.2f,0,1));
    var geometry = line.ToLineGeometry3D();
    var material = new LineMaterialCore { LineColor = new Color4(0.3f,0.9f,1,1), Thickness = 2 };
    foreach (var group in locators)
    {
      group.TotalModelMatrix.Decompose(out var scale,out _,out _);
      float maxScale = Math.Max(Math.Abs(scale.X),Math.Max(Math.Abs(scale.Y),Math.Abs(scale.Z)));
      var marker = new LineNode { Name = group.Name, Geometry = geometry, Material = material,
        ModelMatrix = Matrix.Scaling(radius / Math.Max(0.0001f,maxScale)) };
      group.AddChildNode(marker);
      items.Add(new ModelNodeViewModel(marker));
    }
    var margin = new Vector3(radius * 1.5f);
    return new BoundingBox(bounds.Minimum - margin,bounds.Maximum + margin);
  }
}

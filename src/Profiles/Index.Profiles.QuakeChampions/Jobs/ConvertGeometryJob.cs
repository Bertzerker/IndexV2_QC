using Assimp;
using Index.Domain.Assets.Meshes;
using Index.Domain.Assets.Textures;
using Index.Domain.FileSystem;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Common;
using Index.Profiles.QuakeChampions.Meshes;
using LibSaber.QuakeChampions.Structures;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Jobs
{

  public class ConvertGeometryJob : JobBase
  {

    #region Properties

    protected SceneContext Context { get; set; }
    protected Dictionary<string, ITextureAsset> Textures { get; set; }
    private bool preserveAnimatedHierarchy;
    private readonly Dictionary<short, string> renamedObjects = new();

    #endregion

    #region Constructor

    public ConvertGeometryJob( IContainerProvider container, IParameterCollection parameters )
      : base( container, parameters )
    {
    }

    #endregion

    #region Overrides

    protected override async Task OnInitializing()
    {
      SetIncludeUnitsInStatus();

      Context = Parameters.Get<SceneContext>();
      Textures = Parameters.Get<Dictionary<string, ITextureAsset>>( "Textures" );
      preserveAnimatedHierarchy = !Context.IsLevel && Parameters.TryGet<animTPL>(out var tpl)
        && TemplateAnimations.HasTimeline(tpl);
    }

    protected override async Task OnExecuting()
    {
      try
      {
        ConvertObjects();
      }
      finally
      {
        Context.ReleaseBuffer();
      }
    }

    #endregion

    #region Private Methods

    private void ConvertObjects()
    {
      var graph = Context.GeometryGraph;
      var meshesByNode = graph.SubMeshes.ToLookup( mesh => (int)mesh.NodeId );
      var hiddenParts = new HashSet<short>();
      if ( !Context.IsLevel )
      {
        if ( Context.Name.StartsWith( "cc_", StringComparison.OrdinalIgnoreCase ) ||
             Context.Name.StartsWith( "mm_", StringComparison.OrdinalIgnoreCase ) )
          hiddenParts = GetAlternateOutfitParts( graph, meshesByNode );
        var root = graph.RootObject;
        root.ReadName ??= Context.Name;
        if ( preserveAnimatedHierarchy )
          AssignAnimationNodeNames( graph );
        AddNodes( root, Context.RootNode, meshesByNode, new HashSet<short>() );
      }

      SetStatus( "Building Meshes" );
      SetUnitName( "Meshes Built" );
      SetTotalUnits( graph.SubMeshes.Count );
      SetCompletedUnits( 0 );
      foreach ( var obj in graph.objects )
      {
        foreach ( var submesh in meshesByNode[obj.id] )
        {
          CancellationToken.ThrowIfCancellationRequested();
          AddSubMesh( obj, submesh, hiddenParts.Contains( obj.id ) );
          IncreaseCompletedUnits( 1 );
        }
      }
      if ( !Context.IsLevel )
        AddRemainingMeshBones();
    }

    private void AssignAnimationNodeNames( objGEOM_MNG graph )
    {
      // TPL tracks and skin palettes reference object IDs. Assimp, Helix and IQM
      // reference joint names, so equal source names need stable distinct aliases.
      var groups = graph.objects.GroupBy( obj => obj.GetName(), StringComparer.Ordinal ).ToArray();
      var reserved = groups.Select( g => g.Key ).ToHashSet( StringComparer.Ordinal );
      if ( reserved.Contains( Context.RootNode.Name ) )
        Context.RootNode.Name = Reserve( Context.RootNode.Name + ".scene" );
      foreach ( var group in groups.Where( g => g.Count() > 1 ) )
        foreach ( var obj in group )
          renamedObjects.Add( obj.id, Reserve( $"{group.Key}.object.{obj.id}" ) );

      string Reserve( string name )
      {
        while ( !reserved.Add( name ) )
          name += "_";
        return name;
      }
    }

    private void AddNodes( objOBJ obj, Node parentNode, ILookup<int, GeometrySubMesh> meshesByNode, HashSet<short> visited )
    {
      if ( !visited.Add( obj.id ) )
        return;

      var parent = parentNode;
      if ( preserveAnimatedHierarchy || !meshesByNode.Contains( obj.id ) )
      {
        var name = renamedObjects.GetValueOrDefault( obj.id, obj.GetName() );
        var node = new Node( name, parent );
        parent.Children.Add( node );
        Context.Nodes.Add( obj.id, node );
        Context.NodeNames[name] = node;
        var transform = obj.MatrixModel.ToAssimp();
        transform.Transpose();
        node.Transform = transform;
        parent = node;
      }
      foreach ( var child in obj.EnumerateChildren() )
        AddNodes( child, parent, meshesByNode, visited );
    }

    private static HashSet<short> GetAlternateOutfitParts( objGEOM_MNG graph, ILookup<int, GeometrySubMesh> meshes )
    {
      // Geometry object names repeat across outfits. The original parent groups identify each part.
      var groups = new Dictionary<short, string>();
      foreach ( var obj in graph.objects.Where( obj => meshes.Contains( obj.id ) ) )
      {
        var part = obj;
        for ( var depth = 0; depth < graph.objects.Count && part.Parent is { } parent; depth++ )
        {
          if ( string.Equals( parent.GetName(), "skinned_geometry", StringComparison.OrdinalIgnoreCase ) )
          {
            groups[obj.id] = part.GetName();
            break;
          }
          part = parent;
        }
      }

      var available = groups.Values.ToHashSet( StringComparer.OrdinalIgnoreCase );
      if ( !available.IsSupersetOf( new[] { "mortal_head", "mortal_torso", "mortal_legs" } ) )
        return new HashSet<short>();

      // Keep shared face/eyes and the base hair alongside the standard body.
      var baseParts = new HashSet<string>( StringComparer.OrdinalIgnoreCase )
        { "mortal_head", "mortal_torso", "mortal_legs", "mortal_collar_grp" };
      return groups.Where( pair => !baseParts.Contains( pair.Value ) &&
        !pair.Value.EndsWith( "_shared", StringComparison.OrdinalIgnoreCase ) &&
        !pair.Value.EndsWith( "_hair_01", StringComparison.OrdinalIgnoreCase ) )
        .Select( pair => pair.Key ).ToHashSet();
    }

    private void AddSubMesh( objOBJ obj, GeometrySubMesh submesh, bool hiddenInPreview )
    {
      var builder = new MeshBuilder( Context, obj, submesh );
      var mesh = builder.Build();
      if ( !mesh.HasVertices || !mesh.HasFaces )
        return;

      var parent = Context.RootNode;
      var local = obj.MatrixLT;
      bool attached = preserveAnimatedHierarchy && !mesh.HasBones && Context.Nodes.ContainsKey( obj.id );
      if ( attached )
      {
        parent = Context.Nodes[obj.id];
        var objectWorld = obj.MatrixModel;
        for ( var p = parent.Parent; p != null; p = p.Parent )
          objectWorld *= System.Numerics.Matrix4x4.Transpose( p.Transform.ToNumerics() );
        if ( !System.Numerics.Matrix4x4.Invert( objectWorld, out var inverse ) )
          throw new InvalidDataException( $"Singular template transform for {obj.GetName()}." );
        local *= inverse;
      }
      var node = new Node( preserveAnimatedHierarchy ? $"{obj.GetName()}.surface.{Context.Scene.MeshCount}" : obj.GetName(), parent );
      if ( hiddenInPreview )
        node.Metadata.Add( IMeshAsset.HiddenInPreview, new Metadata.Entry( MetaDataType.Bool, true ) );
      parent.Children.Add( node );
      node.MeshIndices.Add( Context.Scene.MeshCount );
      Context.Scene.Meshes.Add( mesh );

      var transform = local.ToAssimp();
      transform.Transpose();
      node.Transform = transform;

      if ( attached )
        node.Metadata.Add( IMeshAsset.RigidAttachment, new Metadata.Entry( MetaDataType.Bool, true ) );
      else if ( !Context.IsLevel && !mesh.HasBones && obj.Parent != null )
      {
        node.Metadata.Add( IMeshAsset.RigidAttachment, new Metadata.Entry( MetaDataType.Bool, true ) );
        builder.ParentMeshToBone( obj.Parent );
      }
    }

    private void AddRemainingMeshBones()
    {
      // Blender sometimes freaks out if bones in the hierarchy chain aren't on the meshes.
      // Hence this icky looking method.

      var boneLookup = new Dictionary<string, Bone>();
      foreach ( var mesh in Context.Scene.Meshes )
      {
        foreach ( var bone in mesh.Bones )
          if ( !boneLookup.ContainsKey( bone.Name ) )
            boneLookup.Add( bone.Name, new Bone { Name = bone.Name, OffsetMatrix = bone.OffsetMatrix } );
      }

      foreach ( var mesh in Context.Scene.Meshes )
      {
        foreach ( var meshBone in mesh.Bones.ToList() )
        {
          var meshBoneNode = Context.Scene.RootNode.FindNode( meshBone.Name );
          if ( meshBoneNode is null )
            continue;

          var parent = meshBoneNode.Parent;
          while ( parent != null && !parent.HasMeshes )
          {
            if ( !mesh.Bones.Any( x => x.Name == parent.Name ) )
              if ( boneLookup.TryGetValue( parent.Name, out var parentBone ) )
                mesh.Bones.Add( new Bone { Name = parentBone.Name, OffsetMatrix = parentBone.OffsetMatrix } );

            parent = parent.Parent;
          }
        }
      }

      // Issue #20: Add zero weights to any unused bones for animation retargeting
      //var boneObjects = Context.GeometryGraph.objects
      //  .Where( x => x.GetName() == x.GetName() )
      //  .ToArray();

      //foreach ( var boneObject in boneObjects )
      //{
      //  var boneObjectName = boneObject.GetName();
      //  if ( string.IsNullOrEmpty( boneObjectName ) )
      //    continue;

      //  if ( boneLookup.ContainsKey( boneObject.GetName() ) )
      //    continue;

      //  var boneParent = boneObject.Parent;
      //  if ( boneParent is null )
      //    continue;

      //  foreach ( var mesh in Context.Scene.Meshes )
      //  {
      //    if ( !mesh.Bones.Any( x => x.Name == boneParent.GetName() ) )
      //      continue;

      //    System.Numerics.Matrix4x4.Invert( boneObject.MatrixLT, out var invMatrix );
      //    var transform = invMatrix.ToAssimp();
      //    transform.Transpose();

      //    var bone = new Bone
      //    {
      //      Name = boneObject.GetName(),
      //      OffsetMatrix = transform
      //    };

      //    for ( var i = 0; i < mesh.VertexCount; i++ )
      //      bone.VertexWeights.Add( new VertexWeight( i, 0f ) );

      //    mesh.Bones.Add( bone );
      //  }
      //}
    }

    private void RenameBones()
    {
      // Issue #15 - Remove prefix from bones to support 
      // base Halo 2 animation retargeting.

      // Rename Nodes
      var nodeQueue = new Queue<Node>();
      nodeQueue.Enqueue( Context.Scene.RootNode );
      while ( nodeQueue.TryDequeue( out var node ) )
      {
        if ( !string.IsNullOrEmpty( node.Name ) )
          if ( node.Name.StartsWith( "_b_" ) )
            node.Name = node.Name.Substring( 3 );

        foreach ( var child in node.Children )
          nodeQueue.Enqueue( child );
      }

      // Rename mesh bones
      foreach ( var mesh in Context.Scene.Meshes )
      {
        foreach ( var bone in mesh.Bones )
        {
          if ( bone.Name.StartsWith( "_b_" ) )
            bone.Name = bone.Name.Substring( 3 );
        }
      }
    }

    private void FixupArmature()
    {
      var armatureNode = Context.Scene.RootNode.FindNode( Context.Name );
      if ( armatureNode is null )
        return;

      // Fix Scale
      const float METER_TO_FEET = 3.2808399f;
      void SetScale( Node node, float scale = METER_TO_FEET * 10 )
      {
        var transform = node.Transform;
        transform.A1 *= scale;
        transform.A2 *= scale;
        transform.A3 *= scale;
        transform.A4 *= scale;
        transform.B1 *= scale;
        transform.B2 *= scale;
        transform.B3 *= scale;
        transform.B4 *= scale;
        transform.C1 *= scale;
        transform.C2 *= scale;
        transform.C3 *= scale;
        transform.C4 *= scale;
        node.Transform = transform;
      }

      //foreach ( var node in Context.Scene.RootNode.Children )
        SetScale( armatureNode );
    }

    #endregion

  }

}

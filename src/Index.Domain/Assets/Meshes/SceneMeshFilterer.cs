using Assimp;

namespace Index.Domain.Assets.Meshes
{

  internal class SceneMeshFilterer
  {

    #region Data Members

    private readonly IMeshAsset _meshAsset;
    private readonly ISet<string> _removeSet;

    #endregion

    #region Properties

    private Scene OldScene { get; }
    private Scene NewScene { get; }

    private Dictionary<int, int> MaterialLookup { get; }
    private Dictionary<int, int> MeshLookup { get; }

    #endregion

    #region Constructor

    public SceneMeshFilterer( IMeshAsset meshAsset, ISet<string> removeSet )
    {
      _meshAsset = meshAsset;
      _removeSet = removeSet ?? new HashSet<string>();

      OldScene = meshAsset.AssimpScene;
      NewScene = new Scene();

      MaterialLookup = new Dictionary<int, int>();
      MeshLookup = new Dictionary<int, int>();
    }

    #endregion

    #region Public Methods

    public Scene RecreateScene()
    {
      if ( _removeSet.Count == 0 )
        return OldScene;

      var oldRoot = OldScene.RootNode;
      var newRoot = AddNode( oldRoot );

      NewScene.RootNode = newRoot;

      CopyLights();

      return NewScene;
    }

    #endregion

    #region Private Methods

    private int AddMaterial( Material material )
    {
      NewScene.Materials.Add( material );
      return NewScene.Materials.Count - 1;
    }

    private int AddMesh( Mesh oldMesh )
    {
      var newMesh = MeshAsset.CopyMesh( oldMesh );
      if ( !MaterialLookup.TryGetValue( oldMesh.MaterialIndex, out var newMaterialIndex ) )
      {
        var material = OldScene.Materials[ oldMesh.MaterialIndex ];
        newMaterialIndex = AddMaterial( material );

        MaterialLookup.Add( oldMesh.MaterialIndex, newMaterialIndex );
      }
      newMesh.MaterialIndex = newMaterialIndex;

      NewScene.Meshes.Add( newMesh );
      return NewScene.Meshes.Count - 1;
    }

    private void CopyNodeMeshes( Node oldNode, Node newNode )
    {
      foreach ( var oldMeshIndex in oldNode.MeshIndices )
      {
        if ( !MeshLookup.TryGetValue( oldMeshIndex, out var newMeshIndex ) )
        {
          var mesh = OldScene.Meshes[ oldMeshIndex ];
          newMeshIndex = AddMesh( mesh );

          MeshLookup.Add( oldMeshIndex, newMeshIndex );
        }

        newNode.MeshIndices.Add( newMeshIndex );
      }
    }

    private Node AddNode( Node oldNode, Node newParentNode = null )
    {
      var newNode = new Node( oldNode.Name, newParentNode );
      if ( newParentNode != null )
        newParentNode.Children.Add( newNode );

      newNode.Transform = oldNode.Transform;

      if ( !_removeSet.Contains( oldNode.Name ) )
        CopyNodeMeshes( oldNode, newNode );

      foreach ( var child in oldNode.Children )
        AddNode( child, newNode );

      return newNode;
    }

    private void CopyLights()
    {
      foreach ( var light in OldScene.Lights )
      {
        NewScene.Lights.Add( new Light
        {
          Name = light.Name,
          Position = light.Position,
          LightType = light.LightType,
          ColorAmbient = light.ColorAmbient,
          ColorDiffuse = light.ColorDiffuse,
          ColorSpecular = light.ColorSpecular,
          AngleInnerCone = light.AngleInnerCone,
          AngleOuterCone = light.AngleOuterCone,
          Up = light.Up
        } );
      }
    }

    #endregion

  }

}

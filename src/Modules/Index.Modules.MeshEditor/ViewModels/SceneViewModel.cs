using System.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Threading.Tasks.Dataflow;
using System.Windows.Data;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.SharpDX.Core.Assimp;
using HelixToolkit.SharpDX.Core.Model;
using HelixToolkit.SharpDX.Core.Model.Scene;
using HelixToolkit.Wpf.SharpDX;
using Index.Domain.Assets.Meshes;
using Index.Domain.Assets.Textures;
using Index.Domain.Assets.Textures.Dxgi;
using Index.Textures;
using Index.UI.ViewModels;
using Index.Utilities;
using Prism.Ioc;
using PropertyChanged;
using Serilog;

namespace Index.Modules.MeshEditor.ViewModels
{

  public class SceneViewModel : ViewModelBase
  {

    #region Data Members

    private readonly IDxgiTextureService _dxgiTextureService;

    private readonly object _collectionLock = new object();
    private ObservableCollection<ModelNodeViewModel> _nodes;

    private ActionDebouncer _searchDebouncer;
    internal ModelPosePreview Pose { get; private set; }
    private SharpDX.BoundingBox? locatorBounds;

    #endregion

    #region Properties

    public SceneNodeGroupModel3D GroupModel { get; private set; }
    public ICollectionView Nodes { get; private set; }

    [OnChangedMethod( nameof( OnSearchTermChanged ) )]
    public string SearchTerm { get; set; }
    [OnChangedMethod( nameof( OnShowTexturesChanged ) )]
    public bool ShowTextures { get; set; }
    [OnChangedMethod( nameof( OnShowWireframeChanged ) )]
    public bool ShowWireframe { get; set; }

    #endregion

    #region Constructor

    public SceneViewModel( IContainerProvider container )
    {
      _dxgiTextureService = container.Resolve<IDxgiTextureService>();

      _searchDebouncer = new ActionDebouncer( 1000, ApplySearchTerm );
      GroupModel = new SceneNodeGroupModel3D();

      ApplyTransforms();

      ShowTextures = true;
    }

    #endregion

    #region Public Methods

    public void ApplyMeshAsset( IMeshAsset meshAsset )
    {


      using ( var importer = new Importer() )
      {
        var nodes = new ObservableCollection<ModelNodeViewModel>();
        importer.Configuration.ImportAnimations = false;
        importer.ToHelixToolkitScene( meshAsset.AssimpScene, out var helixScene );
        if (meshAsset.AssimpScene.HasAnimations)
          locatorBounds = LocatorPreview.Add(meshAsset.AssimpScene,helixScene.Root,nodes);

        foreach ( var node in helixScene.Root.Traverse() )
        {
          if ( !( node is MeshNode meshNode ) )
            continue;

          meshNode.CullMode = SharpDX.Direct3D11.CullMode.Back;

          var nodeViewModel = new ModelNodeViewModel( meshNode );
          if ( meshAsset.LodMeshNames.Contains( meshNode.Name ) )
          {
            nodeViewModel.IsVisible = false;
            nodeViewModel.IsLod = true;
          }
          else if ( meshAsset.VolumeMeshNames.Contains( meshNode.Name ) )
          {
            nodeViewModel.IsVisible = false;
            nodeViewModel.IsVolume = true;
          }
          else if ( meshNode.Parent is GroupNode group && group.Metadata?.ContainsKey( IMeshAsset.HiddenInPreview ) == true )
            nodeViewModel.IsVisible = false;

          nodes.Add( nodeViewModel );
        }

        LoadTexturePreviews( meshAsset ).GetAwaiter().GetResult();
        foreach ( var node in helixScene.Root.Traverse() )
        {
          if ( !( node is MeshNode meshNode ) )
            continue;

          ApplyMaterialToNode( meshAsset, meshNode );
        }

        Dispatcher.Invoke( () =>
        {
          if ( GroupModel is null )
          {
            helixScene.Root.ForceDispose();
            return;
          }
          InitializeNodeCollection( nodes );
          GroupModel.AddNode( helixScene.Root );
          if (!meshAsset.IsLevel)
            Pose = new ModelPosePreview(helixScene.Root);
          GroupModel.SceneNode.ForceUpdateTransformsAndBounds();
          GroupModel.GroupNode.ForceUpdateTransformsAndBounds();
          GroupModel.SceneNode.InvalidateRender();
        } );
      }
    }

    internal System.Collections.Generic.IReadOnlySet<int>? VisibleMeshIndices()
      => _nodes?.Where( n => n.IsVisible && n.SourceMeshIndex >= 0 ).Select( n => n.SourceMeshIndex ).ToHashSet();

    public bool TryGetVisibleBounds( out SharpDX.BoundingBox bounds )
    {
      bounds = default;
      if ( _nodes is null ) return false;
      bool found = locatorBounds.HasValue && _nodes.Any(n => n.IsVisible && n.Node is LineNode);
      if (found) bounds = locatorBounds.Value;
      foreach ( var item in _nodes )
      {
        if ( !item.IsVisible || !item.Node.HasBound ) continue;
        var box = item.Node.BoundsWithTransform;
        bounds = found ? SharpDX.BoundingBox.Merge( bounds, box ) : box;
        found = true;
      }
      return found;
    }

    public void ForceUpdateBounds()
    {
      GroupModel.InvalidateRender();
      foreach ( var node in GroupModel.SceneNode.Traverse() )
      {
        if ( node is GeometryNode geoNode )
          geoNode.Geometry.UpdateBounds();
      }
    }

    #endregion

    #region Private Methods

    private void ApplyTransforms()
    {
      var transformGroup = new System.Windows.Media.Media3D.Transform3DGroup();

      var rotTransform = new System.Windows.Media.Media3D.RotateTransform3D();
      //rotTransform.Rotation = new System.Windows.Media.Media3D.AxisAngleRotation3D(
      //  new System.Windows.Media.Media3D.Vector3D( 0, 1, 0 ), -90 );
      transformGroup.Children.Add( rotTransform );

      GroupModel.Transform = transformGroup;
    }

    private Task LoadTexturePreviews( IMeshAsset meshAsset )
    {
      var loadBlock = new ActionBlock<ITextureAsset>( texture =>
      {
        try
        {
          LoadTexturePreview( texture );
        }
        catch ( Exception ex ) when ( ex is not OutOfMemoryException && ex is not OperationCanceledException )
        {
          Log.Warning( ex, "Could not create mesh preview texture {Texture}", texture.AssetName );
        }
      }, new() { MaxDegreeOfParallelism = 2 } );

      var names = meshAsset.AssimpScene.Materials.Select( m => m.TextureDiffuse.FilePath )
        .Where( n => !string.IsNullOrEmpty( n ) ).Distinct( StringComparer.OrdinalIgnoreCase );
      foreach ( var name in names )
        if ( meshAsset.Textures.TryGetValue( name, out var texture ) )
          loadBlock.Post( texture );

      loadBlock.Complete();
      return loadBlock.Completion;
    }

    private void LoadTexturePreview( ITextureAsset asset )
    {
      if ( asset.Images is not null )
        return;

      switch ( asset )
      {
        case IDxgiTextureAsset dxgiTextureAsset:
          GenerateDxgiPreviews( dxgiTextureAsset );
          break;

        default:
          throw new NotImplementedException( $"{asset.GetType().Name} does not support previews." );
      }
    }

    private void GenerateDxgiPreviews( IDxgiTextureAsset asset )
    {
      var level = 0;
      var longestSide = Math.Max( asset.Width, asset.Height );
      while ( longestSide > 1024 && level + 1 < asset.MipMapCount )
      {
        longestSide /= 2;
        level++;
      }
      using var image = asset.DxgiImage.CreateImageCopy( level, false, DirectXTexNet.CP_FLAGS.NONE );
      var stream = _dxgiTextureService.CreateJpegImageStream( image );
      asset.SetPreviewImages( new[] { new TextureAssetImage( 0, stream ) } );
    }

    private void ApplyMaterialToNode( IMeshAsset meshAsset, MeshNode meshNode )
    {
      var nodeMaterial = meshNode.Material as PhongMaterialCore;
      if ( nodeMaterial is null )
        return;

      if ( nodeMaterial.DiffuseMap is null && nodeMaterial.DiffuseMapFilePath is not null )
      {
        if ( !meshAsset.Textures.TryGetValue( nodeMaterial.DiffuseMapFilePath, out var texture )
          || texture?.Images is not { Count: > 0 } )
        {
          Log.Logger.Error( "Failed to load texture {texName}.", nodeMaterial.Name );
          return;
        }

        nodeMaterial.DiffuseMap = TextureModel.Create( texture.Images[ 0 ].PreviewStream );
        nodeMaterial.UVTransform = new UVTransform( 0, 1, -1, 0, 0 );
      }
    }

    private void InitializeNodeCollection( ObservableCollection<ModelNodeViewModel> nodes )
    {
      Dispatcher.Invoke( () =>
      {
        _nodes = nodes;
        BindingOperations.EnableCollectionSynchronization( _nodes, _collectionLock );

        var collectionView = CollectionViewSource.GetDefaultView( _nodes );
        collectionView.SortDescriptions.Add( new SortDescription( nameof( ModelNodeViewModel.Name ), ListSortDirection.Ascending ) );
        collectionView.Filter = ( obj ) =>
        {
          if ( string.IsNullOrEmpty( SearchTerm ) )
            return true;

          var node = obj as ModelNodeViewModel;
          return node.Name.Contains( SearchTerm, System.StringComparison.OrdinalIgnoreCase );
        };

        Nodes = collectionView;
      } );
    }

    private void OnShowTexturesChanged()
    {
      if ( _nodes is null )
        return;

      foreach ( var node in _nodes )
        node.ShowTexture = ShowTextures;
    }

    private void OnShowWireframeChanged()
    {
      if ( _nodes is null ) return;
      foreach ( var node in _nodes )
        node.ShowWireframe = ShowWireframe;
    }

    private void OnSearchTermChanged()
      => _searchDebouncer.Invoke();

    private void ApplySearchTerm()
    {
      Dispatcher.BeginInvoke( () =>
      {
        Nodes?.Refresh();
      } );
    }

    #endregion

    #region Overrides

    protected override void OnDisposing()
    {
      base.OnDisposing();
      Pose = null;
      lock ( _collectionLock )
        if ( _nodes != null )
          _nodes.Clear();

      foreach ( var n in GroupModel.GroupNode.Traverse() )
        n.ForceDispose();
      GroupModel.GroupNode?.ForceDispose();

      foreach ( var n in GroupModel.SceneNode.Traverse() )
        n.ForceDispose();
      GroupModel.SceneNode?.ForceDispose();

      GroupModel.Clear();
      GroupModel.Dispose();
      GroupModel = null;
    }

    #endregion

  }

}

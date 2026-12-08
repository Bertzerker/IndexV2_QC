using Assimp;
using Index.Domain.Assets;
using Index.Domain.Assets.Meshes;
using Index.Domain.Assets.Textures;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Assets;
using Index.Profiles.QuakeChampions.Common;
using Index.Profiles.QuakeChampions.Meshes;
using LibSaber.QuakeChampions.Structures;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Jobs;

public class ConvertScenePropsJob : JobBase
{
  public ConvertScenePropsJob( IContainerProvider container, IParameterCollection parameters )
    : base( container, parameters ) { }

  protected override async Task OnExecuting()
  {
    var instances = Parameters.Get<cdLIST>();
    if ( instances is null || instances.Count == 0 )
      return;

    var classes = Parameters.Get<ClassList>()?.TplLookup;
    string GetTemplate( cdLIST.ENTRY instance )
    {
      if ( instance.__type is not null && classes is not null && classes.TryGetValue( instance.__type, out var name ) )
        return name;
      return instance.NameTpls?.FirstOrDefault();
    }

    var groups = instances.GroupBy( GetTemplate, StringComparer.OrdinalIgnoreCase )
      .Where( g => !string.IsNullOrWhiteSpace( g.Key ) ).ToList();
    if ( groups.Count == 0 )
      return;

    SetStatus( "Loading Scene Props" );
    SetTotalUnits( groups.Count );
    SetCompletedUnits( 0 );

    var manager = Container.Resolve<IAssetManager>();
    var context = Parameters.Get<SceneContext>();
    var loadContext = Parameters.Get<IAssetLoadContext>();
    var sceneDevice = Parameters.Get<IAssetReference>().Node.Device;
    var templates = manager.GetAssetReferencesOfType<QCTemplateAsset>()
      .OrderByDescending( t => t.Node.Device == sceneDevice ).ThenByDescending( t => t.Priority )
      .ToLookup( t => Path.GetFileName( t.Node.Name ), StringComparer.OrdinalIgnoreCase );

    foreach ( var group in groups )
    {
      CancellationToken.ThrowIfCancellationRequested();
      var key = Path.ChangeExtension( group.Key, ".tpl" );
      var candidates = templates[Path.GetFileName( key )];
      var reference = candidates.FirstOrDefault( t => string.Equals( t.Node.Name, key, StringComparison.OrdinalIgnoreCase ) )
        ?? candidates.FirstOrDefault();
      if ( reference is not null )
      {
        var prop = await manager.LoadAssetAsync<IMeshAsset>( reference, loadContext );
        if ( prop is not null )
          AddInstances( context.Scene, prop, group );
      }
      IncreaseCompletedUnits( 1 );
    }
  }

  private void AddInstances( Scene scene, IMeshAsset prop, IEnumerable<cdLIST.ENTRY> instances )
  {
    var textures = Parameters.Get<Dictionary<string, ITextureAsset>>( "Textures" );
    foreach ( var pair in prop.Textures )
      textures.TryAdd( pair.Key, pair.Value );
    Parameters.Get<ISet<string>>( "LodMeshSet" ).UnionWith( prop.LodMeshNames );
    Parameters.Get<ISet<string>>( "VolumeMeshSet" ).UnionWith( prop.VolumeMeshNames );

    var source = prop.AssimpScene;
    var materialOffset = scene.MaterialCount;
    var meshOffset = scene.MeshCount;
    scene.Materials.AddRange( source.Materials );
    foreach ( var mesh in source.Meshes )
    {
      var copy = MeshAsset.CopyMesh( mesh );
      copy.MaterialIndex = materialOffset + mesh.MaterialIndex;
      scene.Meshes.Add( copy );
    }

    foreach ( var instance in instances )
    {
      var transform = instance.Matrix.ToAssimp();
      transform.Transpose();
      var node = new Node( instance.Name ?? source.RootNode.Name, scene.RootNode ) { Transform = transform };
      scene.RootNode.Children.Add( node );
      CopyNode( source.RootNode, node, meshOffset );
    }
  }

  private static void CopyNode( Node source, Node parent, int meshOffset )
  {
    var node = new Node( source.Name, parent ) { Transform = source.Transform };
    parent.Children.Add( node );
    foreach ( var index in source.MeshIndices )
      node.MeshIndices.Add( meshOffset + index );
    foreach ( var child in source.Children )
      CopyNode( child, node, meshOffset );
  }
}

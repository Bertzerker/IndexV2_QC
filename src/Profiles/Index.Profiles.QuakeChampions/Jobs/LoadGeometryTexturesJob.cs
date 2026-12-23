using Index.Domain.Assets;
using Index.Domain.Assets.Textures;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Meshes;
using Index.Profiles.QuakeChampions.FileSystem;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Jobs;

public class LoadGeometryTexturesJob : JobBase
{
  public LoadGeometryTexturesJob( IContainerProvider container, IParameterCollection parameters )
    : base( container, parameters ) { }

  protected override async Task OnExecuting()
  {
    SetStatus( "Loading Textures" );
    SetIncludeUnitsInStatus();
    var manager = Container.Resolve<IAssetManager>();
    var loadContext = Parameters.Get<IAssetLoadContext>();
    var scene = Parameters.Get<SceneContext>().Scene;
    var textures = Parameters.Get<Dictionary<string, ITextureAsset>>( "Textures" );

    var names = scene.Materials.SelectMany( m => new[]
      { m.TextureDiffuse.FilePath, m.TextureNormal.FilePath, m.TextureSpecular.FilePath } )
      .Where( n => !string.IsNullOrWhiteSpace( n ) )
      .ToHashSet( StringComparer.OrdinalIgnoreCase );
    var device = Parameters.Get<IAssetReference>().Node.Device;
    var matches = QCPckDevice.SceneResources<ITextureAsset>( manager, device )
      .Where( r => names.Contains( Path.GetFileNameWithoutExtension( r.Node.Name ) ) )
      .OrderByDescending( r => r.Node.Device == device ).ThenByDescending( r => r.Priority )
      .ThenBy( r => r.Node.Name, StringComparer.OrdinalIgnoreCase )
      .DistinctBy( r => Path.GetFileNameWithoutExtension( r.Node.Name ), StringComparer.OrdinalIgnoreCase ).ToList();

    SetTotalUnits( matches.Count );
    SetCompletedUnits( 0 );
    foreach ( var reference in matches )
    {
      CancellationToken.ThrowIfCancellationRequested();
      var texture = await manager.LoadAssetAsync<ITextureAsset>( reference, loadContext );
      if ( texture is not null )
        textures.TryAdd( Path.GetFileNameWithoutExtension( reference.Node.Name ), texture );
      IncreaseCompletedUnits( 1 );
    }
  }
}

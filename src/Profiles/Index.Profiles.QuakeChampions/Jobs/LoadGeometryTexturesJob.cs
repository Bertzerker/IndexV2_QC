using Index.Domain.Assets;
using Index.Domain.Assets.Textures;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Meshes;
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
    var candidates = manager.GetAssetReferencesOfType<ITextureAsset>()
      .GroupBy( r => Path.GetFileNameWithoutExtension( r.AssetName ), StringComparer.OrdinalIgnoreCase );
    var matches = candidates.Where( g => names.Contains( g.Key ) )
      .Select( g => g.OrderByDescending( r => r.Priority ).First() ).ToList();

    SetTotalUnits( matches.Count );
    SetCompletedUnits( 0 );
    foreach ( var reference in matches )
    {
      CancellationToken.ThrowIfCancellationRequested();
      var texture = await manager.LoadAssetAsync<ITextureAsset>( reference, loadContext );
      if ( texture is not null )
        textures.TryAdd( Path.GetFileNameWithoutExtension( reference.AssetName ), texture );
      IncreaseCompletedUnits( 1 );
    }
  }
}

using Index.Domain.Assets;
using Index.Domain.Assets.Text;
using Index.Domain.Jobs;
using Index.Jobs;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Assets;

public sealed class QCGameDataAsset( IAssetReference reference ) : TextAsset( reference )
{
  public override string TypeName => "Game data";
  // Training is both a bot profile and a game mode. Keep the two JSON files
  // distinct when the user exports a selection into one Windows directory.
  public override string ExportFileName => reference.Node switch
  {
    QCGameDataFileNode { DataKind: "bot_profile" or "game_mode" } node => $"{node.DataKind}_{base.ExportFileName}",
    QCGameDataFileNode { DataKind: "pak_entry" } node => Path.GetFileName( node.Name ),
    _ => base.ExportFileName
  };
}

public sealed class QCGameDataAssetFactory( IContainerProvider container ) : AssetFactoryBase<QCGameDataAsset>( container )
{
  public override IJob<QCGameDataAsset> LoadAsset( IAssetReference assetReference, IAssetLoadContext assetLoadContext = null )
    => CompletedJob.FromResult( new QCGameDataAsset( assetReference ) { TextStream = assetReference.Node.Open() } );
}

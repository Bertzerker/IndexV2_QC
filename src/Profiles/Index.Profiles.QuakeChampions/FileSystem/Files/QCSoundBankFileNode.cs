using Index.Domain.Assets;
using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.Assets;
using LibSaber.QuakeChampions.Structures.Resources;

namespace Index.Profiles.QuakeChampions.FileSystem.Files;

public sealed class QCSoundBankFileNode : QCFileSystemNode,
  IFileSystemAssetNode<QCSoundBankAsset, QCSoundBankAssetFactory>
{
  public QCSoundBankFileNode( IFileSystemDevice device, fioZIP_CACHE_FILE.ENTRY entry, IFileSystemNode parent )
    : base( device, entry, parent ) { }
}

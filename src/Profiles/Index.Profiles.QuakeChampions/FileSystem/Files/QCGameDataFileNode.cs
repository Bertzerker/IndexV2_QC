using Index.Domain.Assets;
using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.Assets;

namespace Index.Profiles.QuakeChampions.FileSystem.Files;

public sealed class QCGameDataFileNode( IFileSystemDevice device, IFileSystemNode parent,
  string name, string kind, string group, Func<Stream> openJson, string searchText = "" )
  : QCFileSystemNode( device, name, parent ), IFileSystemAssetNode<QCGameDataAsset, QCGameDataAssetFactory>
{
  public string DataKind { get; } = kind;
  public string BrowserGroup { get; } = group;
  public string SearchText { get; } = searchText;
  public override Stream Open() => openJson();
}

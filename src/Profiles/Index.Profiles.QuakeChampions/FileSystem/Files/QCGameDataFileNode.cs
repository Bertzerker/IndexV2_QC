using Index.Domain.Assets;
using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.Assets;

namespace Index.Profiles.QuakeChampions.FileSystem.Files;

public sealed class QCGameDataFileNode( IFileSystemDevice device, IFileSystemNode parent,
  string name, string kind, string group, Func<Stream> openJson, string searchText = "",
  string? displayName = null, AssetPreviewLink? previewLink = null )
  : QCFileSystemNode( device, name, parent ), IFileSystemAssetNode<QCGameDataAsset, QCGameDataAssetFactory>
{
  public override string DisplayName { get; } = displayName ?? name;
  public bool CanBulkExport => DataKind != "pak_entry";
  public string DataKind { get; } = kind;
  public string BrowserGroup { get; } = group;
  public string SearchText { get; } = searchText;
  public AssetPreviewLink? PreviewLink { get; } = previewLink;
  public override Stream Open() => openJson();
}

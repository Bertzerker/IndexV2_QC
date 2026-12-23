using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using Index.Profiles.QuakeChampions.GameData;
using Index.Domain.Assets;
using LibSaber.QuakeChampions.Structures.Resources;
using Serilog;

namespace Index.Profiles.QuakeChampions.FileSystem;

public class QCPckDevice : FileSystemDeviceBase
{

  #region Data Members

  private readonly string _basePath;
  internal string ClientDirectory => _basePath;

  // The global manager deduplicates by display name. Different maps reuse
  // identical [scene] paths, so get local nodes directly from this archive.
  internal static IEnumerable<IAssetReference> SceneResources<T>( IAssetManager manager, IFileSystemDevice device )
    where T : class, IAsset
  {
    foreach ( var node in device.EnumerateFiles().OfType<IFileSystemAssetNode>() )
    {
      if ( !IsScenePath( node.Name ) || !typeof( T ).IsAssignableFrom( node.AssetType ) ) continue;
      yield return new AssetReference( node, $"{device.Root.Name}::{node.Name}" );
    }
    foreach ( var resource in manager.GetAssetReferencesOfType<T>() )
      if ( !IsScenePath( resource.Node.Name ) ) yield return resource;

    static bool IsScenePath( string path ) => path.StartsWith( @"[scene]\", StringComparison.OrdinalIgnoreCase ) ||
      path.StartsWith( "[scene]/", StringComparison.OrdinalIgnoreCase );
  }
  private readonly string _filePath;
  private fioZIP_FILE _zipFile;
  private readonly byte _nodePriority;

  #endregion

  #region Constructor

  public QCPckDevice( string basePath, string filePath )
  {
    _basePath = basePath;
    _filePath = filePath;
    _nodePriority = GetPriority();
  }

  #endregion

  #region Overrides

  public override Stream GetStream( IFileSystemNode node )
  {
    var smNode = node as QCFileSystemNode;
    ASSERT( smNode != null, "Node is not an QCFileSystemNode." );

    return _zipFile.GetFileStream( smNode.Entry );
  }

  protected override Task<IResult<IFileSystemNode>> OnInitializing( CancellationToken cancellationToken = default )
  {
    return Task.Run<IResult<IFileSystemNode>>( () =>
    {
      try
      {
        _zipFile = fioZIP_FILE.Open( _filePath );
        return Result.Successful( InitNodes() );
      }
      catch ( Exception error )
      {
        _zipFile?.Dispose();
        Log.Warning( error, "Could not index {PakPath}", _filePath );
        return new Result<IFileSystemNode>( error );
      }
    }, cancellationToken );
  }

  protected override void OnDisposing()
  {
    _zipFile?.Dispose();
    base.OnDisposing();
  }

  #endregion

  #region Private Methods

  private IFileSystemNode InitNodes()
  {
    var fileName = _filePath.Replace( _basePath, "" );
    var rootNode = new QCFileSystemNode( this, fileName );

    foreach ( var entry in _zipFile.Entries.Values )
    {
      CreateNode( entry, rootNode );
    }

    QCArchiveCatalog.AddNodes( this, rootNode );
    QCNavigationCatalog.AddNodes( this, rootNode );
    QCGameDataCatalog.AddNodes( this, rootNode );
    return rootNode;
  }

  private void CreateNode( 
    fioZIP_CACHE_FILE.ENTRY entry, 
    IFileSystemNode parent)
  {
    QCFileSystemNode node = null;

    var ext = Path.GetExtension( entry.FileName );


    //if ( ext == ".resource" )
    node = CreateResourceFileNode( entry, parent );

    //else
    //node = new QCFileSystemNode( this, entry, parent );

    node.Priority = _nodePriority;

    if ( node != null )
      parent.AddChild( node );
  }

  private QCFileSystemNode CreateResourceFileNode( 
    fioZIP_CACHE_FILE.ENTRY entry,
    IFileSystemNode parent )
  {
    var fileName = entry.FileName; //.Replace( ".resource", "" );
    var resourceExt = Path.GetExtension( fileName ).ToLowerInvariant();

    switch(resourceExt)
    {
      case ".pct":
        return new QCTextureResourceFileNode( this, entry, parent );
      case ".tpl" when !fileName.StartsWith( @"[database]\", StringComparison.OrdinalIgnoreCase )
                    && !fileName.StartsWith( "[database]/", StringComparison.OrdinalIgnoreCase ):
        return new QCTemplateResourceFileNode( this, entry, parent );
      case ".bank":
        return new QCSoundBankFileNode( this, entry, parent );
      case ".сtd":
        return new QCTextureDefinitionResourceFileNode(this, entry, parent );
      case ".lg":
        return new QCSceneResourceFileNode( this, entry, parent );
      default:
        return new QCFileSystemNode( this, entry, parent );
    }
  }

  private byte GetPriority()
  {
    if ( _filePath.Contains( @"\ultra\" ) )
      return byte.MaxValue;

    return 1;
  }

  #endregion

}

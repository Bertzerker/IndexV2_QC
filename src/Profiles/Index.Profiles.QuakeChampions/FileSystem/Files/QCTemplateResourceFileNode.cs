using Index.Domain.Assets;
using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.Assets;
using LibSaber.QuakeChampions.Structures.Resources;

namespace Index.Profiles.QuakeChampions.FileSystem.Files
{

  public class QCTemplateResourceFileNode : 
    QCFileSystemNode, 
    IFileSystemAssetNode<QCTemplateAsset, QCTemplateAssetFactory>
  {

    #region Constructor

    public QCTemplateResourceFileNode( 
      IFileSystemDevice device, 
      fioZIP_CACHE_FILE.ENTRY entry, 
      IFileSystemNode parent = null )
      : base( device, entry, parent )
    {
    }

    #endregion

    #region Overrides

    public string BrowserGroup
    {
      get
      {
        var name = Path.GetFileNameWithoutExtension( Name );
        if ( name.StartsWith( "cc_", StringComparison.OrdinalIgnoreCase ) ||
             name.StartsWith( "mm_", StringComparison.OrdinalIgnoreCase ) )
          return "Characters";
        if ( name.StartsWith( "wpn_", StringComparison.OrdinalIgnoreCase ) ||
             name.StartsWith( "rocket_launcher_", StringComparison.OrdinalIgnoreCase ) ||
             name.StartsWith( "shotgun_", StringComparison.OrdinalIgnoreCase ) ||
             name.StartsWith( "railgun_", StringComparison.OrdinalIgnoreCase ) )
          return "Weapons";
        return null;
      }
    }

    #endregion

  }

}

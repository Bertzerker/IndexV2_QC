using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Prism.Ioc;

namespace Index.Domain.Assets.Text
{

  public class TextAssetExportJob : AssetExportJobBase<TextAsset, TextAssetExportOptions>
  {

    #region Constructor

    public TextAssetExportJob( IContainerProvider container, IParameterCollection parameters )
      : base( container, parameters )
    {
    }

    #endregion

    #region Overrides

    protected override async Task ExportAsset()
    {
      SetIndeterminate();
      SetSubStatus( "Writing File" );

      var exportFilePath = Path.Combine( Options.ExportPath, Asset.ExportFileName );

      var exportDir = Path.GetDirectoryName( exportFilePath );
      if ( !Directory.Exists( exportDir ) )
        Directory.CreateDirectory( exportDir );

      if ( !Options.OverwriteExisting && File.Exists( exportFilePath ) )
        return;

      var temporaryPath = Path.Combine( exportDir, Path.GetRandomFileName() );
      var fs = new FileStream( temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None );
      try
      {
        using ( fs )
          await Asset.WriteExportAsync( fs );
        File.Move( temporaryPath, exportFilePath, Options.OverwriteExisting );
      }
      finally
      {
        File.Delete( temporaryPath );
      }
    }

    #endregion

  }

}

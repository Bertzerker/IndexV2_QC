using System.Text;
using Index.Domain.Assets;
using Index.Domain.Assets.Text;
using Index.Domain.Jobs;
using Index.Jobs;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Assets;

public sealed class QCSoundBankAsset : TextAsset
{
  public override string TypeName => "Sounds";

  // Keep platform variants (desktop and desktopsurround) separate on export.
  public override string ExportFileName
  {
    get
    {
      var components = AssetName.Split( new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries );
      if ( components.Length == 0 || components.Any( part => part.EndsWith( '.' ) || part.EndsWith( ' ' ) ||
           part.IndexOfAny( Path.GetInvalidFileNameChars() ) >= 0 ) )
        throw new InvalidDataException( "Invalid sound bank path." );
      return Path.Combine( components );
    }
  }

  public QCSoundBankAsset( IAssetReference reference ) : base( reference ) { }

  public override async Task WriteExportAsync( Stream destination )
  {
    using var bank = AssetReference.Node.Open();
    await bank.CopyToAsync( destination );
  }
}

public sealed class QCSoundBankAssetFactory : AssetFactoryBase<QCSoundBankAsset>
{
  public QCSoundBankAssetFactory( IContainerProvider container ) : base( container ) { }

  public override IJob<QCSoundBankAsset> LoadAsset( IAssetReference assetReference, IAssetLoadContext assetLoadContext = null )
  {
    var listing = new StringBuilder().AppendLine( assetReference.AssetName );
    try
    {
      using var bank = assetReference.Node.Open();
      var samples = FmodSoundBank.ReadSampleNames( bank );
      listing.AppendLine( $"Samples: {samples.Count}" ).AppendLine();
      foreach ( var sample in samples )
        listing.AppendLine( sample );
    }
    catch ( Exception error ) when ( error is IOException or InvalidDataException )
    {
      // The bank is still browsable/exportable if it uses an unknown layout.
      listing.AppendLine( $"Unable to read sample list: {error.Message}" );
    }

    return CompletedJob.FromResult( new QCSoundBankAsset( assetReference )
    {
      TextStream = new MemoryStream( Encoding.UTF8.GetBytes( listing.ToString() ), writable: false )
    } );
  }
}

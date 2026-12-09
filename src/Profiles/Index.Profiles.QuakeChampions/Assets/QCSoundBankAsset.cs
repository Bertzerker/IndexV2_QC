using System.Text;
using Index.Domain.Assets;
using Index.Domain.Assets.Audio;
using Index.Domain.Assets.Text;
using Index.Domain.Jobs;
using Index.Jobs;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Assets;

[AssetExportOptionsType(typeof(SoundBankExportOptions))]
public sealed class QCSoundBankAsset : TextAsset, ISoundBankAsset
{
  public override string TypeName => "Sounds";
  public override Type ExportOptionsType => typeof( SoundBankExportOptions );
  public override Type ExportJobType => typeof( SoundBankExportJob );
  public IReadOnlyList<string> SampleNames { get; internal set; } = Array.Empty<string>();
  internal List<FmodSoundBank.Section> Sections { get; } = new();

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

  public Task<IReadOnlyList<string>> ExportClipsAsync( string outputDirectory, SoundClipFormat format,
    IReadOnlyCollection<int>? sampleIndices = null, bool overwrite = false, CancellationToken cancellation = default,
    IProgress<int>? progress = null ) =>
    Task.Run( () => SoundClipExporter.ExportAsync( this, outputDirectory, format, sampleIndices, overwrite, cancellation, progress ), cancellation );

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
    var asset = new QCSoundBankAsset( assetReference );
    var listing = new StringBuilder().AppendLine( assetReference.AssetName );
    try
    {
      using var bank = assetReference.Node.Open();
      var samples = FmodSoundBank.ReadSampleNames( bank, asset.Sections );
      asset.SampleNames = samples;
      listing.AppendLine( $"Samples: {samples.Count}" ).AppendLine();
      foreach ( var sample in samples )
        listing.AppendLine( sample );
    }
    catch ( Exception error ) when ( error is IOException or InvalidDataException )
    {
      // The bank is still browsable/exportable if it uses an unknown layout.
      listing.AppendLine( $"Unable to read sample list: {error.Message}" );
    }

    asset.TextStream = new MemoryStream( Encoding.UTF8.GetBytes( listing.ToString() ), writable: false );
    return CompletedJob.FromResult( asset );
  }
}

using System.Text.Json.Serialization;
using Index.Domain.Assets.Text;
using Prism.Ioc;

namespace Index.Domain.Assets.Audio;

public enum SoundBankExportFormat { WAV, OGG, MP3, Bank }

public sealed class SoundBankExportOptions : TextAssetExportOptions
{
  public SoundBankExportFormat Format { get; set; }
  [JsonIgnore] public IReadOnlyList<string> Samples { get; set; } = new[] { "Entire bank" };
  [JsonIgnore] public int SelectedSample { get; set; }
  public bool CanSelectSample => Format != SoundBankExportFormat.Bank;
}

public sealed class SoundBankExportJob : TextAssetExportJob
{
  public SoundBankExportJob( IContainerProvider container, IParameterCollection parameters )
    : base( container, parameters ) { }

  protected override async Task ExportAsset()
  {
    var options = (SoundBankExportOptions)Options;
    if ( options.Format == SoundBankExportFormat.Bank )
    {
      await base.ExportAsset();
      return;
    }

    var bank = (ISoundBankAsset)Asset;
    int[]? indices = options.SelectedSample > 0 ? new[] { options.SelectedSample - 1 } : null;
    var format = options.Format switch
    {
      SoundBankExportFormat.WAV => SoundClipFormat.Wav,
      SoundBankExportFormat.OGG => SoundClipFormat.Ogg,
      SoundBankExportFormat.MP3 => SoundClipFormat.Mp3,
      _ => throw new ArgumentOutOfRangeException( nameof( options.Format ) )
    };
    var directory = Path.Combine( options.ExportPath, Path.ChangeExtension( Asset.ExportFileName, null ) );
    SetTotalUnits( indices?.Length ?? bank.SampleNames.Count );
    SetCompletedUnits( 0 );
    SetSubStatus( "Extracting {0} clips", options.Format );
    await bank.ExportClipsAsync( directory, format, indices, options.OverwriteExisting, CancellationToken,
      new Progress<int>( count => SetCompletedUnits( count ) ) );
  }
}

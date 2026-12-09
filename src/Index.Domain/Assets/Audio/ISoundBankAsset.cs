using Index.Domain.Assets.Text;

namespace Index.Domain.Assets.Audio;

public enum SoundClipFormat { Wav, Ogg, Mp3 }

public interface ISoundBankAsset : ITextAsset
{
  IReadOnlyList<string> SampleNames { get; }
  // Indices are zero based. A null selection exports every sample.
  Task<IReadOnlyList<string>> ExportClipsAsync( string outputDirectory, SoundClipFormat format,
    IReadOnlyCollection<int>? sampleIndices = null, bool overwrite = false,
    CancellationToken cancellation = default, IProgress<int>? progress = null );
}

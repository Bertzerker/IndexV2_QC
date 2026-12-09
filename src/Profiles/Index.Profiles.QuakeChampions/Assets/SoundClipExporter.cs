using System.Diagnostics;
using Index.Domain.Assets.Audio;
using Index.Profiles.QuakeChampions.FileSystem;

namespace Index.Profiles.QuakeChampions.Assets;

internal static class SoundClipExporter
{
  private static readonly object PublishLock = new();

  internal static async Task<IReadOnlyList<string>> ExportAsync( QCSoundBankAsset asset, string outputDirectory,
    SoundClipFormat format, IReadOnlyCollection<int>? selection, bool overwrite, CancellationToken cancellation,
    IProgress<int>? progress )
  {
    if ( !Enum.IsDefined( format ) ) throw new ArgumentOutOfRangeException( nameof( format ) );
    var indices = (selection ?? Enumerable.Range( 0, asset.SampleNames.Count ).ToArray()).Distinct().Order().ToArray();
    if ( indices.Length == 0 || indices.Any( i => (uint)i >= asset.SampleNames.Count ) )
      throw new ArgumentException( "Select one or more valid sound samples." );
    var directory = Path.GetFullPath( outputDirectory );
    var files = indices.ToDictionary( i => i, i => Path.Combine( directory,
      $"{i + 1:D4}_{FileStem( asset.SampleNames[i] )}.{format.ToString().ToLowerInvariant()}" ) );
    foreach ( var path in files.Values )
      if ( !overwrite && File.Exists( path ) ) throw new IOException( $"Clip already exists: {path}" );

    var encoder = format == SoundClipFormat.Wav ? null : FindFfmpeg();
    var device = (QCPckDevice)asset.AssetReference.Node.Device;
    using var decoder = new FmodSampleDecoder( device.ClientDirectory );
    using var bank = asset.AssetReference.Node.Open();
    var stage = Path.Combine( directory, ".index-clips-" + Guid.NewGuid().ToString( "N" ) );
    Directory.CreateDirectory( stage );
    bool keepBackup = false;
    try
    {
      string fsb = Path.Combine( stage, "source.fsb" );
      string temporaryWav = Path.Combine( stage, "source.wav" );
      int completed = 0;
      foreach ( var section in asset.Sections )
      {
        var samples = indices.Where( i => i >= section.FirstSample && i < section.FirstSample + section.SampleCount ).ToArray();
        if ( samples.Length == 0 ) continue;
        using ( var target = File.Create( fsb ) )
        {
          bank.Position = section.Offset;
          var buffer = new byte[65536];
          for ( long left = section.Length; left > 0; )
          {
            cancellation.ThrowIfCancellationRequested();
            int amount = (int)Math.Min( left, buffer.Length );
            bank.ReadExactly( buffer, 0, amount );
            target.Write( buffer, 0, amount );
            left -= amount;
          }
        }
        decoder.OpenSection( fsb, section.SampleCount );
        try
        {
          foreach ( var i in samples )
          {
            cancellation.ThrowIfCancellationRequested();
            var file = Path.Combine( stage, Path.GetFileName( files[i] ) );
            decoder.WriteWave( i - section.FirstSample, encoder == null ? file : temporaryWav, cancellation );
            if ( encoder != null )
            {
              await EncodeAsync( encoder, temporaryWav, file, format, cancellation ).ConfigureAwait( false );
              File.Delete( temporaryWav );
            }
            completed++;
            progress?.Report( completed );
          }
        }
        finally { decoder.CloseSection(); }
      }
      if ( completed != indices.Length ) throw new InvalidDataException( "Some selected samples were missing from the bank." );

      lock ( PublishLock )
      {
        cancellation.ThrowIfCancellationRequested();
        var installed = new Stack<(string Path, string? Backup)>();
        try
        {
          foreach ( var path in files.Values )
          {
            var source = Path.Combine( stage, Path.GetFileName( path ) );
            string? backup = null;
            if ( overwrite && File.Exists( path ) )
            {
              backup = Path.Combine( stage, $"backup-{installed.Count}" );
              File.Replace( source, path, backup );
            }
            else
              File.Move( source, path );
            installed.Push( (path, backup) );
          }
        }
        catch
        {
          while ( installed.TryPop( out var file ) )
          {
            try
            {
              if ( file.Backup == null ) File.Delete( file.Path );
              else File.Move( file.Backup, file.Path, true );
            }
            catch ( Exception error ) when ( error is IOException or UnauthorizedAccessException )
            {
              keepBackup = true;
              Serilog.Log.Error( error, "Could not roll back {Clip}. Backups are in {StagingDirectory}", file.Path, stage );
            }
          }
          throw;
        }
      }
      return files.Values.ToArray();
    }
    finally
    {
      if ( !keepBackup ) Directory.Delete( stage, true );
    }
  }

  private static string FileStem( string name )
  {
    var invalid = Path.GetInvalidFileNameChars();
    var safe = new string( name.Take( 110 ).Select( c => invalid.Contains( c ) ? '_' : c ).ToArray() );
    return safe.TrimEnd( ' ', '.' );
  }

  private static string FindFfmpeg()
  {
    var configured = Environment.GetEnvironmentVariable( "QC_FFMPEG" );
    if ( !string.IsNullOrWhiteSpace( configured ) )
    {
      if ( File.Exists( configured ) ) return Path.GetFullPath( configured );
      throw new FileNotFoundException( "QC_FFMPEG points to a missing executable.", configured );
    }
    var paths = new[] { AppContext.BaseDirectory }
      .Concat( (Environment.GetEnvironmentVariable( "PATH" ) ?? "").Split( Path.PathSeparator ) )
      .Where( p => !string.IsNullOrWhiteSpace( p ) && Path.IsPathFullyQualified( p ) )
      .Select( p => Path.Combine( p, "ffmpeg.exe" ) );
    return paths.FirstOrDefault( File.Exists ) ?? throw new FileNotFoundException(
      "OGG and MP3 need FFmpeg with libvorbis and libmp3lame. Place ffmpeg.exe next to Index.App.exe or set QC_FFMPEG." );
  }

  private static async Task EncodeAsync( string encoder, string wave, string output, SoundClipFormat format,
    CancellationToken cancellation )
  {
    var start = new ProcessStartInfo( encoder )
    {
      UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
    };
    var codec = format == SoundClipFormat.Ogg ? "libvorbis" : "libmp3lame";
    foreach ( var argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-n", "-i", wave,
        "-map", "0:a:0", "-map_metadata", "-1", "-c:a", codec, "-q:a", format == SoundClipFormat.Ogg ? "5" : "2", output } )
      start.ArgumentList.Add( argument );
    using var process = Process.Start( start ) ?? throw new IOException( "Could not start FFmpeg." );
    var diagnostics = process.StandardError.ReadToEndAsync();
    try
    {
      await process.WaitForExitAsync( cancellation ).ConfigureAwait( false );
    }
    catch ( OperationCanceledException )
    {
      if ( !process.HasExited ) process.Kill( true );
      await process.WaitForExitAsync().ConfigureAwait( false );
      throw;
    }
    var message = await diagnostics.ConfigureAwait( false );
    if ( process.ExitCode != 0 )
      throw new InvalidDataException( $"FFmpeg could not encode {codec}: {message.Trim()}" );
  }
}

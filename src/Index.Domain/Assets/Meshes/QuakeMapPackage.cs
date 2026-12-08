using System.Text;
using DirectXTexNet;
using Index.Domain.Assets.Textures.Dxgi;
using Index.Textures;
using Serilog;

namespace Index.Domain.Assets.Meshes;

internal static class QuakeMapPackage
{
  private static readonly object PublishLock = new();

  internal static (long Written, long Skipped, long Reduced) Write( string fileName, MeshAsset asset,
    MeshAssetExportOptions options, ISet<string> excluded, IDxgiTextureService images, CancellationToken cancellation )
  {
    var root = Path.GetFullPath( options.ExportPath );
    var map = Path.Combine( "maps", fileName );
    if ( !options.OverwriteExisting && File.Exists( Path.Combine( root, map ) ) )
      throw new IOException( $"Map already exists: {map}. Select Overwrite Existing to update it." );

    var stage = Path.Combine( root, ".index-map-" + Guid.NewGuid().ToString( "N" ) );
    Directory.CreateDirectory( stage );
    var preserveBackups = false;
    try
    {
      var usedShaders = new HashSet<string>( StringComparer.Ordinal );
      var result = QuakeMapWriter.Write( Path.Combine( stage, map ), asset.AssimpScene, options.ExportFormat,
        options.MapUnitsPerSceneUnit, excluded, false, cancellation,
        options.MapFullDetail ? 0 : options.MapPatchLimit, usedShaders );

      var diffuseImages = asset.Textures
        .Where( pair => pair.Value is IDxgiTextureAsset )
        .ToLookup( pair => QuakeMapWriter.ShaderName( pair.Key ), pair => (IDxgiTextureAsset)pair.Value );
      var staged = new List<string>();
      int missing = 0;
      foreach ( var shader in usedShaders.OrderBy( name => name, StringComparer.Ordinal ) )
      {
        cancellation.ThrowIfCancellationRequested();
        var imagePath = Path.Combine( "textures", "qc", shader + ".tga" );
        var image = diffuseImages[shader].FirstOrDefault();
        var existingImage = File.Exists( Path.Combine( root, imagePath ) );
        if ( image != null && (options.OverwriteExisting || !existingImage) )
        {
          var target = Path.Combine( stage, imagePath );
          Directory.CreateDirectory( Path.GetDirectoryName( target )! );
          WriteTga( target, image, images );
          staged.Add( imagePath );
        }
        else if ( !existingImage )
        {
          missing++;
          Log.Warning( "No loaded diffuse texture for map material textures/qc/{Shader}", shader );
          continue;
        }

        if ( options.ExportFormat == MeshExportFormat.Quake4Map )
        {
          // One definition per material also works when multiple levels share a game directory.
          var materialPath = Path.Combine( "materials", $"qc_{shader}.mtr" );
          if ( !options.OverwriteExisting && File.Exists( Path.Combine( root, materialPath ) ) )
            continue;
          var target = Path.Combine( stage, materialPath );
          Directory.CreateDirectory( Path.GetDirectoryName( target )! );
          var name = $"textures/qc/{shader}";
          File.WriteAllText( target, $"{name}\n{{\n  qer_editorimage {name}.tga\n  diffusemap {name}.tga\n}}\n",
            new UTF8Encoding( false ) );
          staged.Add( materialPath );
        }
      }

      // Make the map visible after all its sidecars have been installed.
      staged.Add( map );
      lock ( PublishLock )
      {
        cancellation.ThrowIfCancellationRequested();
        Publish( root, stage, staged, map, options.OverwriteExisting, ref preserveBackups );
      }
      Log.Information( "Resolved {Resolved} of {Total} diffuse map materials.", usedShaders.Count - missing, usedShaders.Count );
      return result;
    }
    finally
    {
      if ( !preserveBackups )
        Directory.Delete( stage, recursive: true );
    }
  }

  private static void WriteTga( string path, IDxgiTextureAsset texture, IDxgiTextureService images )
  {
    var image = texture.DxgiImage;
    // Quake 3 decodes 24/32-bit true-color TGA and 8-bit grayscale, but not packed 16-bit color.
    using var expanded = image.GetMetadata().Format == DXGI_FORMAT.B5G5R5A1_UNORM
      ? image.Convert( DXGI_FORMAT.R8G8B8A8_UNORM, TEX_FILTER_FLAGS.DEFAULT, 0 ) : null;
    using var stream = images.CreateTgaImageStream( expanded ?? image );
    using var file = new FileStream( path, FileMode.CreateNew, FileAccess.Write, FileShare.None );
    stream.CopyTo( file );
  }

  private static void Publish( string root, string stage, List<string> files, string map, bool overwrite,
    ref bool preserveBackups )
  {
    var installed = new Stack<(string Target, string? Backup)>();
    try
    {
      foreach ( var relative in files )
      {
        var target = Path.Combine( root, relative );
        var source = Path.Combine( stage, relative );
        Directory.CreateDirectory( Path.GetDirectoryName( target )! );
        if ( File.Exists( target ) )
        {
          if ( !overwrite )
          {
            if ( relative == map )
              throw new IOException( $"Map already exists: {target}" );
            continue;
          }
          var backup = Path.Combine( stage, $"backup-{installed.Count}" );
          File.Replace( source, target, backup );
          installed.Push( (target, backup) );
        }
        else
        {
          File.Move( source, target );
          installed.Push( (target, null) );
        }
      }
    }
    catch
    {
      while ( installed.TryPop( out var file ) )
      {
        try
        {
          if ( file.Backup == null )
            File.Delete( file.Target );
          else
            File.Move( file.Backup, file.Target, overwrite: true );
        }
        catch ( Exception error ) when ( error is IOException or UnauthorizedAccessException )
        {
          preserveBackups = true;
          Log.Error( error, "Could not roll back {Target}. Export backups are in {StagingDirectory}", file.Target, stage );
        }
      }
      throw;
    }
  }
}

using System.Text.RegularExpressions;

namespace Index.Mcp;

internal sealed record ExportReceipt( string Directory, int FileCount, IReadOnlyList<string> Files, bool FilesTruncated );

internal sealed class ExportDirectory
{
  private readonly string root;
  private const string StagePrefix = ".index-mcp-";
  private static readonly Regex DeviceName = new(
    @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])(?:\.|$)",
    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant );

  public ExportDirectory( string path ) => root = Path.TrimEndingDirectorySeparator( Path.GetFullPath( path ) );

  public async Task<ExportReceipt> Write( string relative, bool overwrite, Func<string, Task> export, CancellationToken token )
  {
    ValidateRelativePath( relative );
    var destination = Path.GetFullPath( Path.Combine( root, relative ) );
    CheckAncestors( destination );
    if ( File.Exists( destination ) || (Directory.Exists( destination ) && !overwrite) )
      throw new IOException( $"Destination already exists: {relative}. Choose a new directory or enable overwrite." );

    Directory.CreateDirectory( root );
    var scratch = Path.Combine( root, StagePrefix + Guid.NewGuid().ToString( "N" ) );
    var staged = Directory.CreateDirectory( Path.Combine( scratch, "files" ) ).FullName;
    var backups = Path.Combine( scratch, "backups" );
    try
    {
      await export( staged );
      token.ThrowIfCancellationRequested();
      var files = Directory.EnumerateFiles( staged, "*", SearchOption.AllDirectories )
        .Select( file => Path.GetRelativePath( staged, file ) ).Order( StringComparer.Ordinal ).ToArray();
      if ( files.Length == 0 ) throw new InvalidDataException( "Exporter produced no files." );
      foreach ( var file in files ) ValidateRelativePath( file );

      CheckAncestors( destination );
      Directory.CreateDirectory( Path.GetDirectoryName( destination )! );
      if ( !Directory.Exists( destination ) )
        Directory.Move( staged, destination );
      else if ( overwrite )
        MergeFiles( staged, backups, destination, files, token );
      else
        throw new IOException( $"Destination already exists: {relative}." );

      return new( destination, files.Length, files.Take( 100 ).ToArray(), files.Length > 100 );
    }
    finally
    {
      // A backup is retained only if restoring the user's original files failed.
      if ( !Directory.Exists( backups ) ) Directory.Delete( scratch, recursive: true );
    }
  }

  private void MergeFiles( string source, string backups, string destination, string[] files, CancellationToken token )
  {
    Directory.CreateDirectory( backups );
    var changes = new Stack<(string Target, string? Original)>();
    try
    {
      foreach ( var file in files )
      {
        token.ThrowIfCancellationRequested();
        var target = Path.Combine( destination, file );
        CheckAncestors( target );
        Directory.CreateDirectory( Path.GetDirectoryName( target )! );
        var incoming = Path.Combine( source, file );
        if ( File.Exists( target ) )
        {
          var original = Path.Combine( backups, changes.Count.ToString() );
          File.Replace( incoming, target, original );
          changes.Push( (target, original) );
        }
        else
        {
          File.Move( incoming, target );
          changes.Push( (target, null) );
        }
      }
    }
    catch
    {
      while ( changes.TryPop( out var file ) )
      {
        CheckAncestors( file.Target );
        if ( file.Original == null ) File.Delete( file.Target );
        else File.Move( file.Original, file.Target, overwrite: true );
      }
      Directory.Delete( backups );
      throw;
    }
    Directory.Delete( backups, recursive: true );
  }

  private static void ValidateRelativePath( string path )
  {
    if ( string.IsNullOrWhiteSpace( path ) || Path.IsPathRooted( path ) )
      throw new ArgumentException( "Use a relative destination under the configured output directory." );

    foreach ( var part in path.Split( '\\', '/' ) )
    {
      if ( part.Length == 0 || part is "." or ".." || part.EndsWith( '.' ) || part.EndsWith( ' ' ) ||
        part.IndexOfAny( Path.GetInvalidFileNameChars() ) >= 0 || DeviceName.IsMatch( part ) ||
        part.StartsWith( StagePrefix, StringComparison.OrdinalIgnoreCase ) )
        throw new ArgumentException( $"Invalid path component: {part}" );
    }
  }

  private void CheckAncestors( string path )
  {
    // The configured root is the trusted boundary, even when the user has
    // located their workspace on a mounted drive. Reject links below it.
    for ( string? current = path; current != null && !string.Equals(
      current, root, StringComparison.OrdinalIgnoreCase ); current = Path.GetDirectoryName( current ) )
    {
      try
      {
        if ( (File.GetAttributes( current ) & FileAttributes.ReparsePoint) != 0 )
          throw new IOException( $"Linked output paths are unsupported: {current}" );
      }
      catch ( FileNotFoundException ) { }
      catch ( DirectoryNotFoundException ) { }
    }
  }
}

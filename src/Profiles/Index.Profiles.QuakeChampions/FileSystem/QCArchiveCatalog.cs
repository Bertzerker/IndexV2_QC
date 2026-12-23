using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Index.Domain.Assets;
using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.Assets;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using Serilog;

namespace Index.Profiles.QuakeChampions.FileSystem;

// Snapshot the physical directory before adding synthetic JSON nodes. Only names
// and sizes are needed. Opening a page never opens the referenced resources.
internal static class QCArchiveCatalog
{
  private static readonly JsonSerializerOptions Json = new( JsonSerializerDefaults.Web ) { WriteIndented = true };
  private sealed record Entry( string Path, long Bytes, bool HasViewer )
  {
    // A companion can contribute to a scene without a standalone editor.
    public string? SceneUse => Path.StartsWith( @"[scene]\", StringComparison.OrdinalIgnoreCase )
      ? System.IO.Path.GetExtension( Path ).ToLowerInvariant() switch
      {
        ".lg" => "Map geometry",
        ".cd_list" => "Map actors, traversal links and item clues",
        ".class_list" => "Actor classes and template defaults",
        ".nav" => "Navigation mesh inspection",
        ".tbl" when Path.EndsWith( @"\sm_obj_tbl.tbl", StringComparison.OrdinalIgnoreCase ) => "Scene objects · bindings only",
        ".tpl" => "Local template, placement depends on actor references",
        ".pct" => "Texture resource",
        _ => "No dedicated scene reader in this build"
      } : null;
  }

  internal static void AddNodes( IFileSystemDevice device, IFileSystemNode root )
  {
    string archive = Path.GetFileName( root.Name );
    var originals = root.EnumerateChildren().OfType<QCFileSystemNode>().Where( n => n is not QCGameDataFileNode ).ToArray();
    string archivePath = root.Name.Replace( '\\', '/' ).TrimStart( '/' );
    var previewable = new Dictionary<string, IFileSystemAssetNode>( StringComparer.OrdinalIgnoreCase );
    foreach ( var node in originals.OfType<IFileSystemAssetNode>().Where( n => !n.IsHidden ) )
      previewable.TryAdd( node.Name.Replace( '/', '\\' ), node );
    var folders = originals.GroupBy( n => DirectoryKey( n.Name ), StringComparer.OrdinalIgnoreCase );
    foreach ( var folder in folders )
    {
      int page = 0;
      var files = folder.OrderBy( n => n.Name, StringComparer.OrdinalIgnoreCase )
        .Select( n => new Entry( n.Name, n.SizeInBytes, n is IFileSystemAssetNode && !n.IsHidden ) ).ToArray();
      string group = $"PAK files · {archive} · {folder.Key}";
      foreach ( var entry in files )
      {
        string path = entry.Path.Replace( '/', '\\' );
        string name = $@"[pak_files]\{archivePath.Replace( '/', '\\' )}\{path}.json";
        string label = $"{path} · {archivePath}";
        string search = string.Join( '\n', path, path.Replace( '\\', '/' ), path.Replace( "\\", "\\\\" ) );
        var preview = ResolvePreview( path, previewable );
        root.AddChild( new QCGameDataFileNode( device, root, name, "pak_entry", group,
          () => new MemoryStream( JsonSerializer.SerializeToUtf8Bytes( new
          {
            archive, archivePath, entry.Path, entry.Bytes, entry.HasViewer, entry.SceneUse,
            previewPath = preview?.Target.Name,
            previewKind = preview == null ? null : entry.HasViewer ? "native" : "related_model"
          }, Json ), writable: false ), search, label, preview ) );
      }
      foreach ( var entries in files.Chunk( 200 ) )
      {
        var header = new { archive, directory = folder.Key, page = ++page, directoryEntries = folder.Count(),
          archiveEntries = originals.Length, entries };
        string name = $"{archive}.{folder.Key}.{page:D2}.json";
        root.AddChild( new QCGameDataFileNode( device, root, name, "pak_directory", "PAK directories",
          () => new MemoryStream( JsonSerializer.SerializeToUtf8Bytes( header, Json ), false ),
          string.Join( '\n', entries.Select( e => e.Path ) ) ) );
      }
    }

    var list = originals.FirstOrDefault( n => n.Name.Equals( "pak.load_list", StringComparison.OrdinalIgnoreCase ) );
    if ( list == null ) return;
    try
    {
      using var stream = list.Open();
      var paths = SelectedReferences( stream );
      root.AddChild( new QCGameDataFileNode( device, root, $"{archive}.load-refs.json", "load_refs",
        "Load list references", () => new MemoryStream( JsonSerializer.SerializeToUtf8Bytes( new
        {
          archive, source = list.Name, note = "Selected scene and pickup references only. A reference does not prove that a file is present or an item is placed.",
          paths
        }, Json ), false ), string.Join( '\n', paths ) ) );
    }
    catch ( Exception error ) when ( error is IOException or InvalidDataException )
    {
      Log.Warning( error, "Could not read the optional load list for {Pak}", archive );
    }
  }

  private static AssetPreviewLink? ResolvePreview( string path, IReadOnlyDictionary<string, IFileSystemAssetNode> previews )
  {
    if ( previews.TryGetValue( path, out var direct ) )
      return new( direct, OpenByDefault: true );

    string ext = Path.GetExtension( path );
    string stem = Path.GetFileNameWithoutExtension( path );
    bool hands = stem.StartsWith( "cc_hands_", StringComparison.OrdinalIgnoreCase );
    string? related = null;
    if ( hands && path.StartsWith( @"[database]\_\", StringComparison.OrdinalIgnoreCase ) &&
         ext.Equals( ".tpl", StringComparison.OrdinalIgnoreCase ) )
      related = $@"[tpl]\{stem}.tpl";
    else if ( hands && path.StartsWith( @"[tpl]\", StringComparison.OrdinalIgnoreCase ) &&
              ext.Equals( ".tpl_data", StringComparison.OrdinalIgnoreCase ) )
      related = $@"[tpl]\{stem}.tpl";
    else if ( path.StartsWith( @"[hkx]\amd64\", StringComparison.OrdinalIgnoreCase ) &&
              ext.Equals( ".hkx", StringComparison.OrdinalIgnoreCase ) )
      related = $@"[tpl]\{stem}.tpl";

    // A matching TPL is a related render model. The HKX entry still opens its own metadata.
    return related != null && previews.TryGetValue( related, out var target ) && target.AssetType == typeof( QCTemplateAsset )
      ? new( target, OpenByDefault: hands ) : null;
  }

  // Length-prefixed virtual path tokens. Treat the surrounding load instructions
  // as opaque. Never pass a path from the archive to the host file system.
  private static string[] SelectedReferences( Stream stream )
  {
    if ( stream.Length > 8 * 1024 * 1024 ) throw new InvalidDataException( "Oversized QC load list." );
    var bytes = new byte[checked((int)stream.Length)];
    stream.ReadExactly( bytes );
    var paths = new SortedSet<string>( StringComparer.OrdinalIgnoreCase );
    for ( int i = 4; i < bytes.Length; i++ )
    {
      if ( bytes[i] != '<' ) continue;
      int length = BinaryPrimitives.ReadInt32LittleEndian( bytes.AsSpan( i - 4, 4 ) );
      if ( length is < 5 or > 512 || length > bytes.Length - i ) continue;
      ReadOnlySpan<byte> token = bytes.AsSpan( i, length );
      int separator = token.IndexOf( (byte)'>' );
      if ( separator < 2 || separator + 2 >= length ||
        (token[separator + 1] != ':' && token[separator + 1] != '\\') ||
        token.ContainsAnyExceptInRange( (byte)32, (byte)126 ) ) continue;
      i += length - 1;
      if ( token.EndsWith( ".scn"u8 ) || token.EndsWith( ".bindsc"u8 ) ||
        token.EndsWith( ".cd_list"u8 ) || token.EndsWith( ".class_list"u8 ) ||
        token.EndsWith( ".tpl"u8 ) && (token.IndexOf( "pickup_"u8 ) >= 0 || token.IndexOf( "ability_cooldown"u8 ) >= 0 ||
          token.IndexOf( "armor"u8 ) >= 0 || token.IndexOf( "health"u8 ) >= 0 || token.IndexOf( "hourglass"u8 ) >= 0 ||
          token.IndexOf( "ammo"u8 ) >= 0 ) )
        paths.Add( Encoding.ASCII.GetString( token ) );
    }
    return paths.ToArray();
  }

  private static string DirectoryKey( string path )
  {
    int index = path.IndexOfAny( ['\\', '/'] );
    if ( index <= 0 ) return "root";
    var key = path[..index];
    return key.Length <= 80 && key.All( c => char.IsAsciiLetterOrDigit( c ) || c is '[' or ']' or '_' or '-' )
      ? key : "other";
  }
}

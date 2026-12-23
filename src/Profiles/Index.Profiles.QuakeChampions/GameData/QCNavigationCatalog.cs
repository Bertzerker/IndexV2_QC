using System.Text.Json;
using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using Serilog;

namespace Index.Profiles.QuakeChampions.GameData;

internal static class QCNavigationCatalog
{
  private static readonly JsonSerializerOptions Json = new( JsonSerializerDefaults.Web ) { WriteIndented = true };

  public static void AddNodes( IFileSystemDevice device, IFileSystemNode root )
  {
    var originals = root.EnumerateChildren().ToArray();
    var scenes = originals.Where( n => Path.GetExtension( n.Name ).ToLowerInvariant() is ".nav" or ".cd_list" )
      .GroupBy( n => Path.ChangeExtension( n.Name, null ), StringComparer.OrdinalIgnoreCase );
    foreach ( var scene in scenes )
    {
      string arena = Path.GetFileName( scene.Key );
      var nav = scene.FirstOrDefault( n => n.Name.EndsWith( ".nav", StringComparison.OrdinalIgnoreCase ) );
      var source = scene.FirstOrDefault( n => n.Name.EndsWith( ".cd_list", StringComparison.OrdinalIgnoreCase ) );
      var links = new List<NavLink>();
      var clues = new List<ItemClue>();
      string? linkError = null;
      if ( source != null )
      {
        try
        {
          using var stream = source.Open();
          links = QCNavLinks.Read( stream, clues );
        }
        catch ( Exception error ) when ( error is IOException or InvalidDataException or FormatException or KeyNotFoundException )
        {
          linkError = error.Message;
          clues.Clear();
          Log.Warning( error, "Could not read traversal links in {Scene}", source.Name );
        }
        root.AddChild( new QCGameDataFileNode( device, root, $"{arena}.item-clues.json", "item_clues", "Item clues",
          () => ToJson( new { arena, source = source.Name, error = linkError,
            note = "Scene actor origins, often lights or sounds. These are not verified pickup positions.",
            coordinateSystem = "QC scene units, Y up", filter = "ItemsPreset or pickup in actor overrides",
            count = clues.Count, clues } ),
          string.Join( '\n', clues.Select( c => $"{c.Actor} {c.Evidence}" ) ) ) );
      }

      if ( nav == null ) continue;
      root.AddChild( new QCGameDataFileNode( device, root, $"[navigation]\\{arena}.json", "navigation", "Navigation meshes",
        () =>
        {
          using var stream = nav.Open();
          return ToJson( new { arena, source = nav.Name, havokVersion = "hk_2014.2.5-r1",
            coordinateSystem = "QC scene units, Y up", mesh = QCNavMesh.Read( stream ),
            linkSource = source?.Name, linkError, links } );
        }, "bot navigation paths polygons navmesh" ) );

      foreach ( var (link, index) in links.Select( (link, i) => (link, i) ) )
      {
        var actor = link.Actor.IndexOfAny( Path.GetInvalidFileNameChars() ) < 0 ? link.Actor : $"actor-{index}";
        root.AddChild( new QCGameDataFileNode( device, root, $"[navigation]\\{arena}\\{arena}.{actor}.json",
          "nav_link", $"Traversal links · {arena}", () => ToJson( new { arena, source = source?.Name, link } ),
          $"bot navigation traversal {link.MovementType}" ) );
      }
    }
  }

  private static Stream ToJson<T>( T value ) => new MemoryStream( JsonSerializer.SerializeToUtf8Bytes( value, Json ), false );
}

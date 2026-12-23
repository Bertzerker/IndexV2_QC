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
    var scenes = originals.Where( n => Path.GetExtension( n.Name ).ToLowerInvariant() is ".nav" or ".cd_list" or ".class_list" or ".lg" )
      .GroupBy( n => Path.ChangeExtension( n.Name, null ), StringComparer.OrdinalIgnoreCase );
    foreach ( var scene in scenes )
    {
      string arena = Path.GetFileName( scene.Key );
      var nav = scene.FirstOrDefault( n => n.Name.EndsWith( ".nav", StringComparison.OrdinalIgnoreCase ) );
      var source = scene.FirstOrDefault( n => n.Name.EndsWith( ".cd_list", StringComparison.OrdinalIgnoreCase ) );
      var links = new List<NavLink>();
      var clues = new List<ItemClue>();
      var actors = new List<SceneActor>();
      string? linkError = null;
      if ( source != null )
      {
        try
        {
          using var stream = source.Open();
          links = QCNavLinks.Read( stream, clues, actors );
        }
        catch ( Exception error ) when ( error is IOException or InvalidDataException or FormatException or KeyNotFoundException )
        {
          linkError = error.Message;
          clues.Clear();
          actors.Clear();
          Log.Warning( error, "Could not read traversal links in {Scene}", source.Name );
        }
        var level = scene.OfType<QCSceneResourceFileNode>().FirstOrDefault();
        var classesFile = scene.FirstOrDefault( n => n.Name.EndsWith( ".class_list", StringComparison.OrdinalIgnoreCase ) );
        var table = originals.FirstOrDefault( n => n.Name.Equals( @"[scene]\sm_obj_tbl.tbl", StringComparison.OrdinalIgnoreCase ) );
        var errors = new List<string>();
        if ( linkError != null ) errors.Add( linkError );
        T[] Optional<T>( IFileSystemNode? file, Func<Stream, T[]> read )
        {
          if ( file == null ) return [];
          try
          {
            using var stream = file.Open();
            return read( stream );
          }
          catch ( Exception error ) when ( error is InvalidDataException or IOException )
          {
            errors.Add( $"{file.Name}: {error.Message}" );
            Log.Warning( error, "Skipping QC scene companion {File}", file.Name );
            return [];
          }
        }
        var classes = Optional( classesFile, QCSceneLists.ReadClasses );
        var bindings = Optional( table, QCSceneLists.ReadBindings );
        var lookup = classes.Where( c => c.Template != null ).ToLookup( c => c.Name, c => c.Template, StringComparer.OrdinalIgnoreCase );
        var resolved = actors.Select( a => a.Template == null && a.Type != null
          ? a with { Template = lookup[a.Type].FirstOrDefault() } : a ).ToArray();
        if ( level != null ) level.Actors = resolved;
        var local = originals.OfType<QCTemplateResourceFileNode>()
          .Select( n => Path.GetFileNameWithoutExtension( n.Name ) ).ToHashSet( StringComparer.OrdinalIgnoreCase );
        int templateReferences = resolved.Count( a => a.Template != null );
        int localReferences = resolved.Count( a => a.Template != null && local.Contains( a.Template ) );
        root.AddChild( new QCGameDataFileNode( device, root, $"{arena}.scene-objects.json", "scene_objects", "Scene objects",
          () => ToJson( new { arena, level = level?.Name, actorsFile = source.Name, classesFile = classesFile?.Name,
            bindingsFile = table?.Name, errors, coordinateSystem = "QC scene units, Y up",
            actorCount = resolved.Length, classCount = classes.Length, templateReferences, localReferences,
            bindingCount = bindings.Length, note = "Actor origins and template references. Table bindings are listed separately from placed objects.",
            actors = resolved, classes, bindings } ),
          string.Join( '\n', resolved.Select( a => $"{a.Name} {a.Type} {a.Template}" )
            .Concat( classes.Select( c => $"{c.Name} {c.Type} {c.Template}" ) )
            .Concat( bindings.Select( b => $"{b.Target} {b.Template}" ) ) ) ) );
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

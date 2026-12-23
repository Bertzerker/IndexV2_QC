using System.Text.Json;
using Index.Profiles.QuakeChampions.FileSystem;
using Index.Profiles.QuakeChampions.FileSystem.Files;

// Read-only integration check against a local build 25461848 installation.
if ( args.Length != 1 ) throw new ArgumentException( "Expected the QC installation directory." );
string root = Path.Combine( args[0], "client" );
var loader = new QCFileSystemLoader();
loader.SetBasePath( root );
var devices = await loader.LoadDevices();
try
{
  int total = 0, scenes = 0, templates = 0, lists = 0, cooldown = 0;
  int actors = 0, classes = 0, references = 0, bindings = 0;
  var shared = devices.Single( d => Path.GetFileName( d.Root.Name ) == "shared.pak" )
    .EnumerateFiles().OfType<QCTemplateResourceFileNode>()
    .Select( n => Path.GetFileNameWithoutExtension( n.Name ) ).ToHashSet( StringComparer.OrdinalIgnoreCase );
  var archives = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
  foreach ( var device in devices )
  {
    string archive = Path.GetFileName( device.Root.Name );
    if ( !archives.Add( archive ) ) throw new InvalidDataException( $"Duplicate archive {archive}" );
    var entries = device.EnumerateFiles().OfType<QCFileSystemNode>().ToArray();
    var files = entries.Where( n => n is not QCGameDataFileNode ).ToDictionary( n => n.Name, n => n.SizeInBytes );
    var data = entries.OfType<QCGameDataFileNode>().ToArray();
    total += files.Count;
    foreach ( var node in data.Where( n => n.DataKind == "pak_directory" ) )
    {
      using var stream = node.Open();
      using var page = JsonDocument.Parse( stream );
      foreach ( var row in page.RootElement.GetProperty( "entries" ).EnumerateArray() )
      {
        var path = row.GetProperty( "path" ).GetString();
        if ( !files.Remove( path, out var size ) || size != row.GetProperty( "bytes" ).GetInt64() )
          throw new InvalidDataException( $"Unexpected directory entry {archive}/{path}" );
      }
    }
    if ( files.Count != 0 ) throw new InvalidDataException( $"Incomplete directory for {archive}" );
    if ( entries.OfType<QCSceneResourceFileNode>().Any() )
    {
      var catalog = data.Single( n => n.DataKind == "scene_objects" );
      using var stream = catalog.Open();
      using var page = JsonDocument.Parse( stream );
      var info = page.RootElement;
      var local = entries.OfType<QCTemplateResourceFileNode>().Select( n => Path.GetFileNameWithoutExtension( n.Name ) )
        .ToHashSet( StringComparer.OrdinalIgnoreCase );
      var list = info.GetProperty( "actors" );
      var types = info.GetProperty( "classes" );
      var table = info.GetProperty( "bindings" );
      if ( info.GetProperty( "errors" ).GetArrayLength() > 0 || list.GetArrayLength() == 0 || types.GetArrayLength() == 0 )
        throw new InvalidDataException( $"Incomplete scene companions for {archive}" );
      var models = list.EnumerateArray().Select( a => a.GetProperty( "template" ).GetString() )
        .Where( name => name != null ).ToArray();
      if ( models.Any( name => !local.Contains( name ) && !shared.Contains( name ) ) ||
           table.EnumerateArray().Any( b => !local.Contains( b.GetProperty( "template" ).GetString() ) ) )
        throw new InvalidDataException( $"Unresolved model on {archive}" );
      if ( archive == "awoken.pak" && (list.GetArrayLength() != 423 || types.GetArrayLength() != 25 ||
           models.Length != 106 || models.Count( local.Contains ) != 22 || table.GetArrayLength() != 22) )
        throw new InvalidDataException( "Unexpected Awoken scene counts." );
      actors += list.GetArrayLength();
      classes += types.GetArrayLength();
      references += models.Length;
      bindings += table.GetArrayLength();
    }
    foreach ( var node in data.Where( n => n.DataKind == "item_clues" ) )
    {
      using var stream = node.Open();
      using var page = JsonDocument.Parse( stream );
      var info = page.RootElement;
      var clues = info.GetProperty( "clues" );
      if ( info.GetProperty( "error" ).ValueKind != JsonValueKind.Null ||
           clues.GetArrayLength() != info.GetProperty( "count" ).GetInt32() )
        throw new InvalidDataException( $"Failed to inspect {archive}" );
      if ( archive == "awoken.pak" && (clues.GetArrayLength() != 4 ||
           clues.EnumerateArray().Any( c => !c.GetProperty( "actor" ).GetString().StartsWith( "lighting__" ) )) )
        throw new InvalidDataException( "Unexpected Awoken light evidence." );
      if ( clues.GetArrayLength() > 0 ) Console.WriteLine( $"{archive} · {clues.GetArrayLength()} scene clues" );
      scenes++;
    }
    foreach ( var node in data.Where( n => n.DataKind == "load_refs" ) )
    {
      using var stream = node.Open();
      using var page = JsonDocument.Parse( stream );
      lists++;
      if ( page.RootElement.GetProperty( "paths" ).EnumerateArray()
        .Any( p => p.GetString() == @"<tpl>\ability_cooldown.tpl" ) ) cooldown++;
    }
    if ( archive != "initial.pak" ) continue;
    var preset = data.Single( n => n.Name.EndsWith( @"\presets\DEFAULT.json" ) );
    using var presetStream = preset.Open();
    using var presetPage = JsonDocument.Parse( presetStream );
    if ( !presetPage.RootElement.GetProperty( "data" ).GetProperty( "itemSpawning" ).GetProperty( "healthSpawns" ).GetBoolean() )
      throw new InvalidDataException( "DEFAULT preset regression." );
    templates = data.Count( n => n.DataKind == "pickup_template" );
    foreach ( string type in new[] { "PickupSpawnerBig", "PickupSpawnerSmall", "PickupItemAbilityCooldownClient" } )
    {
      var node = data.Single( n => n.DataKind == "pickup_template" && n.Name.EndsWith( $@"\{type}.json" ) );
      using var stream = node.Open();
      using var page = JsonDocument.Parse( stream );
      var records = page.RootElement.GetProperty( "data" ).GetProperty( "records" );
      string expected = type.StartsWith( "PickupSpawner" ) ? "cooldown" : "PickupAbilityCooldown";
      if ( !records.EnumerateArray().Any( r => r.GetProperty( "value" ).GetString() == expected ) )
        throw new InvalidDataException( $"Missing cooldown label in {type}." );
    }
  }
  Console.WriteLine( $"{actors} actors, {classes} classes, {references} template references, {bindings} table bindings" );
  Console.WriteLine( $"{archives.Count} archives, {total} indexed paths, {scenes} scene reports, {templates} template types, {cooldown}/{lists} load lists mention ability_cooldown.tpl" );
  if ( !archives.SetEquals( Directory.EnumerateFiles( Path.Combine( root, "preload", "paks" ), "*.pak" ).Select( Path.GetFileName ) )
       || scenes != 29 || lists != 31 || templates == 0 || cooldown < 2 )
    throw new InvalidDataException( "Incomplete QC catalog." );
}
finally
{
  foreach ( var device in devices ) device.Dispose();
}

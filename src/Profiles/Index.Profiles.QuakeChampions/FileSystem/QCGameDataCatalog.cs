using System.Text.Json;
using Index.Domain.FileSystem;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using Index.Profiles.QuakeChampions.Gameplay;
using Serilog;

namespace Index.Profiles.QuakeChampions.FileSystem;

internal static class QCGameDataCatalog
{
  private const string ScriptEntry = @"[ssl_cache]\_\initial_release.sslbundle";
  private const string BindingEntry = @"[ps]\_\binary_descs_client.bindsc";
  private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

  internal static void AddNodes( IFileSystemDevice device, IFileSystemNode root )
  {
    var entries = root.EnumerateChildren().ToArray();
    var scripts = entries.FirstOrDefault( n => n.Name.Replace( '/', '\\' ).Equals( ScriptEntry, StringComparison.OrdinalIgnoreCase ) );
    if ( scripts == null ) return;
    try
    {
      var modules = QcScriptBundle.Read( Read( scripts ) );
      var classes = new Dictionary<string, ScriptClass>( StringComparer.Ordinal );
      foreach ( var (moduleName, bytes) in modules )
      {
        bool bot = moduleName.StartsWith( "bots." ) || moduleName.StartsWith( "ssl.lib.behaviour_tree." ) ||
          moduleName.StartsWith( "extensions.ai." ) || moduleName is "network.bots_backend_config_data" or "main.sync_obj.debug_sync_obj";
        bool rules = moduleName.StartsWith( "main.game.game_modes." );
        bool schema = moduleName.StartsWith( "attributes." ) || moduleName is "characters.characters" or
          "damagable.quake_damage_types_list" or "weapons.weapon_type_grade_identificators" or "weapons.weapon_user.weapons";
        if ( !bot && !rules && !schema ) continue;
        var module = QcScriptBundle.Decode( moduleName, bytes );
        foreach ( var cls in module.Classes ) classes[cls.Name] = cls;
        if ( bot || rules )
        {
          string kind = bot ? "bot_logic" : "game_mode", group = bot ? "Bot Logic" : "Game Mode Scripts";
          string search = string.Join( " ", module.Symbols );
          Add( kind, group, "modules", moduleName, ScriptEntry, module.Describe(), search );
        }
      }
      var bindings = entries.FirstOrDefault( n => n.Name.Replace( '/', '\\' ).Equals( BindingEntry, StringComparison.OrdinalIgnoreCase ) );
      if ( bindings == null ) return;
      var db = new QcGameplayBindings( Read( bindings ), classes );
      foreach ( int id in db.ObjectsOfType( "BotsWorldStateBotSettings" ) )
      {
        var profiles = db.References( id, "skillSettings" );
        foreach ( var (tier, target) in profiles )
          Add( "bot_profile", "Bot Profiles", "profiles", tier, BindingEntry, db.Resolve( target ) );
        var choices = db.DecodeField( id, "weaponSelectionSettings" );
        var preferences = db.DecodeField( id, "weaponSelectionPreferences" );
        Add( "bot_logic", "Bot Logic", "settings", "weapon_selection", BindingEntry,
          new { weaponSelectionSettings = choices, weaponSelectionPreferences = preferences } );
      }
      foreach ( int id in db.ObjectsOfType( "GameModeSettingsDataPresets" ) )
        foreach ( var (name, target) in db.References( id, "presets" ) )
          Add( "game_mode", "Game Mode Rules", "presets", name, BindingEntry, db.Resolve( target ) );
      foreach ( var group in db.PickupTemplates().GroupBy( x => x.Type ) )
        Add( "pickup_template", "Pickup templates", "descriptors", group.Key, BindingEntry,
          new { note = "Global item descriptors. No map association inferred.", records = group.ToArray() } );
    }
    catch ( Exception error ) when ( error is IOException or InvalidDataException or ArgumentException or OverflowException or KeyNotFoundException )
    {
      Log.Warning( error, "Could not decode gameplay data from {Pak}", root.Name );
    }

    void Add( string kind, string group, string folder, string name, string source, object data, string search = "" )
    {
      // The serialized payload belongs to this file system instance; no cache survives a game update.
      if ( name.Length == 0 || name.Length > 220 || name.Contains( ".." ) ||
           name.Any( c => !char.IsAsciiLetterOrDigit( c ) && c is not ('.' or '_' or '-') ) )
        throw new InvalidDataException( "Invalid gameplay resource name." );
      var payload = JsonSerializer.SerializeToUtf8Bytes( new { kind, name, source, data }, Json );
      root.AddChild( new QCGameDataFileNode( device, root, $@"[gameplay]\{kind}\{folder}\{name}.json",
        kind, group, () => new MemoryStream( payload, writable: false ),
        search.Length == 0 ? System.Text.Encoding.UTF8.GetString( payload ) : search ) );
    }
  }

  private static byte[] Read( IFileSystemNode node )
  {
    using var stream = node.Open();
    if ( stream.Length > 128 * 1024 * 1024 ) throw new InvalidDataException( "QC gameplay resource too large." );
    var data = new byte[checked((int)stream.Length)];
    stream.ReadExactly( data );
    return data;
  }
}

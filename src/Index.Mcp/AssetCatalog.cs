using Index.Domain.Assets;
using Index.Domain.Assets.Audio;
using Index.Domain.FileSystem;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Assets;
using Index.Profiles.QuakeChampions.FileSystem;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using Prism.Ioc;

namespace Index.Mcp;

internal sealed record AssetHit( string Id, string Kind, string Name, string Archive, string? BankId = null, int? SampleIndex = null );
internal sealed record CatalogEntry( AssetHit Hit, IAssetReference Reference );

internal sealed class AssetCatalog( string client, IContainerProvider provider )
{
  private readonly Dictionary<string, CatalogEntry> entries = new( StringComparer.Ordinal );
  private readonly HashSet<string> indexedBanks = new();
  private bool loaded;

  // AssetTools serializes calls. Only keep names and file references between calls.
  public async Task Initialize()
  {
    if ( loaded ) return;
    var fileSystem = provider.Resolve<IFileSystem>();
    var loader = new QCFileSystemLoader();
    loader.SetBasePath( client );
    await fileSystem.LoadDevices( loader );
    provider.Resolve<IAssetManager>().InitializeFromFileSystem( fileSystem );
    foreach ( var node in fileSystem.EnumerateFiles().OfType<IFileSystemAssetNode>().Where( n => !n.IsHidden ) )
    {
      var kind = node is QCGameDataFileNode data ? data.DataKind : node.AssetType switch
      {
        var t when t == typeof( QCSceneAsset ) => "map",
        var t when t == typeof( QCTemplateAsset ) => node.BrowserGroup switch
          { "Characters" => "character", "Weapons" => "weapon", _ => "model" },
        var t when t == typeof( QCSoundBankAsset ) => "bank",
        _ => null
      };
      if ( kind is null ) continue;
      var archive = node.Device.Root.Name.Replace( '\\', '/' ).TrimStart( '/' );
      var id = $"{kind}:{archive}::{node.Name.Replace( '\\', '/' )}";
      string name = kind == "pak_entry" ? node.DisplayName : node.Name;
      entries.Add( id, new( new( id, kind, name, archive ), new AssetReference( node ) ) );
    }
    loaded = true;
  }

  public CatalogEntry Get( string id ) => entries.TryGetValue( id, out var item ) ? item :
    throw new ArgumentException( "Unknown asset ID. Use search_assets to find an exact ID." );

  public IEnumerable<AssetHit> Search( string query, string kind, string? bankId )
  {
    var words = query.Split( (char[]?)null, StringSplitOptions.RemoveEmptyEntries );
    return entries.Values.Where( entry => kind == "all" || kind == entry.Hit.Kind ||
        (kind == "model" && entry.Hit.Kind is "character" or "weapon") )
      .Where( entry => bankId == null || entry.Hit.BankId == bankId || entry.Hit.Id == bankId )
      .Where( entry => words.All( word => entry.Hit.Name.Contains( word, StringComparison.OrdinalIgnoreCase ) ||
        entry.Hit.Id.Contains( word, StringComparison.OrdinalIgnoreCase ) ||
        (entry.Reference.Node is QCGameDataFileNode data && data.SearchText.Contains( word, StringComparison.OrdinalIgnoreCase )) ) )
      .Select( entry => entry.Hit )
      .OrderBy( hit => hit.Id, StringComparer.Ordinal );
  }

  public async Task IndexSamples( string? bankId, CancellationToken token )
  {
    var banks = bankId == null
      ? entries.Values.Where( x => x.Hit.Kind == "bank" ).ToArray()
      : new[] { Get( bankId ) };
    foreach ( var bank in banks )
    {
      token.ThrowIfCancellationRequested();
      if ( bank.Hit.Kind != "bank" ) throw new ArgumentException( "bank_id must identify a bank." );
      if ( indexedBanks.Contains( bank.Hit.Id ) ) continue;
      using var context = new AssetLoadContext();
      var asset = await Load<ISoundBankAsset>( bank.Reference, context, token );
      for ( int index = 0; index < asset.SampleNames.Count; index++ )
      {
        var id = SampleId( bank.Hit.Id, index );
        entries.Add( id, new( new( id, "sample", asset.SampleNames[index], bank.Hit.Archive, bank.Hit.Id, index ), bank.Reference ) );
      }
      indexedBanks.Add( bank.Hit.Id );
    }
  }

  // Resolve previously returned sample IDs directly, including across server restarts.
  public async Task<CatalogEntry> Resolve( string id, CancellationToken token )
  {
    if ( id.StartsWith( "sample:", StringComparison.Ordinal ) && !entries.ContainsKey( id ) )
    {
      var split = id.LastIndexOf( '#' );
      if ( split > 7 && int.TryParse( id.AsSpan( split + 1 ), out _ ) )
        await IndexSamples( "bank:" + id[7..split], token );
    }
    return Get( id );
  }

  private static string SampleId( string bank, int index ) => $"sample:{bank[5..]}#{index}";

  public async Task<T> Load<T>( IAssetReference reference, AssetLoadContext context, CancellationToken token ) where T : class, IAsset
  {
    token.ThrowIfCancellationRequested();
    var job = provider.Resolve<IAssetManager>().LoadAsset<T>( reference, context );
    using var registration = token.Register( job.Cancel );
    await job.Completion;
    token.ThrowIfCancellationRequested();
    if ( job.State != JobState.Completed || job.Result == null )
      throw new InvalidDataException( $"Cannot load {reference.Node.Name}: {job.Exception?.GetBaseException().Message ?? job.State.ToString()}", job.Exception );
    return job.Result;
  }
}

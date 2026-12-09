using System.ComponentModel;
using Index.Domain.Assets;
using Index.Domain.Assets.Audio;
using Index.Domain.Assets.Meshes;
using Index.Jobs;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Prism.Ioc;

namespace Index.Mcp;

internal sealed record SearchPage( int Total, int Offset, int? NextOffset, IReadOnlyList<AssetHit> Items );

internal sealed class AssetTools( AssetCatalog catalog, ExportDirectory output, IContainerProvider provider )
{
  // The job/texture pipeline can use several GB for a single scene.
  private readonly SemaphoreSlim operation = new( 1, 1 );
  private static readonly string[] Kinds = ["all", "map", "model", "character", "weapon", "bank", "sample"];

  [McpServerTool( Name = "search_assets", ReadOnly = true, OpenWorld = false, UseStructuredContent = true )]
  [Description( "Search local Quake Champions assets. Results include stable IDs for export. All whitespace-separated query words must match the name or archive path, in any order. Model includes characters and weapons." )]
  public Task<SearchPage> Search(
    [Description( "Partial asset name, sample name, bank or archive path; empty lists assets." )] string query = "",
    [Description( "all, map, model, character, weapon, bank or sample." )] string kind = "all",
    [Description( "Optional bank ID from a previous search; limits results to this bank and its samples." )] string? bank_id = null,
    [Description( "Zero-based result offset. Use nextOffset for the next page." )] int offset = 0,
    [Description( "Page size, 1 through 100." )] int limit = 30,
    CancellationToken cancellationToken = default ) => Run( async () =>
  {
    if ( offset < 0 || limit is < 1 or > 100 ) throw new ArgumentException( "Use offset >= 0 and limit between 1 and 100." );
    if ( !Kinds.Contains( kind ) ) throw new ArgumentException( $"Unknown kind. Expected {string.Join( ", ", Kinds )}." );
    if ( bank_id != null && catalog.Get( bank_id ).Hit.Kind != "bank" ) throw new ArgumentException( "bank_id must identify a bank." );
    if ( kind is "all" or "sample" ) await catalog.IndexSamples( bank_id, cancellationToken );
    var matches = catalog.Search( query, kind, bank_id ).ToArray();
    var items = matches.Skip( offset ).Take( limit ).ToArray();
    var next = (long)offset + items.Length;
    return new SearchPage( matches.Length, offset, next < matches.Length ? (int)next : null, items );
  }, cancellationToken );

  [McpServerTool( Name = "export_asset", Destructive = true, OpenWorld = false, UseStructuredContent = true )]
  [Description( "Export one exact search result to a directory under the configured output root. A bank exported to audio produces one file per sample. Completed files appear only after conversion succeeds." )]
  public Task<ExportReceipt> Export(
    [Description( "Exact id returned by search_assets." )] string id,
    [Description( "iqm for models; q3/q4 for maps; wav, ogg or mp3 for banks or individual samples; bank for the original bank bytes." )] string format,
    [Description( "Relative output directory such as models/ranger. The result lists paths relative to it." )] string destination,
    [Description( "Permit replacement of matching files in an existing destination, retaining unrelated files." )] bool overwrite = false,
    [Description( "Q3/Q4 only. Maximum patches after mesh reduction; default 12000." )] int patch_limit = 12000,
    [Description( "Q3/Q4 only. Keep full triangle detail, bypassing patch_limit." )] bool full_detail = false,
    [Description( "Q3/Q4 only. Quake map units per source unit." )] float map_scale = 32,
    [Description( "IQM/Q3/Q4. Include locally available diffuse textures and applicable material sidecars." )] bool textures = true,
    CancellationToken cancellationToken = default ) => Run( async () =>
  {
    if ( patch_limit < 1 || !float.IsFinite( map_scale ) || map_scale <= 0 )
      throw new ArgumentException( "patch_limit and map_scale must be positive." );
    var entry = await catalog.Resolve( id, cancellationToken );
    format = format.ToLowerInvariant();
    var valid = entry.Hit.Kind switch
    {
      "map" => format is "q3" or "q4",
      "bank" => format is "bank" or "wav" or "ogg" or "mp3",
      "sample" => format is "wav" or "ogg" or "mp3",
      _ => format == "iqm"
    };
    if ( !valid ) throw new ArgumentException( $"Cannot export {entry.Hit.Kind} to {format}." );
    return await output.Write( destination, overwrite, async stage =>
    {
      using var context = new AssetLoadContext();
      if ( format == "bank" )
      {
        using var bank = entry.Reference.Node.Open();
        var target = Path.Combine( stage, Path.GetFileName( entry.Reference.Node.Name ) );
        await using var file = new FileStream( target, FileMode.CreateNew, FileAccess.Write );
        await bank.CopyToAsync( file, cancellationToken );
      }
      else if ( entry.Hit.Kind is "bank" or "sample" )
      {
        var bank = await catalog.Load<ISoundBankAsset>( entry.Reference, context, cancellationToken );
        var codec = Enum.Parse<SoundClipFormat>( format, ignoreCase: true );
        int[]? samples = entry.Hit.SampleIndex is int index ? [index] : null;
        await bank.ExportClipsAsync( stage, codec, samples, overwrite: false, cancellationToken );
      }
      else
      {
        var mesh = await catalog.Load<MeshAsset>( entry.Reference, context, cancellationToken );
        var options = new MeshAssetExportOptions
        {
          ExportFormat = format switch { "q3" => MeshExportFormat.Quake3Map, "q4" => MeshExportFormat.Quake4Map, _ => MeshExportFormat.IQM },
          ExportPath = stage, MapPatchLimit = patch_limit, MapFullDetail = full_detail,
          MapUnitsPerSceneUnit = map_scale, ExportTextures = textures, RemoveLODs = true, RemoveVolumes = true
        };
        using var parameters = new ParameterCollection();
        parameters.Set( "Asset", mesh );
        parameters.Set( "AssetReference", entry.Reference );
        parameters.Set( "Options", options );
        var job = new MeshAssetExportJob( provider, parameters );
        using var registered = cancellationToken.Register( job.Cancel );
        await job.Execute();
        cancellationToken.ThrowIfCancellationRequested();
        if ( job.State != JobState.Completed )
          throw new IOException( job.Exception?.GetBaseException().Message ?? $"Mesh export {job.State}", job.Exception );
      }
    }, cancellationToken );
  }, cancellationToken );

  private async Task<T> Run<T>( Func<Task<T>> action, CancellationToken token )
  {
    await operation.WaitAsync( token );
    try
    {
      await catalog.Initialize();
      return await action();
    }
    catch ( Exception error ) when ( error is not OperationCanceledException and not OutOfMemoryException )
    {
      throw new McpException( error.Message, error );
    }
    finally { operation.Release(); }
  }
}

using DryIoc;
using Index.Domain.Assets;
using Index.Domain.FileSystem;
using Index.Jobs;
using Index.Textures;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Prism.DryIoc;

namespace Index.Mcp;

internal static class Program
{
  private const string Usage = "Usage: Index.Mcp --game-dir <QC installation or client> --output-dir <export directory>";

  public static async Task<int> Main( string[] args )
  {
    if ( args is ["--help"] )
    {
      Console.Error.WriteLine( Usage );
      return 0;
    }

    try
    {
      if ( args.Length != 4 ) throw new ArgumentException( Usage );
      var paths = new Dictionary<string, string> { [args[0]] = args[1], [args[2]] = args[3] };
      if ( !paths.TryGetValue( "--game-dir", out var game ) || !paths.TryGetValue( "--output-dir", out var output ) ||
        string.IsNullOrWhiteSpace( game ) || string.IsNullOrWhiteSpace( output ) )
        throw new ArgumentException( Usage );

      var client = Path.GetFullPath( game );
      if ( Directory.Exists( Path.Combine( client, "client" ) ) ) client = Path.Combine( client, "client" );
      if ( !Directory.Exists( Path.Combine( client, "preload", "paks" ) ) )
        throw new DirectoryNotFoundException( $"Missing QC client/preload/paks under {game}." );

      // Keep framework/plugin diagnostics off the JSON-RPC transport.
      var stdout = Console.OpenStandardOutput();
      Console.SetOut( Console.Error );

      using var container = new Container( Rules.Default.WithConcreteTypeDynamicRegistrations()
        .With( Made.Of( FactoryMethod.ConstructorWithResolvableArguments ) ).WithoutFastExpressionCompiler() );
      var provider = new DryIocContainerExtension( container );
      container.Register<IJobManager, JobManager>( Reuse.Singleton );
      container.Register<IAssetManager, AssetManager>( Reuse.Singleton );
      container.Register<IFileSystem, FileSystem>( Reuse.Singleton );
      container.Register<IDxgiTextureService, DxgiTextureService>();

      var catalog = new AssetCatalog( client, provider );
      var tools = new AssetTools( catalog, new ExportDirectory( output ), provider );
      var options = new McpServerOptions
      {
        ServerInfo = new Implementation { Name = "index-qc", Version = "1.0.0" },
        ToolCollection = new()
        {
          McpServerTool.Create( typeof( AssetTools ).GetMethod( nameof( AssetTools.Search ) )!, tools ),
          McpServerTool.Create( typeof( AssetTools ).GetMethod( nameof( AssetTools.Clips ) )!, tools ),
          McpServerTool.Create( typeof( AssetTools ).GetMethod( nameof( AssetTools.Export ) )!, tools )
        }
      };
      await using var transport = new StreamServerTransport( Console.OpenStandardInput(), stdout, "index-qc" );
      await using var server = McpServer.Create( transport, options );
      await server.RunAsync();
      return 0;
    }
    catch ( Exception error )
    {
      Console.Error.WriteLine( error.Message );
      return 1;
    }
  }
}

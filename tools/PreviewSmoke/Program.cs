using System.IO;
using System.Windows.Threading;
using DryIoc;
using Index.Domain.Assets;
using Index.Domain.Assets.Meshes;
using Index.Domain.FileSystem;
using Index.Jobs;
using Index.Modules.MeshEditor.ViewModels;
using Index.Profiles.QuakeChampions.FileSystem;
using Index.Textures;
using Prism.DryIoc;

internal static class Program
{
  [STAThread]
  private static int Main( string[] args )
  {
    if ( args.Length < 2 )
    {
      Console.Error.WriteLine( @"Usage: PreviewSmoke <QC installation or client directory> <archive entry> [...], e.g. ""[scene]\awoken.lg""" );
      return 2;
    }

    var dispatcher = Dispatcher.CurrentDispatcher;
    int exitCode = 0;
    dispatcher.BeginInvoke( new Action( async () =>
    {
      try { await Run( args ); }
      catch ( Exception error )
      {
        Console.Error.WriteLine( error );
        exitCode = 1;
      }
      finally { dispatcher.BeginInvokeShutdown( DispatcherPriority.Normal ); }
    } ) );
    Dispatcher.Run();
    return exitCode;
  }

  private static async Task Run( string[] args )
  {
    using var container = new Container( Rules.Default.WithConcreteTypeDynamicRegistrations()
      .With( Made.Of( FactoryMethod.ConstructorWithResolvableArguments ) ).WithoutFastExpressionCompiler() );
    var provider = new DryIocContainerExtension( container );
    container.Register<IJobManager, JobManager>( Reuse.Singleton );
    container.Register<IAssetManager, AssetManager>( Reuse.Singleton );
    container.Register<IFileSystem, FileSystem>( Reuse.Singleton );
    container.Register<IDxgiTextureService, DxgiTextureService>();

    var root = Path.GetFullPath( args[0] );
    var client = Path.Combine( root, "client" );
    var loader = new QCFileSystemLoader();
    loader.SetBasePath( Directory.Exists( client ) ? client : root );
    var fileSystem = container.Resolve<IFileSystem>();
    await fileSystem.LoadDevices( loader );
    var assets = container.Resolve<IAssetManager>();
    assets.InitializeFromFileSystem( fileSystem );

    foreach ( var entry in args.Skip( 1 ) )
    {
      var reference = assets.GetAssetReferencesOfType<IMeshAsset>().FirstOrDefault(
        r => string.Equals( r.Node.Name, entry, StringComparison.OrdinalIgnoreCase ) );
      if ( reference is null ) throw new FileNotFoundException( "No such mesh entry", entry );
      var job = assets.LoadAsset<IMeshAsset>( reference );
      await job.Completion.WaitAsync( TimeSpan.FromMinutes( 10 ) );
      if ( job.State != JobState.Completed )
        throw new InvalidDataException( $"Could not load {entry}", job.Exception );

      var asset = job.Result;
      using var context = asset.AssetLoadContext;
      using var preview = new SceneViewModel( provider );
      await Task.Run( () => preview.ApplyMeshAsset( asset ) );
      if ( !preview.TryGetVisibleBounds( out var bounds ) || !float.IsFinite( bounds.Size.Length() ) || bounds.Size.Length() <= 0 )
        throw new InvalidDataException( $"Empty or invalid 3D preview for {entry}" );
      var visible = preview.Nodes.Cast<ModelNodeViewModel>().Count( n => n.IsVisible );
      Console.WriteLine( $"{entry}: {visible} visible meshes, {asset.AssimpScene.Meshes.Sum( m => (long)m.FaceCount )} faces, {asset.Textures.Values.Count( t => t.Images?.Count > 0 )} texture previews" );
    }
  }
}

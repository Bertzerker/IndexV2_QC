using System.IO;
using System.Windows.Threading;
using DryIoc;
using Index.Domain.Assets;
using Index.Domain.Assets.Meshes;
using Index.Domain.FileSystem;
using Index.Jobs;
using Index.Modules.MeshEditor.ViewModels;
using Index.Profiles.QuakeChampions.FileSystem;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using System.Text.Json;
using Index.Textures;
using Prism.DryIoc;
using HelixToolkit.SharpDX.Core.Model.Scene;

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
    // Reverse archive registration to expose collisions between identically named scene templates.
    bool reverse = args.Contains( "--reverse" );
    var devices = (await loader.LoadDevices()).OrderBy( d => d.Root.Name, StringComparer.Ordinal );
    foreach ( var device in reverse ? devices.Reverse() : devices )
      fileSystem.AttachDevice( device );
    var assets = container.Resolve<IAssetManager>();
    assets.InitializeFromFileSystem( fileSystem );

    foreach ( var argument in args.Skip( 1 ).Where( a => a != "--reverse" ) )
    {
      var selected = argument.Split("::",2,StringSplitOptions.None);
      var entry = selected[0];
      var reference = assets.GetAssetReferencesOfType<IMeshAsset>().FirstOrDefault(
        r => string.Equals( r.Node.Name, entry, StringComparison.OrdinalIgnoreCase ) );
      if ( reference is null ) throw new FileNotFoundException( "No such mesh entry", entry );
      var job = assets.LoadAsset<IMeshAsset>( reference );
      await job.Completion.WaitAsync( TimeSpan.FromMinutes( 10 ) );
      if ( job.State != JobState.Completed )
        throw new InvalidDataException( $"Could not load {entry}", job.Exception );

      var asset = job.Result;
      if ( asset.IsLevel )
      {
        var catalog = reference.Node.Device.EnumerateFiles().OfType<QCGameDataFileNode>()
          .Single( n => n.DataKind == "scene_objects" );
        using var stream = catalog.Open();
        using var page = JsonDocument.Parse( stream );
        var actors = page.RootElement.GetProperty( "actors" ).EnumerateArray()
          .Where( a => a.GetProperty( "template" ).ValueKind == JsonValueKind.String ).ToArray();
        var foreign = asset.AssetLoadContext.LoadedAssets.Keys
          .Where( r => r.Node.Device != reference.Node.Device && r.Node.Name.StartsWith( @"[scene]\" ) ).ToList();
        foreach ( var group in foreign.GroupBy( r => r.Node.Device.Root.Name ) )
          Console.WriteLine( $"Foreign scene assets from {group.Key}: {string.Join( ", ", group.Select( r => Path.GetFileName( r.Node.Name ) ) )}" );
        if ( foreign.Count != 0 ) throw new InvalidDataException( "Another map supplied scene-local assets." );
        var roots = asset.AssimpScene.RootNode.Children.ToLookup( child => child.Name );
        int placed = 0, geometry = 0;
        var missing = new List<string>();
        var empty = new List<string>();
        static bool HasGeometry( Assimp.Node node ) => node.MeshCount > 0 || node.Children.Any( HasGeometry );
        foreach ( var actor in actors )
        {
          var pos = actor.GetProperty( "world" ).EnumerateArray().Select( v => v.GetSingle() ).ToArray();
          var node = roots[actor.GetProperty( "name" ).GetString()].FirstOrDefault( n =>
            n.Transform.A4 == pos[0] && n.Transform.B4 == pos[1] && n.Transform.C4 == pos[2] );
          var template = actor.GetProperty( "template" ).GetString();
          if ( node == null )
          {
            missing.Add( template );
            continue;
          }
          placed++;
          if ( HasGeometry( node ) ) geometry++;
          else empty.Add( template );
        }
        Console.WriteLine( $"{entry}: {placed}/{actors.Length} actors at matching coordinates, {geometry} with geometry" );
        if ( missing.Count > 0 ) Console.WriteLine( $"No matching node: {string.Join( ", ", missing.Distinct() )}" );
        if ( empty.Count > 0 ) Console.WriteLine( $"No mesh: {string.Join( ", ", empty.Distinct() )}" );
        if ( entry == @"[scene]\awoken.lg" && (actors.Length != 106 || placed != 106 || geometry != 88) )
          throw new InvalidDataException( "Unexpected Awoken prop count for QC build 25461848." );
      }
      using var editor = new SmokeEditor(provider);
      await Task.Run(() => editor.Open(asset));
      var preview = editor.Scene;
      if ( !preview.TryGetVisibleBounds( out var bounds ) || !float.IsFinite( bounds.Size.Length() ) || bounds.Size.Length() <= 0 )
        throw new InvalidDataException( $"Empty or invalid 3D preview for {entry}" );
      var visible = preview.Nodes.Cast<ModelNodeViewModel>().Count( n => n.IsVisible );
      Console.WriteLine( $"{entry}: {visible} visible {(asset.AssimpScene.HasMeshes ? "meshes" : "locators")}, {asset.AssimpScene.Meshes.Sum( m => (long)m.FaceCount )} faces, {asset.Textures.Values.Count( t => t.Images?.Count > 0 )} texture previews" );
      if (selected.Length == 2) await CheckPlayback(editor,selected[1]);
    }
  }

  private sealed class SmokeEditor(Prism.Ioc.IContainerProvider provider) : MeshEditorViewModel(provider)
  {
    public void Open(IMeshAsset asset) { Asset = asset; OnAssetLoaded(asset); }
  }

  private static async Task CheckPlayback(MeshEditorViewModel editor,string query)
  {
    editor.ClipFilter = query;
    var clip = editor.FilteredClips.FirstOrDefault(c => c.Name.Equals(query,StringComparison.OrdinalIgnoreCase))
      ?? editor.FilteredClips.FirstOrDefault() ?? throw new InvalidDataException("Missing clip: " + query);
    editor.SelectedClip = clip;
    if (editor.ClipDuration <= 0) throw new InvalidDataException(editor.ClipStatus);
    if (editor.Asset.AssetName.Contains("sfx__scrag_anim_act_03",StringComparison.Ordinal) && clip.Name == "anim")
    {
      var source = editor.Asset.AssimpScene.RootNode.FindNode("creature_loc_01");
      var pose = new ModelAnimationSampler(clip.Load()).LocalAt(source,90);
      if (!System.Numerics.Matrix4x4.Decompose(pose,out _,out var rotation,out var position) ||
        System.Numerics.Vector3.Distance(position,new(-144.60661f,52.42560f,-83.11597f)) > 0.001f ||
        Math.Abs(System.Numerics.Quaternion.Dot(rotation,new(-0.01207197f,0.09277856f,-0.12717815f,0.98745740f))) < 0.99999f)
        throw new InvalidDataException("Scrag locator frame 90 differs from the packed position or rotation.");
    }
    if (clip.Id.EndsWith("ATHENA_APPEAR_untitled_80a81668.uca",StringComparison.Ordinal) ||
        clip.Id.EndsWith("KEEL_IDLE_1_untitled_7a3f27a.uca",StringComparison.Ordinal))
    {
      // These two shipped clips keep HEAD at its original local position. The adjacent
      // UCA slot belongs to NECK and would visibly displace the head in both models.
      var head = clip.Load().NodeAnimationChannels.Single(c => c.NodeName == "HEAD");
      editor.Asset.AssimpScene.RootNode.FindNode("HEAD").Transform.Decompose(out _,out _,out var bindPosition);
      if (head.PositionKeyCount != 1 || (head.PositionKeys[0].Value-bindPosition).Length() > 0.0001f)
        throw new InvalidDataException("UCA samples assigned to the wrong skeletal channel.");
    }
    SharpDX.Matrix[] VisibleTransforms() => editor.Scene.Nodes.Cast<ModelNodeViewModel>()
      .Where(n => n.IsVisible).SelectMany(n => n.Node is BoneSkinMeshNode sk && sk.BoneMatrices != null ?
        sk.BoneMatrices.Append(n.Node.TotalModelMatrix) : new[] {n.Node.TotalModelMatrix}).ToArray();
    var first = VisibleTransforms();
    bool moved = false;
    for (int i = 1; i < 10 && !moved; ++i)
    {
      editor.PlaybackSeconds = editor.ClipDuration*i/10;
      moved = !first.SequenceEqual(VisibleTransforms());
    }
    if (!moved) throw new InvalidDataException("Visible pose did not change: " + clip.Id);
    var beforePlay = editor.PlaybackSeconds;
    editor.PlayCommand.Execute(null);
    await Task.Delay(160);
    editor.PlayCommand.Execute(null);
    if (editor.Playing || editor.PlaybackSeconds == beforePlay) throw new InvalidDataException("Playback did not advance");
    Console.WriteLine($"{clip.Id}: {editor.ClipStatus}, visible transforms changed");
    editor.BindPoseCommand.Execute(null);
    if (editor.SelectedClip != null || editor.PlaybackSeconds != 0) throw new InvalidDataException("Bind pose did not reset");
  }
}

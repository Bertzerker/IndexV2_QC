using Index.Domain.Assets;
using Index.Domain.Assets.Textures;
using Index.Domain.FileSystem;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Meshes;
using LibSaber.IO;
using LibSaber.QuakeChampions.Serialization;
using LibSaber.QuakeChampions.Structures;
using Prism.Ioc;
using Serilog;

namespace Index.Profiles.QuakeChampions.Jobs;

public class DeserializeSceneJob : JobBase<SceneContext>
{
  public DeserializeSceneJob( IContainerProvider container, IParameterCollection parameters )
    : base( container, parameters ) { }

  protected override Task OnExecuting()
  {
    SetStatus( "Deserializing Scene" );
    SetIndeterminate();

    var node = Parameters.Get<IAssetReference>().Node;
    var name = Path.GetFileNameWithoutExtension( node.Name );
    var stream = node.Open();
    try
    {
      var reader = new NativeReader( stream, Endianness.LittleEndian );
      var scene = Serializer<scnSCENE>.Deserialize( reader );
      var context = new SceneContext( name, scene.GeometryGraph, stream, isLevel: true );

      // QC stores the vertex buffers in the same LG. Keep the stream for the
      // conversion job instead of decompressing another copy of the entire map.
      Parameters.Set( ReadCompanion<cdLIST>( node, ".cd_list" ) );
      Parameters.Set( ReadCompanion<ClassList>( node, ".class_list" ) );
      Parameters.Set( context );
      Parameters.Set( scene );
      Parameters.Set( "Textures", new Dictionary<string, ITextureAsset>( StringComparer.OrdinalIgnoreCase ) );
      SetResult( context );
    }
    catch
    {
      stream.Dispose();
      throw;
    }
    return Task.CompletedTask;
  }

  private static T ReadCompanion<T>( IFileSystemNode scene, string extension ) where T : class
  {
    var path = Path.ChangeExtension( scene.Name, extension );
    var file = scene.Device.EnumerateFiles().FirstOrDefault(
      n => string.Equals( n.Name, path, StringComparison.OrdinalIgnoreCase ) );
    if ( file is null )
      return null;

    try
    {
      using var stream = file.Open();
      return Serializer<T>.Deserialize( new NativeReader( stream, Endianness.LittleEndian ) );
    }
    catch ( Exception ex ) when ( ex is not OutOfMemoryException && ex is not OperationCanceledException )
    {
      Log.Warning( ex, "Skipping unsupported optional map data {File}", file.Name );
      return null;
    }
  }
}

using Index.Domain.Assets;
using Index.Domain.Assets.Textures;
using Index.Profiles.QuakeChampions.FileSystem.Files;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Meshes;
using LibSaber.IO;
using LibSaber.QuakeChampions.Serialization;
using LibSaber.QuakeChampions.Structures;
using Prism.Ioc;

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
      // Reuse the actors decoded for the scene catalog, including the variable resource header.
      Parameters.Set( ((QCSceneResourceFileNode)node).Actors );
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
}

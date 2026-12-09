using Index.Domain.Assets;
using Index.Domain.Assets.Textures;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Meshes;
using LibSaber.IO;
using LibSaber.QuakeChampions.Serialization;
using LibSaber.QuakeChampions.Structures;
using LibSaber.Serialization;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Jobs;

public class DeserializeTemplateJob : JobBase<SceneContext>
{
  public DeserializeTemplateJob( IContainerProvider container, IParameterCollection parameters )
    : base( container, parameters ) { }

  protected override Task OnExecuting()
  {
    SetStatus( "Deserializing Template" );
    SetIndeterminate();

    var node = Parameters.Get<IAssetReference>().Node;
    var stream = node.Open();
    try
    {
      var template = Serializer<animTPL>.Deserialize( new NativeReader( stream ), new SerializationContext() );
      var graph = template.GeometryGraph;
      if ( graph?.objects is null || (uint)graph.RootNodeIndex >= graph.objects.Count )
        throw new InvalidDataException( $"Template {node.Name} has no model geometry." );

      bool locatorClip = graph.SubMeshCount == 0 && graph.SubMeshes?.Count is null or 0
        && TemplateAnimations.HasTimeline(template);
      if (locatorClip)
      {
        graph.Buffers ??= new();
        graph.SubMeshes ??= new();
      }
      else if (graph.Buffers == null || graph.SubMeshes == null)
        throw new InvalidDataException($"Template {node.Name} is missing its geometry tables.");

      if ( !locatorClip && !graph.ContainsVertexBuffers )
      {
        var dataPath = Path.ChangeExtension( node.Name, ".tpl_data" );
        var dataNode = node.Device.EnumerateFiles().FirstOrDefault(
          f => string.Equals( f.Name, dataPath, StringComparison.OrdinalIgnoreCase ) );
        if ( dataNode is null )
          throw new InvalidDataException( $"Missing geometry companion {dataPath}." );

        stream.Dispose();
        stream = dataNode.Open();
      }

      var context = new SceneContext( Path.GetFileNameWithoutExtension( node.Name ), graph, stream );
      Parameters.Set( context );
      Parameters.Set( template );
      Parameters.Set( "Textures", new Dictionary<string, ITextureAsset>() );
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

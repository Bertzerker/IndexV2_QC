using Assimp;
using HelixToolkit.SharpDX.Core;
using LibSaber.QuakeChampions.Structures;
using LibSaber.IO;

namespace Index.Profiles.QuakeChampions.Meshes
{

  public class SceneContext
  {

    #region Properties

    public Scene Scene { get; }
    public string Name { get; }
    public Node RootNode => Scene.RootNode;

    public bool IsLevel { get; }
    public Stream Stream { get; private set; }
    public NativeReader Reader { get; private set; }
    public objGEOM_MNG GeometryGraph { get; }

    public Dictionary<short, Bone> Bones { get; }
    public Dictionary<short, Node> Nodes { get; }
    public Dictionary<string, Node> NodeNames { get; }
    public Dictionary<string, int> MaterialIndices { get; }
    public Dictionary<short, MeshBuilder> SkinCompounds { get; }
    public Dictionary<short, short> LodIndices { get; }

    #endregion

    #region Constructor

    public SceneContext( string name, objGEOM_MNG graph, Stream stream, bool isLevel = false )
    {
      IsLevel = isLevel;
      Name = name;
      Scene = new Scene();
      Scene.RootNode = new Node(name);

      Stream = stream;
      Reader = new NativeReader( stream, Endianness.LittleEndian );
      GeometryGraph = graph;

      Bones = new Dictionary<short, Bone>();
      Nodes = new Dictionary<short, Node>();
      NodeNames = new Dictionary<string, Node>();
      MaterialIndices = new Dictionary<string, int>();
      SkinCompounds = new Dictionary<short, MeshBuilder>();
      LodIndices = new Dictionary<short, short>();

      Scene.Materials.Add( new Material() { Name = "DefaultMaterial" } );
    }

    public void ReleaseBuffer()
    {
      Stream?.Dispose();
      Stream = null;
      Reader = null;
    }

    #endregion

  }

}

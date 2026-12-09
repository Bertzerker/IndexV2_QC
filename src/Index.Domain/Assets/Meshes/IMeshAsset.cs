using Index.Domain.Assets.Textures;
using Index.Domain.Editors;

namespace Index.Domain.Assets.Meshes
{

  public interface IMeshAsset : IAsset, IExportableAsset
  {
    const string HiddenInPreview = "Index.HiddenInPreview";
    const string RigidAttachment = "Index.RigidAttachment";

    #region Properties

    string IAsset.TypeName => "Mesh";
    string IAsset.EditorKey => DefaultEditorKeys.MeshEditorKey;

    bool IsLevel => false;
    public Assimp.Scene AssimpScene { get; }
    public IReadOnlyDictionary<string, ITextureAsset> Textures { get; }

    public ISet<string> LodMeshNames { get; }
    public ISet<string> VolumeMeshNames { get; }

    #endregion

  }

}

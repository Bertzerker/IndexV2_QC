using Assimp;
using Index.Domain.Assets.Textures;
using Index.Domain.Editors;

namespace Index.Domain.Assets.Meshes
{

  [AssetExportOptionsType(typeof(MeshAssetExportOptions))]
  public class MeshAsset : AssetBase, IMeshAsset
  {

    #region Properties

    public override string TypeName => "Mesh";
    public override string EditorKey => DefaultEditorKeys.MeshEditorKey;

    Type IExportableAsset.ExportJobType => typeof( MeshAssetExportJob );
    Type IExportableAsset.ExportOptionsType => typeof( MeshAssetExportOptions );

    public virtual bool IsLevel => false;
    public Scene AssimpScene { get; set; }
    public virtual IReadOnlyList<ModelClip> AnimationClips =>
      AssimpScene.Animations.Select(ModelClip.FromAnimation).ToArray();
    public IReadOnlyDictionary<string, ITextureAsset> Textures { get; set; }

    public ISet<string> LodMeshNames { get; set; }
    public ISet<string> VolumeMeshNames { get; set; }

    #endregion

    #region Constructor

    public MeshAsset( IAssetReference assetReference )
      : base( assetReference )
    {
      LodMeshNames = new HashSet<string>();
      VolumeMeshNames = new HashSet<string>();
    }

    #endregion

    public static Mesh CopyMesh( Mesh oldMesh )
    {
      var newMesh = new Mesh( oldMesh.Name, oldMesh.PrimitiveType );
      newMesh.BiTangents.AddRange( oldMesh.BiTangents );
      newMesh.Bones.AddRange( oldMesh.Bones );
      newMesh.BoundingBox = oldMesh.BoundingBox;
      newMesh.Faces.AddRange( oldMesh.Faces );
      newMesh.MeshAnimationAttachments.AddRange( oldMesh.MeshAnimationAttachments );
      newMesh.MorphMethod = oldMesh.MorphMethod;
      newMesh.Normals.AddRange( oldMesh.Normals );
      newMesh.Tangents.AddRange( oldMesh.Tangents );
      newMesh.Vertices.AddRange( oldMesh.Vertices );

      for ( var i = 0; i < oldMesh.TextureCoordinateChannels.Length; i++ )
        newMesh.TextureCoordinateChannels[ i ].AddRange( oldMesh.TextureCoordinateChannels[ i ] );

      for ( var i = 0; i < oldMesh.UVComponentCount.Length; i++ )
        newMesh.UVComponentCount[ i ] = oldMesh.UVComponentCount[ i ];

      for ( var i = 0; i < oldMesh.VertexColorChannels.Length; i++ )
        newMesh.VertexColorChannels[ i ].AddRange( oldMesh.VertexColorChannels[ i ] );

      newMesh.MaterialIndex = oldMesh.MaterialIndex;
      return newMesh;
    }

    #region Overrides

    protected override void OnDisposing()
    {
      AssimpScene = null;
      Textures = null;
      LodMeshNames = null;
      VolumeMeshNames = null;
    }

    #endregion

  }

}

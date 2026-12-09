using Index.Domain.Assets.Textures;
using Index.Domain.Assets.Textures.Dxgi;
using System.ComponentModel.DataAnnotations;

namespace Index.Domain.Assets.Meshes
{

  public class MeshAssetExportOptionsBase<TTextureOptions> : AssetExportOptions, IValidatableObject
    where TTextureOptions : TextureExportOptions, new()
  {

    public MeshExportFormat ExportFormat { get; set; }
    public bool IsMapExport => ExportFormat.IsQuakeMap();
    public bool IsIqmExport => ExportFormat == MeshExportFormat.IQM;
    public float MapUnitsPerSceneUnit { get; set; } = 32;
    public int MapPatchLimit { get; set; } = 12000;
    public bool MapFullDetail { get; set; }
    public bool RemoveLODs { get; set; }
    public bool RemoveVolumes { get; set; }

    public bool ExportTextures { get; set; }
    public TTextureOptions TextureOptions { get; set; }

    public MeshAssetExportOptionsBase()
    {
      TextureOptions = new TTextureOptions();
    }

    IEnumerable<ValidationResult> IValidatableObject.Validate( ValidationContext context )
    {
      if ( !IsMapExport )
        yield break;
      if ( !float.IsFinite( MapUnitsPerSceneUnit ) || MapUnitsPerSceneUnit <= 0 )
        yield return new ValidationResult( "Enter a positive map scale.", new[] { nameof( MapUnitsPerSceneUnit ) } );
      if ( !MapFullDetail && MapPatchLimit < 1 )
        yield return new ValidationResult( "Enter a positive patch limit.", new[] { nameof( MapPatchLimit ) } );
    }

  }

  public class MeshAssetExportOptions : MeshAssetExportOptionsBase<DxgiTextureExportOptions>
  {
  }

}

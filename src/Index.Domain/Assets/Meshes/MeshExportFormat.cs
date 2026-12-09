using Assimp;

namespace Index.Domain.Assets.Meshes
{

  public enum MeshExportFormat
  {
    FBX,
    DAE,
    GLTF2,
    STL,
    X3D,
    JSON,
    XML,
    [System.ComponentModel.Description( "Quake 3 (.map)" )]
    Quake3Map,
    [System.ComponentModel.Description( "Quake 4 (.map)" )]
    Quake4Map,
    [System.ComponentModel.Description( "IQM v2 (.iqm)" )]
    IQM
  }

  public static class MeshExportFormatExtensions
  {
    public static bool IsQuakeMap( this MeshExportFormat format )
      => format is MeshExportFormat.Quake3Map or MeshExportFormat.Quake4Map;

    public static string GetAssimpFormatId( this MeshExportFormat format )
    {
      switch ( format )
      {
        case MeshExportFormat.FBX:
          return "fbx";
        case MeshExportFormat.DAE:
          return "collada";
        case MeshExportFormat.STL:
          return "stl";
        case MeshExportFormat.X3D:
          return "x3d";
        case MeshExportFormat.JSON:
          return "assjson";
        case MeshExportFormat.XML:
          return "assxml";
        case MeshExportFormat.GLTF2:
          return "gltf2";

        default:
          throw new NotSupportedException( $"Assimp export format not supported: {format}" );
      }
    }

    public static string GetFileExtension( this MeshExportFormat format )
    {
      if ( format == MeshExportFormat.IQM )
        return "iqm";
      if ( format.IsQuakeMap() )
        return "map";

      var formatId = format.GetAssimpFormatId();

      using ( var context = new AssimpContext() )
      {
        var formats = context.GetSupportedExportFormats();
        var match = formats.First( x => x.FormatId == formatId );

        return match.FileExtension;
      }
    }


  }


}

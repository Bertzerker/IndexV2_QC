using System.Text.RegularExpressions;
using Assimp;
using HelixToolkit.SharpDX.Core.Model.Scene;
using Index.Jobs;
using Index.Profiles.QuakeChampions.Common;
using Index.Profiles.QuakeChampions.Meshes;
using Prism.Ioc;

namespace Index.Profiles.QuakeChampions.Jobs
{

  public class IdentifyMeshesJob : JobBase
  {

    #region Data Members

    private static readonly HashSet<string> VolumeAffixes = new HashSet<string>
    {
      "visibility_hidden",
      "visibility_occluder",
      "visibility_visible_in_reflection_cubemap_only",
      "lighting_sm_invisible_shadowcaster_affix"
    };

    #endregion

    #region Properties

    private SceneContext Context { get; set; }

    #endregion

    #region Constructor

    public IdentifyMeshesJob( IContainerProvider container, IParameterCollection parameters )
      : base( container, parameters )
    {
    }

    #endregion

    #region Overrides

    protected override async Task OnInitializing()
    {
      Context = Parameters.Get<SceneContext>();
    }

    protected override async Task OnExecuting()
    {
      var lodSet = CreateLodMeshSet( Context.Scene );
      Parameters.Set( "LodMeshSet", lodSet );

      var volumeSet = CreateVolumeMeshSet( Context.Scene );
      Parameters.Set( "VolumeMeshSet", volumeSet );
    }

    #endregion

    #region Private Methods

    private HashSet<string> CreateLodMeshSet( Scene scene )
    {
      var set = new HashSet<string>();
      //EvaluateMesh( set, scene, scene.RootNode, IsVolumeMesh );

      foreach ( var pair in Context.LodIndices )
      {
        var objId = pair.Key;
        var lodIndex = pair.Value;

        if ( lodIndex == 0 )
          continue;

        if ( Context.SkinCompounds.ContainsKey( objId ) )
        {
          var skinCompoundObjects = Context.GeometryGraph.objects
            .Where( x => x.SubMeshes.Any( y => y.BufferInfo.SkinCompoundId == objId ) );

          foreach ( var obj in skinCompoundObjects )
            set.Add( obj.GetMeshName() );
        }
        else
        {
          var obj = Context.GeometryGraph.objects.First( x => x.id == pair.Key );
          var meshName = obj.GetMeshName();
          set.Add( meshName );
        }
      }

      foreach ( var obj in Context.GeometryGraph.objects )
      {
        // QC level nodes often have anonymous ObjectNNNN names. The affix
        // records the actual group and level even when the name has no LOD tag.
        var match = Regex.Match( obj.Affixes ?? string.Empty, @"\blod_root_intl\s+grp\s+\d+\s+lvl\s+(\d+)" );
        if ( match.Success && int.TryParse( match.Groups[1].Value, out var level ) ? level > 0
            : obj.GetMeshName()?.Contains( "_LOD", StringComparison.OrdinalIgnoreCase ) == true )
          set.Add( obj.GetName() );
      }

      return set;
    }

    private HashSet<string> CreateVolumeMeshSet( Scene scene )
    {
      var set = new HashSet<string>();

      foreach ( var obj in Context.GeometryGraph.objects )
      {
        var objName = obj.GetName();

        var affixes = obj.Affixes?.Split( '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
        if ( affixes?.Any( VolumeAffixes.Contains ) == true
          || objName.Contains( "cdt", StringComparison.OrdinalIgnoreCase )
          || objName.Contains( "_glr" ) || objName.StartsWith( "rb_" ) )
          set.Add( objName );
      }

      return set;
    }

    //private bool IsVolumeMesh( Scene scene, Node node )
    //{
    //  foreach ( var hint in _volumeStrings )
    //    if ( node.Name.Contains( hint ) )
    //      return true;

    //  return false;
    //}

    //private void EvaluateMesh( ISet<string> set, Scene scene, Node node, Func<Scene, Node, bool> evaluatorFunc )
    //{
    //  var name = node.Name;
    //  if ( evaluatorFunc( scene, node ) )
    //    set.Add( name );

    //  foreach ( var child in node.EnumerateChildren() )
    //    EvaluateMesh( set, scene, child, evaluatorFunc );
    //}

    #endregion

  }

}

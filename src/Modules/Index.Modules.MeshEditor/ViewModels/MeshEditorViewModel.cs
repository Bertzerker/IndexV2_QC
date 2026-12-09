using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using System.Windows.Input;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.Wpf.SharpDX;
using Index.Common;
using Index.Domain.Assets.Meshes;
using Index.UI.ViewModels;
using PropertyChanged;
using Prism.Commands;
using Prism.Ioc;
using SharpDX;

namespace Index.Modules.MeshEditor.ViewModels
{

  public class MeshEditorViewModel : EditorViewModelBase<IMeshAsset>
  {

    #region Properties


    public Camera Camera { get; private set; }
    public EffectsManager EffectsManager { get; private set; }

    public SceneViewModel Scene { get; private set; }
    public bool IsFlycamEnabled { get; set; }

    public double MinMoveSpeed { get; set; }
    public double MoveSpeed { get; set; }
    public double MaxMoveSpeed { get; set; }

    public ICommand ZoomExtentsCommand { get; set; }
    public ICommand PlayCommand { get; }
    public ICommand BindPoseCommand { get; }
    public IReadOnlyList<ModelClip> Clips { get; private set; } = Array.Empty<ModelClip>();
    [DependsOn(nameof(Clips),nameof(ClipFilter))]
    public IEnumerable<ModelClip> FilteredClips => Clips.Where(c => string.IsNullOrWhiteSpace(ClipFilter) ||
      c.Name.Contains(ClipFilter, StringComparison.OrdinalIgnoreCase) || c.Id.Contains(ClipFilter,StringComparison.OrdinalIgnoreCase));
    public string ClipFilter { get; set; }
    public ModelClip SelectedClip { get; set; }
    public double PlaybackSeconds { get; set; }
    public double ClipDuration { get; private set; }
    public string ClipStatus { get; private set; }
    public bool HasClips => Clips.Count > 0;
    public bool Playing { get; private set; }
    public string PlayLabel => Playing ? "Pause" : "Play";
    private ModelAnimationSampler sampler;
    private readonly DispatcherTimer player;
    private readonly Stopwatch elapsed = new();

    #endregion

    #region Constructor

    public MeshEditorViewModel( IContainerProvider container )
      : base( container )
    {
      Camera = new PerspectiveCamera() { FarPlaneDistance = 300000 };
      EffectsManager = new DefaultEffectsManager();
      Scene = new SceneViewModel( container );

      ZoomExtentsCommand = new DelegateCommand( ZoomExtents );
      player = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render,
        (_, _) => AdvancePlayback(), Dispatcher);
      player.Stop();
      PlayCommand = new DelegateCommand(() =>
      {
        if (sampler == null || ClipDuration <= 0) return;
        if (Playing) { StopPlayback(); return; }
        Playing = true;
        elapsed.Restart();
        player.Start();
      });
      BindPoseCommand = new DelegateCommand(() => SelectedClip = null);
    }

    #endregion

    #region Overrides

    protected override void ConfigureExport( IParameterCollection parameters, object options )
    {
      if ( options is MeshAssetExportOptions { ExportFormat: MeshExportFormat.IQM } && Scene?.VisibleMeshIndices() is { } visible )
      {
        parameters.Set( "VisibleMeshIndices", visible );
        parameters.Set<IReadOnlyList<Assimp.Animation>>("AnimationClips", sampler == null ?
          Array.Empty<Assimp.Animation>() : new[] { sampler.Clip });
      }
    }

    protected override void OnAssetLoaded( IMeshAsset asset )
    {
      Scene?.ApplyMeshAsset( asset );
      var clips = asset.IsLevel ? Array.Empty<ModelClip>() : asset.AnimationClips;
      Dispatcher.Invoke( () =>
      {
        Clips = clips;
        if ( Scene is null || !Scene.TryGetVisibleBounds( out var bounds ) ) return;
        RecalculateMoveSpeed( bounds );
        FrameCamera( bounds );
      } );
    }

    protected override void OnDisposing()
    {
      Dispatcher.Invoke(StopPlayback);
      Progress = new ProgressInfo();
      Progress.IsIndeterminate = true;
      Progress.Status = "Cleaning Up";
      ShowProgressOverlay = true;

      base.OnDisposing();

      Scene?.Dispose();
      Scene = null;

      EffectsManager?.ForceDispose();

      EffectsManager = null;
      Camera = null;
    }

    #endregion

    #region Private Methods

    private void OnSelectedClipChanged()
    {
      StopPlayback();
      sampler = null;
      PlaybackSeconds = 0;
      ClipDuration = 0;
      ClipStatus = "";
      try
      {
        if (SelectedClip != null)
        {
          sampler = new ModelAnimationSampler(SelectedClip.Load());
          ClipDuration = sampler.Clip.DurationInTicks / sampler.Clip.TicksPerSecond;
          ClipStatus = $"{sampler.Frames} frames · {sampler.FrameRate:0.##} fps";
        }
        Scene?.Pose?.Apply(sampler, 0);
      }
      catch (Exception ex) when (ex is not OutOfMemoryException)
      {
        SelectedClip = null;
        ClipStatus = ex.Message;
      }
    }

    private void OnPlaybackSecondsChanged() => Scene?.Pose?.Apply(sampler, PlaybackSeconds);

    private void AdvancePlayback()
    {
      if (ClipDuration <= 0) { StopPlayback(); return; }
      PlaybackSeconds = (PlaybackSeconds + elapsed.Elapsed.TotalSeconds) % ClipDuration;
      elapsed.Restart();
    }

    private void StopPlayback()
    {
      player.Stop();
      elapsed.Reset();
      Playing = false;
    }

    private void RecalculateMoveSpeed( BoundingBox bound )
    {

      const double BASELINE_MIN_SPEED = 0.00001;
      const double BASELINE_DEFAULT_SPEED = 0.01;
      const double BASELINE_MAX_SPEED = 0.5;

      float maxDim;
      maxDim = Math.Max( bound.Width, bound.Height );
      maxDim = Math.Max( maxDim, bound.Depth );
      var coef = maxDim / 5;

      MinMoveSpeed = BASELINE_MIN_SPEED * coef;
      MoveSpeed = BASELINE_DEFAULT_SPEED * coef;
      MaxMoveSpeed = BASELINE_MAX_SPEED * coef;
    }

    private void ZoomExtents()
    {
      if ( Scene is not null && Scene.TryGetVisibleBounds( out var bound ) )
        FrameCamera( bound );
    }

    private void FrameCamera( BoundingBox bound )
    {
      var maxWidth = Math.Max( Math.Max( bound.Width, bound.Height ), bound.Depth );
      if ( !float.IsFinite( maxWidth ) || maxWidth <= 0 ) return;
      var offset = Asset.IsLevel ? new Vector3( 0.8f, 1.1f, 1.1f ) : new Vector3( 0, 0, 2 );
      var pos = bound.Center + maxWidth * offset;

      Camera.Position = pos.ToPoint3D();
      Camera.LookDirection = ( bound.Center - pos ).ToVector3D();
      Camera.UpDirection = Vector3.UnitY.ToVector3D();

      Debug.WriteLine( "ZoomExtents | MaxWidth: {0} | Pos: {1}", maxWidth, pos );
    }

    #endregion

  }

}

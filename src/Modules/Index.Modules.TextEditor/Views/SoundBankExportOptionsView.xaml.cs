using System.Linq;
using Index.Domain.Assets.Audio;
using Index.UI.ViewModels;
using Index.UI.Views;
using Prism.Ioc;
using Prism.Services.Dialogs;

namespace Index.Modules.TextEditor.Views;

public partial class SoundBankExportOptionsView : AssetExportOptionsViewBase
{
  public SoundBankExportOptionsView() => InitializeComponent();
}

public sealed class SoundBankExportWindowViewModel : AssetExportOptionsWindowViewModel<SoundBankExportOptions>
{
  public SoundBankExportWindowViewModel( IContainerProvider container ) : base( container ) { }

  public override void OnDialogOpened( IDialogParameters parameters )
  {
    base.OnDialogOpened( parameters );
    var bank = parameters.GetValue<ISoundBankAsset>( "Asset" );
    Options.Samples = new[] { $"Entire bank ({bank.SampleNames.Count} samples)" }
      .Concat( bank.SampleNames.Select( (name, index) => $"{index + 1:D4}   {name}" ) ).ToArray();
    Options.SelectedSample = 0;
  }
}

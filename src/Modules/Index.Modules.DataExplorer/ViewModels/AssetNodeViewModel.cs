using System;
using Index.Domain.Assets;
using Index.UI.Commands;
using Index.UI.Controls.Menus;
using Prism.Commands;

namespace Index.Modules.DataExplorer.ViewModels
{

  public class AssetNodeViewModel : NodeViewModelBase<AssetNodeViewModel>
  {

    #region Data Members

    private readonly string _name;
    private readonly IAssetReference _assetReference;

    #endregion

    #region Properties

    public override string Name
    {
      get => _name;
    }

    internal IAssetReference AssetReference
    {
      get => _assetReference;
    }

    public Type AssetType
    {
      get;
      set;
    }

    #endregion

    #region Constructor

    public AssetNodeViewModel( IAssetReference assetReference )
    {
      _assetReference = assetReference;
      _name = assetReference.Node.DisplayName;

      DoubleClickCommand = new DelegateCommand( HandleDoubleClick );
    }

    public AssetNodeViewModel( string assetTypeName )
    {
      _name = assetTypeName;
    }

    #endregion

    #region Overrides

    internal override bool IsMatchForSearchTerm( string term ) =>
      base.IsMatchForSearchTerm( term ) ||
      _assetReference?.Node.SearchText.Contains( term, StringComparison.OrdinalIgnoreCase ) == true ||
      _assetReference?.Node.BrowserGroup?.Contains( term, StringComparison.OrdinalIgnoreCase ) == true;

    protected override void OnConfigureContextMenu( MenuViewModelBuilder builder )
    {
      if ( _assetReference == null ) return;
      var preview = GetPreview();
      if ( preview != null )
      {
        string action = _assetReference.Node.PreviewLink.OpenByDefault ? "Open preview" : "Open related model";
        builder.AddItem( action, item => item.Command( EditorCommands.OpenTabCommand, preview ) );
        builder.AddItem( "PAK metadata", item => item.Command( EditorCommands.OpenTabCommand, _assetReference ) );
      }
      else
        builder.AddItem( "Open", item => item.Command( EditorCommands.OpenTabCommand, _assetReference ) );
    }

    #endregion

    #region Private Methods

    private IAssetReference GetPreview()
      => _assetReference?.Node.PreviewLink is { Target: var node }
        ? new AssetReference( node, $"{node.DisplayName} · {node.Device.Root?.Name ?? node.Parent?.Name}" ) : null;

    private void HandleDoubleClick()
    {
      var target = _assetReference.Node.PreviewLink?.OpenByDefault == true ? GetPreview() : _assetReference;
      EditorCommands.OpenTabCommand.Execute( target );
    }

    #endregion

  }

}

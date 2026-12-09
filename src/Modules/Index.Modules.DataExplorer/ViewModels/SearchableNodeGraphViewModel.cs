using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Index.UI.Common;
using Index.UI.ViewModels;
using Prism.Commands;

namespace Index.Modules.DataExplorer.ViewModels
{
  public abstract class SearchableNodeGraphViewModel<TNodeViewModel> : ViewModelBase
      where TNodeViewModel : NodeViewModelBase<TNodeViewModel>
  {
    #region Data Members

    private List<TNodeViewModel> _searchGraph;

    #endregion

    #region Properties

    public IxObservableCollection<TNodeViewModel> Nodes { get; private set; }
    public ICollectionView NodesView { get; private set; }

    public ICommand SearchCommand { get; }

    #endregion

    #region Constructor

    protected SearchableNodeGraphViewModel()
    {
      SearchCommand = new DelegateCommand<string>( ApplySearchTerm );
    }

    #endregion

    #region Abstract Methods

    protected abstract IxObservableCollection<TNodeViewModel> InitializeNodes();
    protected abstract List<TNodeViewModel> InitializeSearchGraph( IxObservableCollection<TNodeViewModel> nodes );

    #endregion

    #region Public Methods

    public void Initialize()
    {
      Nodes = InitializeNodes();
      _searchGraph = InitializeSearchGraph( Nodes );
      NodesView = CollectionViewSource.GetDefaultView( Nodes );
      NodesView.Filter = item => ((TNodeViewModel)item).IsVisible;

      OnInitializationComplete();
    }

    #endregion

    #region Private Methods

    private void ApplySearchTerm( string searchTerm )
    {
      var words = (searchTerm ?? "").Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
      // The search graph is ordered children first. Apply the result to WPF's
      // views on the dispatcher in the same order the user submitted queries.
      foreach ( var node in _searchGraph )
        node.IsVisible = words.All( node.IsMatchForSearchTerm ) || node.Children.Any( child => child.IsVisible );
      foreach ( var node in _searchGraph )
        if ( !node.IsLeaf ) node.ChildrenView.Refresh();
      NodesView.Refresh();
    }

    protected virtual void OnInitializationComplete()
    {
    }

    #endregion
  }
}

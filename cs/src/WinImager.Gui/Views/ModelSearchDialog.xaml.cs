using System.Windows;
using System.Windows.Input;
using WinImager.Gui.Services;
using WinImager.Gui.ViewModels;

namespace WinImager.Gui.Views;

public partial class ModelSearchDialog : DialogWindow
{
    public ModelSearchDialog() { InitializeComponent(); Loaded += (_, _) => { QueryBox.Focus(); if (DataContext is ModelSearchViewModel vm && vm.SearchCommand.CanExecute(null)) vm.SearchCommand.Execute(null); }; }

    void Import_Click(object sender, RoutedEventArgs e) => Accept();
    void Results_DoubleClick(object sender, MouseButtonEventArgs e) { if (ResultsGrid.SelectedItem != null) Accept(); }

    void Accept()
    {
        if (DataContext is not ModelSearchViewModel vm) return;
        vm.Selected = ResultsGrid.SelectedItems.OfType<DriverCatalogEntry>().ToList();
        if (vm.Selected.Count == 0) return;
        DialogResult = true;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        (DataContext as ModelSearchViewModel)?.Cancel();
        base.OnClosing(e);
    }
}

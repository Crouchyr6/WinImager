using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WinImager.Gui.Models;
using WinImager.Gui.ViewModels;

namespace WinImager.Gui.Views;

/// <summary>Bearbeitbare Tabelle, deren Spalten aus der Definition (GuiGrid) erzeugt werden.</summary>
public partial class GridEditor : UserControl
{
    public GridEditor() { InitializeComponent(); }

    void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is GridViewModel old) old.CommitEdits = null;
        Table.Columns.Clear();
        if (e.NewValue is not GridViewModel vm) return;
        vm.CommitEdits = () => { Table.CommitEdit(DataGridEditingUnit.Row, true); Table.CommitEdit(); };

        var textStyle = (Style)FindResource("GridCellText");
        foreach (var col in vm.Definition.Columns)
        {
            DataGridColumn c;
            var binding = new Binding($"[{col.Name}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus };
            if (col.Options != null)
            {
                c = new DataGridComboBoxColumn
                {
                    ItemsSource = col.Options,
                    SelectedItemBinding = binding,
                    ElementStyle = (Style)FindResource("GridComboBox"),
                    EditingElementStyle = (Style)FindResource("GridComboBox"),
                };
            }
            else
            {
                c = new DataGridTextColumn { Binding = binding, ElementStyle = textStyle, EditingElementStyle = (Style)FindResource("GridEditBox") };
            }
            c.Header = col.Header;
            c.MinWidth = 80;
            c.Width = col.Width > 0 ? new DataGridLength(col.Width) : new DataGridLength(1, DataGridLengthUnitType.Star);
            Table.Columns.Add(c);
        }
    }
}

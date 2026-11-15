using System.Windows;
using WinImager.Gui.ViewModels;

namespace WinImager.Gui.Views;

public partial class ImportPackageDialog : DialogWindow
{
    public ImportPackageDialog() { InitializeComponent(); }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        var err = (DataContext as ImportPackageViewModel)?.Error ?? "";
        ErrorText.Text = err;
        if (err.Length == 0) DialogResult = true;
    }
}

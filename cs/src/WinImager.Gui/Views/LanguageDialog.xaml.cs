using System.Windows;

namespace WinImager.Gui.Views;

public partial class LanguageDialog : DialogWindow
{
    public LanguageDialog() { InitializeComponent(); }
    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

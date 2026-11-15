using System.Windows;

namespace WinImager.Gui.Views;

public partial class InputDialog : DialogWindow
{
    public string Value => ValueBox.Text;
    public InputDialog(string title, string prompt, string value)
    {
        InitializeComponent();
        Title = title; PromptText.Text = prompt; ValueBox.Text = value;
        System.Windows.Automation.AutomationProperties.SetName(ValueBox, prompt);
        Loaded += (_, _) => { ValueBox.Focus(); ValueBox.SelectAll(); };
    }
    void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

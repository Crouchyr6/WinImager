using System.Windows;
using System.Windows.Controls;
using WinImager.Gui.Services;

namespace WinImager.Gui.Views;

public partial class MessageDialog : DialogWindow
{
    public MessageResult Result { get; private set; } = MessageResult.None;
    readonly MessageButtons _buttons;

    public MessageDialog(string text, string title, MessageKind kind, MessageButtons buttons)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = text;
        _buttons = buttons;
        System.Windows.Automation.AutomationProperties.SetName(MessageText, text);

        var (icon, fg, bg) = kind switch
        {
            MessageKind.Error => ("CrossCircled", "BrushDanger", "BrushDangerBg"),
            MessageKind.Warning => ("ExclamationTriangle", "BrushWarning", "BrushWarningBg"),
            MessageKind.Question => ("QuestionMarkCircled", "BrushInfoText", "BrushInfoBg"),
            _ => ("InfoCircled", "BrushInfoText", "BrushInfoBg"),
        };
        IconGlyph.Kind = icon;
        IconGlyph.SetResourceReference(Views.Icon.ForegroundProperty, fg);
        IconBox.SetResourceReference(Border.BackgroundProperty, bg);

        switch (buttons)
        {
            case MessageButtons.Ok: Add("OK", MessageResult.Ok, true, true); break;
            case MessageButtons.YesNo: Add("Ja", MessageResult.Yes, true, false); Add("Nein", MessageResult.No, false, true); break;
            case MessageButtons.YesNoCancel: Add("Ja", MessageResult.Yes, true, false); Add("Nein", MessageResult.No, false, false); Add("Abbrechen", MessageResult.Cancel, false, true); break;
        }
        Loaded += (_, _) => { foreach (Button b in ButtonPanel.Children) if (b.IsDefault) { b.Focus(); break; } };
    }

    void Add(string text, MessageResult r, bool isDefault, bool isCancel)
    {
        var b = new Button { Content = text, MinWidth = 96, Margin = new Thickness(10, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
        if (isDefault) b.Style = (Style)FindResource("AccentButton");
        b.Click += (_, _) => { Result = r; DialogResult = true; };
        ButtonPanel.Children.Add(b);
    }

    protected override void OnEscape()
    {
        Result = _buttons == MessageButtons.Ok ? MessageResult.Ok : _buttons == MessageButtons.YesNo ? MessageResult.No : MessageResult.Cancel;
        DialogResult = true;
    }
}

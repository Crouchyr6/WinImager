using System.Windows.Input;
using WinImager.Core;
using WinImager.Gui.Models;
using WinImager.Gui.Services;

namespace WinImager.Gui.ViewModels;

/// <summary>Ein Eingabefeld, erzeugt aus <see cref="GuiField"/>. Die Unterklassen entsprechen den Feldtypen.</summary>
public abstract class FieldViewModel : ObservableObject
{
    protected FieldViewModel(GuiField def, string pageTitle) { Definition = def; PageTitle = pageTitle; }

    public GuiField Definition { get; }
    public string PageTitle { get; }
    public string Path => Definition.Path;
    public string Label => Definition.Label;

    /// <summary>Erklaerungstext fuer den Info-Knopf (leer = kein Knopf).</summary>
    public string Info => Definition.Info ?? "";
    public bool HasInfo => !string.IsNullOrEmpty(Definition.Info);
    bool _infoOpen;
    public bool IsInfoOpen { get => _infoOpen; set => Set(ref _infoOpen, value); }
    ICommand? _toggleInfo;
    public ICommand ToggleInfoCommand => _toggleInfo ??= new RelayCommand(() => IsInfoOpen = !IsInfoOpen);

    /// <summary>Wird bei jeder Aenderung durch den Benutzer ausgeloest (fuer "ungespeicherte Änderungen").</summary>
    public event Action<FieldViewModel>? UserChanged;
    protected void RaiseChanged() => UserChanged?.Invoke(this);

    public abstract string Text { get; set; }
    public void Load(WinImagerConfig cfg) => LoadText(ConfigMapper.ReadField(cfg, Definition));
    public void Store(WinImagerConfig cfg) => ConfigMapper.WriteField(cfg, Definition, Text);
    protected abstract void LoadText(string text);

    public bool Matches(string[] tokens)
    {
        var hay = (Label + " " + Path + " " + PageTitle).ToLowerInvariant();
        return tokens.All(hay.Contains);
    }
}

public sealed class BoolFieldViewModel : FieldViewModel
{
    bool _value;
    public BoolFieldViewModel(GuiField def, string page) : base(def, page) { }
    public bool Value { get => _value; set { if (Set(ref _value, value)) { OnPropertyChanged(nameof(Text)); RaiseChanged(); } } }
    public override string Text { get => _value ? "true" : "false"; set => Value = value == "true"; }
    protected override void LoadText(string text) { _value = text == "true"; OnPropertyChanged(nameof(Value)); OnPropertyChanged(nameof(Text)); }
}

public class TextFieldViewModel : FieldViewModel
{
    string _value = "";
    public TextFieldViewModel(GuiField def, string page) : base(def, page) { IsInt = def.Type == FieldType.Int; }
    public bool IsInt { get; }
    public double ControlWidth => IsInt ? 140 : 520;
    public string Value
    {
        get => _value;
        set { if (Set(ref _value, value)) { OnPropertyChanged(nameof(Text)); OnPropertyChanged(nameof(Error)); OnPropertyChanged(nameof(HasError)); RaiseChanged(); } }
    }
    public override string Text { get => _value; set => Value = value; }
    public string Error => IsInt && _value.Trim().Length > 0 && !int.TryParse(_value.Trim(), out _) ? "Bitte eine ganze Zahl eingeben." : "";
    public bool HasError => Error.Length > 0;
    protected override void LoadText(string text) { _value = text; OnPropertyChanged(nameof(Value)); OnPropertyChanged(nameof(Text)); OnPropertyChanged(nameof(Error)); OnPropertyChanged(nameof(HasError)); }
}

public sealed class LinesFieldViewModel : TextFieldViewModel
{
    public LinesFieldViewModel(GuiField def, string page) : base(def, page) { }
    public string Hint => "Eine Eintragung pro Zeile";
}

public sealed class EnumFieldViewModel : FieldViewModel
{
    string _value = "";
    public EnumFieldViewModel(GuiField def, string page) : base(def, page) { Options = new System.Collections.ObjectModel.ObservableCollection<string>(def.Options ?? Array.Empty<string>()); }
    public System.Collections.ObjectModel.ObservableCollection<string> Options { get; }
    public string Value { get => _value; set { if (value != null && Set(ref _value, value)) { OnPropertyChanged(nameof(Text)); RaiseChanged(); } } }
    public override string Text { get => _value; set => Value = value; }
    protected override void LoadText(string text)
    {
        if (text.Length > 0 && !Options.Contains(text)) Options.Add(text);   // unbekannte Werte aus der Datei bleiben sichtbar und erhalten
        _value = text; OnPropertyChanged(nameof(Value)); OnPropertyChanged(nameof(Text));
    }
}

public sealed class PathFieldViewModel : TextFieldViewModel
{
    public PathFieldViewModel(GuiField def, string page, IDialogService dialogs) : base(def, page)
    {
        Browse = new RelayCommand(() =>
        {
            var current = AppPaths.Resolve(Value);
            string? r;
            if (def.Pick == PickKind.Folder) r = dialogs.PickFolder(Label);
            else r = dialogs.OpenFile(def.Filter ?? "Alle Dateien (*.*)|*.*", Label, Directory.Exists(System.IO.Path.GetDirectoryName(current)) ? System.IO.Path.GetDirectoryName(current) : null);
            if (!string.IsNullOrEmpty(r)) Value = r;
        });
    }
    public ICommand Browse { get; }
    public string BrowseGlyph => Definition.Pick == PickKind.Folder ? "\uE8B7" : "\uE8E5";
    public string BrowseName => (Definition.Pick == PickKind.Folder ? "Ordner wählen: " : "Datei wählen: ") + Label;
}

public static class FieldFactory
{
    public static FieldViewModel Create(GuiField f, string pageTitle, IDialogService dialogs) => f.Type switch
    {
        FieldType.Bool => new BoolFieldViewModel(f, pageTitle),
        FieldType.Enum => new EnumFieldViewModel(f, pageTitle),
        FieldType.Path => new PathFieldViewModel(f, pageTitle, dialogs),
        FieldType.Lines => new LinesFieldViewModel(f, pageTitle),
        _ => new TextFieldViewModel(f, pageTitle),
    };
}

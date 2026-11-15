using System.ComponentModel;
using System.Text.Json.Nodes;

namespace WinImager.Gui.Models;

/// <summary>Eine Tabellenzeile mit Textwerten je Spalte. Bindung per Indexer: {Binding [spalte]}.
/// Das urspruengliche JSON-Objekt bleibt erhalten, damit unbekannte Felder (z. B. neue Treiber-Optionen) nicht verloren gehen.</summary>
public sealed class GridRow : INotifyPropertyChanged
{
    readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    public event PropertyChangedEventHandler? PropertyChanged;

    public JsonObject? Original { get; init; }

    public string this[string column]
    {
        get => _values.TryGetValue(column, out var v) ? v : "";
        set
        {
            if (_values.TryGetValue(column, out var old) && old == value) return;
            _values[column] = value ?? "";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        }
    }

    public bool IsBlank(params string[] columns) => columns.All(c => string.IsNullOrWhiteSpace(this[c]));
}

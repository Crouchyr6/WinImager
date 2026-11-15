using System;
using System.Collections;
using System.Collections.Generic;
using System.Dynamic;

// WPF-Attrappen fuer Tests unter Linux: laeuft das echte Gui.ps1 ohne Windows. Alle Eigenschaften/Methoden sind dynamisch.
namespace WinImagerStubs {
    public class StubList : IEnumerable {
        public List<object> Items = new List<object>();
        public int Add(object o) { Items.Add(o); return Items.Count - 1; }
        public void Insert(int i, object o) { Items.Insert(i, o); }
        public void Clear() { Items.Clear(); }
        public bool Remove(object o) { return Items.Remove(o); }
        public int Count { get { return Items.Count; } }
        public IEnumerator GetEnumerator() { return Items.GetEnumerator(); }
    }
    public class StubDict {
        public Dictionary<object, object> D = new Dictionary<object, object>();
        public StubList MergedDictionaries = new StubList();
        public object this[object key] { get { object v; return D.TryGetValue(key, out v) ? v : null; } set { var sb = value as System.Windows.Media.SolidColorBrush; if (sb != null) sb.Frozen = true; D[key] = value; } }
        public bool Contains(object key) { return D.ContainsKey(key); }
    }
    public class StubBase : DynamicObject {
        public Dictionary<string, object> Props = new Dictionary<string, object>();
        public Dictionary<string, List<object>> Events = new Dictionary<string, List<object>>();
        void AddEv(string n, object h) { if (!Events.ContainsKey(n)) Events[n] = new List<object>(); Events[n].Add(h); }
        // echte void-Methoden (wie in WPF): erzeugen keine Ausgabe in PowerShell
        public void Add_Click(object h) { AddEv("Click", h); }
        public void Add_SelectionChanged(object h) { AddEv("SelectionChanged", h); }
        public void Add_TextChanged(object h) { AddEv("TextChanged", h); }
        public void Add_Closing(object h) { AddEv("Closing", h); }
        public void Add_Closed(object h) { AddEv("Closed", h); }
        public void Add_SourceInitialized(object h) { AddEv("SourceInitialized", h); }
        public void Add_Tick(object h) { AddEv("Tick", h); }
        public void Start() { }
        public void Stop() { }
        public void Close() { }
        public void SetValue(object dp, object v) { Props["DP:" + dp] = v; }
        public object[] Handlers(string name) { List<object> l; return Events.TryGetValue(name, out l) ? l.ToArray() : new object[0]; }
        static readonly HashSet<string> ListProps = new HashSet<string> { "Children", "Items", "Columns", "SelectedItems" };
        public override bool TryGetMember(GetMemberBinder b, out object result) {
            if (b.Name == "Resources") { if (!Props.ContainsKey("Resources")) Props["Resources"] = new StubDict(); result = Props["Resources"]; return true; }
            if (ListProps.Contains(b.Name)) { if (!Props.ContainsKey(b.Name)) Props[b.Name] = new StubList(); result = Props[b.Name]; return true; }
            object v; result = Props.TryGetValue(b.Name, out v) ? v : null; return true;
        }
        public override bool TrySetMember(SetMemberBinder b, object value) { Props[b.Name] = value; return true; }
        public override bool TryInvokeMember(InvokeMemberBinder b, object[] args, out object result) {
            result = null;
            if (b.Name.StartsWith("Add_")) { string n = b.Name.Substring(4); if (!Events.ContainsKey(n)) Events[n] = new List<object>(); Events[n].Add(args[0]); return true; }
            if (b.Name == "TryFindResource") { var r = Props.ContainsKey("Resources") ? Props["Resources"] as StubDict : null; result = r == null ? null : r[args[0]]; return true; }
            if (b.Name == "SetValue" && args.Length == 2) { Props["DP:" + args[0]] = args[1]; return true; }
            if (b.Name == "ShowDialog") { result = false; return true; }
            return true;   // Start, Stop, Close, Focus ... : ohne Wirkung
        }
    }
}
namespace System.Windows.Controls {
    public class DockPanel : WinImagerStubs.StubBase { public static void SetDock(object e, object d) { } }
    public class TextBlock : WinImagerStubs.StubBase { public static readonly object BackgroundProperty = "BackgroundProperty"; public static readonly object BorderBrushProperty = "BorderBrushProperty"; public static readonly object ForegroundProperty = "ForegroundProperty"; }
    public class Button : WinImagerStubs.StubBase { }
    public class StackPanel : WinImagerStubs.StubBase { }
    public class TextBox : WinImagerStubs.StubBase { }
    public class Border : WinImagerStubs.StubBase { public static readonly object BackgroundProperty = "BackgroundProperty"; public static readonly object BorderBrushProperty = "BorderBrushProperty"; public static readonly object ForegroundProperty = "ForegroundProperty"; }
    public class ListBoxItem : WinImagerStubs.StubBase { }
    public class ListBox : WinImagerStubs.StubBase { }
    public class WrapPanel : WinImagerStubs.StubBase { }
    public class ProgressBar : WinImagerStubs.StubBase { }
    public class ComboBox : WinImagerStubs.StubBase { }
    public class CheckBox : WinImagerStubs.StubBase { }
    public class ToolBar : WinImagerStubs.StubBase { }
    public class TabItem : WinImagerStubs.StubBase { }
    public class TabControl : WinImagerStubs.StubBase { }
    public class ScrollViewer : WinImagerStubs.StubBase { }
    public class Grid : WinImagerStubs.StubBase { }
    public class DataGridTextColumn : WinImagerStubs.StubBase { }
    public class DataGridComboBoxColumn : WinImagerStubs.StubBase { }
    public class DataGrid : WinImagerStubs.StubBase { }
    public class ComboBoxItem : WinImagerStubs.StubBase { }
    public class Control : WinImagerStubs.StubBase { public static readonly object BackgroundProperty = "BackgroundProperty"; public static readonly object BorderBrushProperty = "BorderBrushProperty"; public static readonly object ForegroundProperty = "ForegroundProperty"; }
    public class Separator : WinImagerStubs.StubBase { }
}
namespace System.Windows.Data {
    public class Binding : WinImagerStubs.StubBase { public Binding() {} public Binding(string p) { Props["Path"] = p; } }
}
namespace System.Windows.Media {
    // wie bei WPF: ein in Resources abgelegter Brush kann schreibgeschuetzt sein -> Farbe aendern schlaegt dann fehl (Regression: Farbwechsel)
    public class SolidColorBrush : WinImagerStubs.StubBase {
        public bool Frozen;
        public override bool TrySetMember(SetMemberBinder b, object value) {
            if (Frozen && b.Name == "Color") throw new InvalidOperationException("Fuer dieses Objekt kann keine Eigenschaft festgelegt werden, weil es schreibgeschuetzt ist.");
            return base.TrySetMember(b, value);
        }
    }
}
namespace System.Windows {
    public class Window : WinImagerStubs.StubBase {
        public static readonly object BackgroundProperty = "WindowBackgroundProperty"; public static readonly object ForegroundProperty = "WindowForegroundProperty";
    }
    public static class MessageBox { public static string LastText; public static object Show(string a, string b, object c, object d) { LastText = a; return "OK"; } public static object Show(string a) { LastText = a; return "OK"; } public static object Show(string a, string b) { LastText = a; return "OK"; } }
}
namespace System.Windows.Threading { public class DispatcherTimer : WinImagerStubs.StubBase { } }
namespace System.Windows.Media {
    public class FontFamily { public string Name; public FontFamily(string n) { Name = n; } }
    public class ColorConverter { public static object ConvertFromString(string s) { return s; } }
}
namespace System.Windows.Markup { public static class XamlReader { public static object Load(object stream) { return new WinImagerStubs.StubDict(); } } }
namespace System.Windows.Interop { public class WindowInteropHelper { public WindowInteropHelper(object w) { } public IntPtr EnsureHandle() { return IntPtr.Zero; } } }
namespace System.Windows.Controls { public class DataGridLength { public DataGridLength(double v, object t) { } } }
namespace Microsoft.Win32 {
    public class OpenFileDialog : WinImagerStubs.StubBase { }
    public class SaveFileDialog : WinImagerStubs.StubBase { }
}
namespace System.Windows.Forms { public class FolderBrowserDialog : WinImagerStubs.StubBase { public object ShowDialog() { return "Cancel"; } } }

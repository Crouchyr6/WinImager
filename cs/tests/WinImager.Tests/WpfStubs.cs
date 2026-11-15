namespace System.Windows.Input
{
    /// <summary>Ersatz fuer WPF-CommandManager, damit reine ViewModels ohne WPF getestet werden koennen.</summary>
    public static class CommandManager
    {
        public static event EventHandler? RequerySuggested { add { } remove { } }
        public static void InvalidateRequerySuggested() { }
    }
}

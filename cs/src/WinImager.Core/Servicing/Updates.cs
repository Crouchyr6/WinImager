using System.Text.RegularExpressions;

namespace WinImager.Core;

/// <summary>Ein zu integrierendes Update (MSU/CAB). Kind: SSU | LCU | NET | SafeOS | Other.</summary>
public sealed record UpdateItem(string Path, string Kind, int Order = 0, string? Kb = null, string? Title = null, string? ExpectedVersion = null);

/// <summary>Updates (MSU/CAB) in der richtigen Reihenfolge ins Image integrieren (Port von Updates.ps1).</summary>
public sealed class UpdateInstaller
{
    readonly BuildLog _log;
    readonly DismTool _dism;
    public UpdateInstaller(BuildLog log, DismTool dism) { _log = log; _dism = dism; }

    static readonly Dictionary<string, int> KindRank = new(StringComparer.OrdinalIgnoreCase) { ["SSU"] = 1, ["LCU"] = 2, ["NET"] = 3, ["SafeOS"] = 4, ["Other"] = 5 };

    /// <summary>Reihenfolge: SSU -> LCU (inkl. Checkpoints, aufsteigend nach KB) -> .NET -> SafeOS -> Sonstige.</summary>
    public static List<UpdateItem> GetUpdateOrder(IEnumerable<UpdateItem> items)
    {
        return items.Select(i =>
            {
                long kb = 0;
                var name = ServicingUtil.Leaf(i.Path);
                var m = Regex.Match(name, @"kb(\d{6,8})", RegexOptions.IgnoreCase);
                if (m.Success) kb = long.Parse(m.Groups[1].Value);
                return (Item: i, Rank: KindRank.TryGetValue(i.Kind ?? "", out var r) ? r : 0, Ord: i.Order, Kb: kb, Name: name);
            })
            .OrderBy(x => x.Rank).ThenBy(x => x.Ord).ThenBy(x => x.Kb).ThenBy(x => x.Name, StringComparer.InvariantCultureIgnoreCase)
            .Select(x => x.Item).ToList();
    }

    /// <summary>Hat die LCU-Integration das Image wirklich aktualisiert? Mit erwarteter Version (Build.Revision) muss After >= Expected sein; sonst After > Before.</summary>
    public static bool TestLcuEffective(Version? before, Version? after, Version? expected)
    {
        if (after == null) return false;
        // Die Paketversion (Package_for_RollupFix) fuehrt fuer 24H2/25H2/26H2 gemeinsam 26100.x; nur die Revision (Minor) ist vergleichbar.
        if (expected != null) return after.Minor >= expected.Minor;
        if (before != null) return after > before;
        return true;
    }

    public List<DismPackage> GetImagePackages(string mountDir)
    {
        var r = _dism.Invoke(new[] { ProcessRunner.Option("/Image", mountDir), "/Get-Packages", "/Format:List" }, "Get-Packages", noLogOutput: true);
        return DismTool.ParsePackages(r.Output);
    }

    /// <summary>Integriert die Updates und gibt die erreichte LCU-Version zurück.</summary>
    public Version? Install(string mountDir, IEnumerable<UpdateItem> items, bool resetBase = true, IReadOnlyCollection<string>? onlyKinds = null, bool skipCleanup = false)
    {
        var ordered = GetUpdateOrder(items);
        if (onlyKinds != null && onlyKinds.Count > 0) ordered = ordered.Where(u => ServicingUtil.ContainsCi(onlyKinds, u.Kind)).ToList();
        if (ordered.Count == 0) { _log.Warn("Keine Updates zu integrieren."); return null; }

        var before = DismTool.GetRollupFixVersion(GetImagePackages(mountDir));
        Version? expected = null;
        foreach (var u in ordered)
        {
            if (ServicingUtil.Eq(u.Kind, "LCU") && !string.IsNullOrEmpty(u.ExpectedVersion))
            {
                var v = Version.Parse(u.ExpectedVersion);
                if (expected == null || v > expected) expected = v;
            }
        }
        var lastLcu = ordered.LastOrDefault(u => ServicingUtil.Eq(u.Kind, "LCU"));
        foreach (var u in ordered)
        {
            // Checkpoint (nicht das letzte LCU) kann auf neuerem Image mit 0x80070228 (Exit 552) scheitern: tolerieren, die LCU-Pruefung folgt unten
            if (ServicingUtil.Eq(u.Kind, "LCU") && u != lastLcu)
            {
                try { _dism.AddPackage(mountDir, u.Path, $"[{u.Kind}, Checkpoint]", tolerateNotApplicable: true); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("552") || ex.Message.Contains("0x80070228"))
                { _log.Warn($"Checkpoint-Update {ServicingUtil.Leaf(u.Path)} nicht anwendbar (Exit 552) - übersprungen; die Prüfung des Haupt-Updates entscheidet."); }
                continue;
            }
            // Nicht anwendbar (z. B. Checkpoint bereits enthalten) wird toleriert, die LCU-Pruefung folgt unten
            _dism.AddPackage(mountDir, u.Path, $"[{u.Kind}]", tolerateNotApplicable: true);
        }
        if (!skipCleanup)
        {
            var clean = new List<string> { ProcessRunner.Option("/Image", mountDir), "/Cleanup-Image", "/StartComponentCleanup" };
            if (resetBase) clean.Add("/ResetBase");
            _dism.Invoke(clean, "Cleanup-Image");
        }
        var pk = GetImagePackages(mountDir);
        var lcu = DismTool.GetRollupFixVersion(pk);
        if (ordered.Any(u => ServicingUtil.Eq(u.Kind, "LCU")))
        {
            // Nachweis: erwartete Version (aus dem Katalogtitel) bzw. mindestens Fortschritt gegenueber dem Quellimage
            if (!TestLcuEffective(before, lcu, expected))
                throw new InvalidOperationException($"Kumulatives Update nicht wirksam: vorher '{before}', nachher '{lcu}', erwartet '{expected}'. Fehlt ein Checkpoint-Update oder passt die MSU nicht zum Image?");
        }
        if (lcu != null) _log.Info($"Kumulatives Update im Image: {lcu}");
        return lcu;
    }
}

// Tailor 0.4.3 - the one place that puts changes back, for the Backups tab and the Size tab alike: one file, one save, or a change to several mods at
// once. It looks how the mods stand, says before anything is written what goes back with it (later changes that belong to it), what something else
// changed since and which mod is gone, and tells Penumbra after each mod.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Tailor.Core;

namespace Tailor;

public sealed class PutBackPanel
{
    /// <summary>What's about to be put back, how each mod stands now, and the ones ticked to put back all the same.</summary>
    sealed class Asked { public string Name = ""; public DateTime Saved; public List<BackupEntry> Entries = new(); public List<BackupStore.BackPlan> Rows = new(); public readonly HashSet<string> Anyway = new(StringComparer.OrdinalIgnoreCase); public Action<BackupStore.PutBackResult>? Done; }
    readonly Plugin _p; Asked? _ask; bool _busy; volatile int _done; int _of; string _says = ""; bool _good; CancellationTokenSource? _cts; Task? _task; List<string> _left = new();
    public PutBackPanel(Plugin p) { _p = p; }

    /// <summary>It's looking, or putting back.</summary>
    public bool Busy => _busy;
    /// <summary>After mods were written.</summary>
    public Action? Written;

    /// <summary>Looks how the mods stand, off the game's frame, then asks. straight: it was asked for already, so it only asks when there's something new to
    /// say: later changes that would go back too, or files something else changed.</summary>
    public void Ask(List<BackupEntry> entries, string name = "", bool straight = false, Action<BackupStore.PutBackResult>? done = null)
    {
        if (_busy || entries.Count == 0) return; _busy = true; _ask = null; _says = ""; _left = new(); _of = 0; string mods = _p.Penumbra.ModDirectory(); _cts = new(); var ct = _cts.Token; var store = _p.Backups;
        _task = Task.Run(() =>
        {
            var a = new Asked { Name = name.Length > 0 ? name : entries[0].BatchName.Length > 0 ? entries[0].BatchName : $"{entries[0].ModName}, {entries[0].Note}", Saved = entries.Min(e => e.Saved), Entries = entries, Done = done }; string err = "";
            try { using var at = store.Working(); foreach (var g in entries.GroupBy(e => e.Mod, StringComparer.OrdinalIgnoreCase)) { ct.ThrowIfCancellationRequested(); a.Rows.Add(store.PlanBack(g.ToList(), Path.Combine(mods, g.Key))); } } catch (Exception e) { err = e is OperationCanceledException ? "Stopped." : e.Message; }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                _busy = false; if (err.Length > 0) { _says = err; _good = false; return; }
                if (straight && !a.Rows.Any(r => r.How is BackupStore.Standing.Later or BackupStore.Standing.Changed)) PutBack(a); else _ask = a;
            });
        });
    }

    /// <summary>Runs something that writes into mods, off the game's frame; Penumbra is told after each mod, before the next is written. It gives back how it
    /// went, and what else is to be done on the frame (also).</summary>
    public void Run(int of, Func<Action<string, IReadOnlyList<string>>, CancellationToken, (bool good, string says, Action? also)> run)
    {
        if (_busy) return; _busy = true; _ask = null; _says = ""; _left = new(); _done = 0; _of = of; _cts = new(); var ct = _cts.Token; var tell = new ModTeller(_p);
        _task = Task.Run(() =>
        {
            (bool good, string says, Action? also) r; try { r = run((mod, files) => tell.Now(mod, files), ct); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: putting back"); r = (false, e.Message, null); }
            _p.Framework.RunOnFrameworkThread(() => { _busy = false; (_good, _says, var also) = r; also?.Invoke(); tell.Done(); Written?.Invoke(); });
        });
    }

    void PutBack(Asked a)
    {
        string mods = _p.Penumbra.ModDirectory(); var store = _p.Backups;
        Run(a.Rows.Count, (tell, ct) =>
        {
            var r = store.RestoreBatch(a.Entries, mods, a.Anyway, ct, n => _done = n, p => tell(p.Mod, p.Paths), a.Rows); foreach (var h in r.Half) tell(h.Mod, h.Paths);
            var left = r.Left.Where(x => x.why != BackupStore.AsBefore).ToList(); int same = r.Left.Count - left.Count;
            return (left.Count == 0, $"{r.Back.Count} {(r.Back.Count == 1 ? "mod is" : "mods are")} as {(r.Back.Count == 1 ? "it was" : "they were")} before." + (same > 0 ? $" {same} {(same == 1 ? "was" : "were")} already." : "") + (left.Count > 0 ? $" {left.Count} not put back:" : ""), () => { _left = left.Select(x => $"{x.entry.ModName}: {x.why}").ToList(); a.Done?.Invoke(r); });
        });
    }

    /// <summary>How far it is, what came of it, and the question. between: drawn above the question while nothing runs.</summary>
    public void Draw(Action? between = null)
    {
        if (_busy)
        {
            ImGui.ProgressBar(_of == 0 ? 0 : _done / (float)_of, new System.Numerics.Vector2(-1, 0), _of == 0 ? "Looking at the mods" : $"Putting back {Math.Min(_done + 1, _of)} of {_of}");
            if (Theme.SoftButton(Ico.Close, "Stop##btstop")) _cts?.Cancel(); if (ImGui.IsItemHovered()) ImGui.SetTooltip("The mod it's at is finished first; the ones after it stay as they are now."); return;
        }
        if (_says.Length > 0)
        {
            Theme.Wrapped(_says, _good ? Theme.Mint : Theme.Peach); foreach (var l in _left.Take(6)) Theme.Wrapped("  " + l, Theme.Peach); if (_left.Count > 6) Theme.Wrapped($"  and {_left.Count - 6} more.", Theme.Peach); if (ImGui.SmallButton("OK##btsays")) { _says = ""; _left = new(); }
        }
        between?.Invoke(); if (_ask is not { } a) return; int Of(BackupStore.Standing s) => a.Rows.Count(r => r.How == s); int go = Of(BackupStore.Standing.AsChanged) + a.Anyway.Count;
        Theme.Section(Ico.Undo, $"Put back: {a.Name}, {a.Saved:g}");
        if (Of(BackupStore.Standing.AsChanged) is > 0 and var n) Theme.Wrapped((a.Rows.Count == 1 ? $"{a.Rows[0].Paths.Count} {(a.Rows[0].Paths.Count == 1 ? "file" : "files")} in {a.Rows[0].ModName} {(a.Rows[0].Paths.Count == 1 ? "goes" : "go")} back to what {(a.Rows[0].Paths.Count == 1 ? "it was" : "they were")}." : $"{n} {(n == 1 ? "mod goes" : "mods go")} back to what {(n == 1 ? "it was" : "they were")}.") + " What's there now is backed up first.", Theme.Cream);
        if (Of(BackupStore.Standing.AsBefore) is > 0 and var b) Theme.Wrapped($"{b} {(b == 1 ? "is" : "are")} as before already.", Theme.Muted);
        foreach (var r in a.Rows.Where(r => r.How is BackupStore.Standing.Gone or BackupStore.Standing.Damaged or BackupStore.Standing.Linked).Take(8)) Theme.Wrapped($"{r.ModName}: {(r.How == BackupStore.Standing.Gone ? "isn't in your mods any more. Its backup stays." : r.How == BackupStore.Standing.Linked ? BackupStore.BehindLink : "its backup is damaged, so it's left alone.")}", Theme.Peach);
        Tickable("Changed again with Tailor since. Tick one, and the later changes go back too, the newest first, so the mod is whole:", a, a.Rows.Where(r => r.How == BackupStore.Standing.Later).ToList(), r => BackupStore.Names(r.Later));
        Tickable("Changed by something else since then. Tick one to put it back all the same; what it is now is backed up first.", a, a.Rows.Where(r => r.How == BackupStore.Standing.Changed).ToList(), r => string.Join(", ", r.Changed.Take(4).Select(Path.GetFileName)) + (r.Changed.Count > 4 ? $" and {r.Changed.Count - 4} more" : "") + (r.Later.Count > 0 ? $". These go back too: {BackupStore.Names(r.Later)}" : ""));
        ImGui.BeginDisabled(go == 0); if (Theme.SoftButton(Ico.Undo, go == 1 ? "Put it back##btgo" : $"Put {go} back##btgo")) PutBack(a); ImGui.EndDisabled(); Theme.Flow(Theme.ButtonWidth("Not now")); if (Theme.SoftButton(Ico.Close, "Not now##btno")) _ask = null; ImGui.Spacing();
    }

    static void Tickable(string says, Asked a, List<BackupStore.BackPlan> rows, Func<BackupStore.BackPlan, string> what)
    {
        if (rows.Count == 0) return; Theme.Wrapped(says, Theme.Peach); bool box = rows.Count > 4; if (box) ImGui.BeginChild("##btsince" + says.Length, new System.Numerics.Vector2(0, ImGui.GetFrameHeightWithSpacing() * 7), true);
        foreach (var r in rows) { bool on = a.Anyway.Contains(r.Mod); if (Theme.Check($"{r.ModName}##bt{r.Mod}", ref on)) { if (on) a.Anyway.Add(r.Mod); else a.Anyway.Remove(r.Mod); } Theme.Wrapped("   " + what(r), Theme.Muted); }
        if (box) ImGui.EndChild();
    }

    /// <summary>Unloading: a putting back that's running stops after the mod it's at, and is waited for.</summary>
    public void Stop() { _cts?.Cancel(); try { _task?.Wait(5000); } catch { } }
}

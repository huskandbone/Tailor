// Tailor 0.3.1 - Every size at once: the open piece's whole mod refitted to one body. Looking and refitting run in the background, one
// size after another; only telling Penumbra about the finished mod is done on the game's frame. Nothing runs until a button is pressed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tailor.Core;

namespace Tailor;

public sealed class AllSizesTool : IAllSizes, IDisposable
{
    readonly Plugin _p; readonly Session _s;
    CancellationTokenSource? _cts; Task? _task; AllSizes? _found; string _of = "", _part = "", _aimed = "", _made = "", _madeName = ""; WornModel? _item; int _run;
    volatile int _done, _all; volatile bool _looking, _running; bool _finished, _good, _keep = true, _swap = true, _named; string _says = "", _name = "";

    public AllSizesTool(Plugin p, Session s) { _p = p; _s = s; }

    // ------------------------------------------------------------------ what the panel shows
    SizeOption? Target => _s.Edit.RefitTo.Length == 0 ? null : _s.Sizes.FirstOrDefault(o => string.Equals(o.Key, _s.Edit.RefitTo, StringComparison.OrdinalIgnoreCase));
    bool Mine => _s.Item != null && _of == _s.Item.ModDir && _part == _s.RefitPart;
    public string ModName => _s.Item?.ModName ?? "";
    public string BodyName => Target?.Body ?? "";
    public string ShapeName => Target is { } t ? (t.Body.Length > 0 && t.Shape is not ("Default" or "") ? t.Body + " " + t.Shape : t.Label) : "";
    public AllSizes? Found
    {
        get
        {
            if (!Mine || _found == null) return null;
            // another body picked above: every size's aim follows (a few names compared; the refitting itself is still to come)
            if (!Busy && !_finished && Target is { } t && _aimed != t.Key + _keep) { _aimed = t.Key + _keep; _found.Aim(_part, t, _keep); if (!_named) _name = Suggested(t); }
            return _found;
        }
    }
    bool Busy => _looking || _running;
    public bool Looking => _looking; public bool Running => _running; public string WorkingOn { get; private set; } = "";
    public int Done => _running ? _found?.Step ?? 0 : _done; public int Of => _running ? _found?.Steps ?? 1 : _all; public string Doing => _running ? _found?.Doing ?? "" : "";
    public string Says => Mine || Busy ? _says : ""; public bool SaysGood => _good; public bool Finished => _finished && Mine;
    public bool KeepSizes { get => _keep; set => _keep = value; }
    public bool SwapOn { get => _swap; set => _swap = value; }
    public string NewName { get => _name; set { _name = value; _named = true; } }

    string Suggested(SizeOption t)
    {
        string root = Path.Combine(_p.Penumbra.ModDirectory(), _of);
        return RefitMod.NameFor(ModName, RefitMod.BodyOf(root).Length > 0, _keep ? t.Body : ShapeName);
    }

    // ------------------------------------------------------------------ doing it
    public void Look()
    {
        if (Busy || _s.Item is not { } item || _s.RefitPart.Length == 0) return;
        string modDir = _p.Penumbra.ModDirectory(), root = Path.Combine(modDir, item.ModDir), part = _s.RefitPart, race = item.Race; if (modDir.Length == 0) return;
        var worn = new[] { "Chest", "Legs" }.ToDictionary(x => x, x => _s.WornShape(x, race, modDir));
        _found = null; _finished = false; _named = false; _aimed = ""; _says = ""; _good = false; _of = item.ModDir; _part = part; _item = item; WorkingOn = item.ModName; _done = 0; _all = 0; _looking = true;
        int run = ++_run; _cts = new(); var ct = _cts.Token;
        _task = Task.Run(() =>
        {
            AllSizes? r = null; string err = "";
            try
            {
                var packs = BodyFinder.Packs(modDir); ct.ThrowIfCancellationRequested();
                var bodies = worn.ToDictionary(x => x.Key, x => new HalfBodies
                {
                    ModDir = modDir, Root = x.Value.root, GamePath = x.Value.gamePath, Packs = packs,
                    Sizes = BodyFinder.Shapes(modDir, x.Value.root, x.Value.gamePath, packs, (m, e) => Plugin.Log.Warning(e, $"Tailor: couldn't read the body pack {m}")),
                });
                r = AllSizes.Look(root, item.ModName, bodies, ct, (d, all) => { _all = all; if (d > _done) _done = d; });
            }
            catch (OperationCanceledException) { err = "Stopped."; }
            catch (Exception e) { err = "Couldn't look at its sizes: " + e.Message; Plugin.Log.Warning(e, "Tailor: looking at a mod's sizes"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (run != _run) return; _looking = false; _found = r; _says = err;
                if (r is { Rows.Count: 0 }) { _found = null; _says = "This mod has no tops or bottoms that go on a body."; }
            });
        });
    }

    public void Go()
    {
        if (Busy || Found is not { } a || Target is not { } target || _item is not { } item) return;
        string modDir = _p.Penumbra.ModDirectory(), name = _name.Trim().Length > 0 ? _name.Trim() : Suggested(target), part = _part; var body = _p.Body; bool swap = _swap;
        var col = _p.Penumbra.PlayerCollection(); var now = col is { } c0 ? _p.Penumbra.ModSettings(c0.id, item.ModDir) : null;
        _says = ""; _good = false; _running = true; WorkingOn = item.ModName; int run = ++_run; _cts = new(); var ct = _cts.Token;
        _task = Task.Run(() =>
        {
            AllSizes.Outcome? o = null; string err = "", folder = "", shown = "";
            try { var v = HairMashup.NextVersion(modDir, name); folder = v.folder; shown = v.name; o = a.Run(Path.Combine(modDir, folder), shown, target, part, body, ct); }
            catch (OperationCanceledException) { err = "Stopped. No new mod was made."; }
            catch (Exception e) { err = "No new mod was made: " + e.Message; Plugin.Log.Warning(e, "Tailor: refitting every size"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (run != _run) return; _running = false;       // (switched off meanwhile: Dispose says it)
                if (o is not { Saved: true }) { _says = err.Length > 0 ? err : o?.Why ?? ""; _finished = o is { Failed: > 0 }; return; }
                Plugin.Log.Information($"Tailor: every size of {item.ModDir}: {o.Done} refitted, {o.Failed} failed, {o.Left} left, saved as {folder}");
                if (!a.Placed.Take(out _, out _)) return; bool late = ct.IsCancellationRequested;      // 0.3.2: Stop pressed when it already had its name
                _finished = true; _good = true; _made = folder; _madeName = shown;
                _says = (late ? "It was already finished when you pressed Stop. " : "") + $"Saved as the new mod \"{shown}\": {o.Done} refitted" + (o.Failed > 0 ? $", {o.Failed} didn't work" : "") + (o.Left > 0 ? $", {o.Left} left as they were" : "") + $". {item.ModName} isn't changed.";
                if (!_p.Penumbra.AddMod(folder, out var addErr)) { _good = false; _says += $" Penumbra didn't take it yet ({addErr}): use its Reload mods."; return; }
                if (late && swap) _says += " It isn't turned on."; if (!swap || late) return;
                // on in its place, and set the way the old one is (the options are the same ones)
                _says += " " + _s.SwapOn(col, folder, shown, item, now?.priority ?? 0);
                if (col is { } c && now is { } n) foreach (var (g, picked) in n.choices) _p.Penumbra.SetModChoices(c.id, folder, g, picked, out _);
                _p.Penumbra.RedrawPlayer();
            });
        });
    }

    public void Stop() => _cts?.Cancel();

    public void Open()
    {
        if (_made.Length == 0 || _item is not { } i) return; string full = Path.GetFullPath(Path.Combine(_p.Penumbra.ModDirectory(), _made, i.RelPath)); if (!File.Exists(full)) { _says = "The new mod isn't there any more."; _good = false; return; }
        _s.OpenNext = new WornModel { ModDir = _made, ModName = _madeName, RelPath = i.RelPath, FullPath = full, GamePaths = i.GamePaths.ToList() }; _s.OpenNextNote = "";
    }

    /// <summary>Unloading: what's running stops, and takes its half-made folder with it. One that had its name already is told to Penumbra
    /// and to you here (0.3.2: it was left there and nobody said so).</summary>
    public void Dispose()
    {
        _run++; _cts?.Cancel();
        try { _task?.Wait(3000); } catch { }
        if (_found?.Placed.Take(out var folder, out var name) != true) return; bool took = _p.Penumbra.AddMod(folder, out var err);
        Plugin.Log.Information($"Tailor: every size: {folder} was finished as Tailor was switched off{(took ? "" : $"; Penumbra didn't take it ({err})")}");
        Plugin.Chat.Print($"[Tailor] The new mod \"{name}\" was finished just as Tailor was switched off. " + (took ? "It's in Penumbra, turned off." : "Use Penumbra's Reload mods to see it."));
    }
}

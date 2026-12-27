// Tailor 0.4.1 - old piercings for the ones the body has now, on the open piece's mod or on all of them. Looking and changing run in the background;
// only asking and telling Penumbra is done on the game's frame, one mod a frame. Nothing runs until a button is pressed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tailor.Core;

namespace Tailor;

public sealed class OldPiercingsTool : IOldPiercings, IDisposable
{
    readonly Plugin _p; readonly Session _s; public Action? OpenBackups; public Action? Written;
    CancellationTokenSource? _cts; Task? _task; int _run, _asked, _thinking; volatile bool _looking, _running; volatile int _done, _of; volatile string _doing = "";
    bool? _has; PiercingSwap? _found; Dictionary<string, Dictionary<string, List<string>>> _choices = new(StringComparer.OrdinalIgnoreCase); Dictionary<string, string> _items = new(); volatile int _written;
    public OldPiercingsTool(Plugin p, Session s) { _p = p; _s = s; }

    /// <summary>Asked for by the first page that would show it: whether there's anything newer to change them for.</summary>
    public bool? HasNew
    {
        get
        {
            if (_asked != 0) return _has; _asked = 1; string modDir = _p.Penumbra.ModDirectory(); if (modDir.Length == 0) { _asked = 0; return null; }
            Task.Run(() => { bool has = false; try { has = BodyFinder.Packs(modDir).Any(p => NewPiercings.HasLooks(Path.Combine(modDir, p.Dir))); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: looking for a body with piercing looks"); } _p.Framework.RunOnFrameworkThread(() => _has = has); }); return null;
        }
    }
    public PiercingSwap? Found => _found; public string Only { get; private set; } = "";
    public bool Looking => _looking; public bool Running => _running; public bool Thinking => _thinking > 0; public bool Finished { get; private set; }
    public int Done => _done; public int Of => _of; public string Doing => _doing; public string Says { get; private set; } = ""; public bool SaysGood { get; private set; }
    bool Busy => _looking || _running;
    public string ItemName(string item) => _items.GetValueOrDefault(item, item);
    public void Stop() => _cts?.Cancel(); public void ShowBackups() => OpenBackups?.Invoke();

    /// <summary>What's ticked in the mods, by the names of the options (asked for on the game's frame).</summary>
    Dictionary<string, Dictionary<string, List<string>>> Picks() => _p.Penumbra.PlayerCollection() is { } c && _p.Penumbra.AllModSettings(c.id) is { } all ? all.ToDictionary(x => x.Key, x => x.Value.choices, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
    static Dictionary<string, IReadOnlyDictionary<string, List<string>>> Read(Dictionary<string, Dictionary<string, List<string>>> c) => c.ToDictionary(x => x.Key, x => (IReadOnlyDictionary<string, List<string>>)x.Value, StringComparer.OrdinalIgnoreCase);

    public void Look(string only)
    {
        if (Busy || Thinking) return; string modDir = _p.Penumbra.ModDirectory(); if (modDir.Length == 0) return; var names = _p.Penumbra.ModList(); _choices = Picks(); var choices = Read(_choices); var on = _p.Penumbra.PlayerCollection() is { } col && _p.Penumbra.AllModSettings(col.id) is { } st ? st.Where(x => x.Value.on).OrderByDescending(x => x.Value.priority).Select(x => x.Key).ToList() : new List<string>();
        _found = null; Finished = false; Says = ""; SaysGood = false; Only = only; _done = 0; _of = 0; _looking = true; int run = ++_run; _cts = new(); var ct = _cts.Token;
        _task = Task.Run(() =>
        {
            PiercingSwap? r = null; string err = ""; var items = new Dictionary<string, string>();
            try { r = PiercingSwap.Look(modDir, only.Length > 0 ? new[] { only } : null, names, on, choices, ct, (d, all, _) => { _of = all; if (d > _done) _done = d; }); if (r != null) items = Names(r.Outfits.SelectMany(o => o.Items).Distinct()); else err = "No Neolithe in your mods has newer ones."; }
            catch (OperationCanceledException) { err = "Stopped."; }
            catch (Exception e) { err = "Couldn't look: " + e.Message; Plugin.Log.Warning(e, "Tailor: looking for old piercings"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (run != _run) return; _looking = false; _found = r; _items = items; Says = err; if (r == null) return; if (r.Unreadable > 0) Says = $"{r.Unreadable} files couldn't be read, and are left alone.";
                Plugin.Log.Information($"Tailor: old piercings: {r.Mods} mods, {r.Models} models, {r.Took.TotalSeconds:0.0} s; {r.Outfits.Count} outfits, {r.Outfits.Count(o => o.Certain)} certain");
            });
        });
    }

    /// <summary>What the items are called in the game.</summary>
    static Dictionary<string, string> Names(IEnumerable<string> items)
    {
        var res = new Dictionary<string, string>(); var want = items.ToHashSet(); if (want.Contains("top e0000")) res["top e0000"] = "Smallclothes top"; if (want.Contains("legs e0000")) res["legs e0000"] = "Smallclothes bottoms";
        try
        {
            foreach (var i in Plugin.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>())
            {
                if (i.EquipSlotCategory.ValueNullable is not { } slot || slot.Body == 0 && slot.Legs == 0) continue; string k = $"{(slot.Body != 0 ? "top" : "legs")} e{(ushort)i.ModelMain:D4}"; if (want.Contains(k) && !res.ContainsKey(k) && i.Name.ToString() is { Length: > 0 } n) res[k] = n;
            }
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the items' names"); }
        return res;
    }

    public void Pick(SwapOutfit o, IReadOnlyList<(string key, string look)> looks) { if (Busy || Thinking) return; foreach (var (k, l) in looks) o.Looks[k] = l; Again(o); }
    public void Put(SwapOutfit o, IReadOnlyList<string> keys, bool on) { if (Busy || Thinking) return; foreach (var k in keys) if (on) o.Off.Remove(k); else o.Off.Add(k); Again(o); }
    /// <summary>Another look is another shape: whether it still sits right is worked out again.</summary>
    void Again(SwapOutfit o)
    {
        if (_found is not { } f) return; o.Rethink = true; _thinking++; int run = _run;
        _task = Task.Run(() =>
        {
            string err = ""; try { f.Again(o); } catch (Exception e) { err = e.Message; } _p.Framework.RunOnFrameworkThread(() => { _thinking--; o.Rethink = false; if (err.Length > 0) { o.Why = err; o.Use = false; } });
        });
    }

    public void Go()
    {
        if (Busy || Thinking || _found is not { } f) return; if (_p.Backups.Moving) { Says = "Your backups are being moved. Try again when that's done."; SaysGood = false; return; }
        if (_s.Item is { } open && _s.Unsaved && f.Outfits.Any(o => o.Use && o.ModDir.Equals(open.ModDir, StringComparison.OrdinalIgnoreCase))) { Says = $"{open.ModName} is open with changes you haven't saved. Save it, or close it, then press this again."; SaysGood = false; return; }
        string modDir = _p.Penumbra.ModDirectory(); 
        // the metals and stones a body mod that's on brings: those outfits follow its colours, and needn't carry them
        var given = new[] { f.Top, f.Legs }.Where(b => b != null).SelectMany(b => b!.Wears).Distinct().Where(gp => _s.GivenByBody(gp, modDir, f.Bodies)).ToHashSet(StringComparer.OrdinalIgnoreCase); _choices = Picks(); var choices = Read(_choices); var store = _p.Backups;
        Says = ""; SaysGood = false; _done = 0; _of = 0; _doing = ""; _running = true; _written = 0; var tell = new ModTeller(_p); int run = ++_run; _cts = new(); var ct = _cts.Token;
        _task = Task.Run(() =>
        {
            string err = ""; PiercingBatch.Outcome? r = null; try { r = PiercingBatch.Run(f, store, "old piercings for new", given.Contains, choices, ct, (d, all, what) => { _of = all; _done = d; _doing = what; }, (o, made) => { _written++; tell.Now(o.ModDir, made.Files.Keys.ToList(), made.HadGroup ? made.Switches : null); }, (o, made) => tell.Now(o.ModDir, made.Files.Keys.ToList())); } catch (Exception e) { err = (_written == 0 ? "Nothing was changed: " : $"Stopped after {_written} {(_written == 1 ? "outfit" : "outfits")}, the others are as they were: ") + e.Message; Plugin.Log.Warning(e, "Tailor: old piercings for new"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (run != _run) return; _running = false; if (r == null || r.Why.Length > 0) { Says = err.Length > 0 ? err : r!.Why; return; }
                Finished = true; SaysGood = r.Failed == 0 && !r.Stopped; int n = r.Changed; Says = $"{(r.Stopped ? "Stopped. " : "")}{n} {(n == 1 ? "outfit has" : "outfits have")} the new ones" + (r.Failed > 0 ? $", {r.Failed} didn't work" + (r.Half > 0 ? $" ({r.Half} cut off half way: put {(r.Half == 1 ? "it" : "them")} right on the Backups tab)" : " and stayed as before") : "") + (r.Left > 0 ? $", {r.Left} weren't begun and are as they were" : "") + "." + (n > 0 ? " All of it is one line in Backups." : "");
                Plugin.Log.Information($"Tailor: old piercings for new: {r.Changed} changed, {r.Failed} failed, {r.Left} left"); tell.Done(); Written?.Invoke();
            });
        });
    }

    /// <summary>Unloading: what's running stops after the outfit it's at, and is waited for.</summary>
    public void Dispose()
    {
        _run++; _cts?.Cancel(); bool ended = true; try { ended = _task?.Wait(5000) ?? true; } catch { } if (!_running || _written == 0 && ended) return;
        Plugin.Chat.Print($"[Tailor] Switched off while changing old piercings: {_written} {(_written == 1 ? "outfit has" : "outfits have")} the new ones" + (ended ? ", the others are as they were." : ". It was still writing the next one: when Tailor is on again, it says so if that one was cut off.") + " Backups has them as one line.");
    }
}

/// <summary>0.4.2: tells Penumbra about mods whose files were written: each right after its last file and before the next mod is begun, so Penumbra
/// can't write the options it still remembers over the new ones. Made on the game's frame; Now is called where the writing is done.</summary>
public sealed class ModTeller
{
    readonly Plugin _p; readonly Dictionary<string, Dictionary<string, List<string>>> _before; readonly (Guid id, string name)? _col; bool _stopped;
    public ModTeller(Plugin p) { _p = p; _col = p.Penumbra.PlayerCollection(); _before = _col is { } c && p.Penumbra.AllModSettings(c.id) is { } all ? all.ToDictionary(x => x.Key, x => x.Value.choices, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase); }

    /// <summary>Waits until Penumbra has read the mod again. (While Tailor is being switched off the game's thread waits for this one: then it's told directly.)</summary>
    public void Now(string mod, IReadOnlyList<string> files, IReadOnlyCollection<string>? newTicks = null)
    {
        int told = 0; void Say() { if (Interlocked.Exchange(ref told, 1) == 0) One(mod, files, newTicks); }
        try { var t = _p.Framework.RunOnFrameworkThread(Say); while (!t.Wait(50)) if (_p.Gone) { if (Interlocked.Exchange(ref told, 1) == 0) _p.Penumbra.ReloadMod(mod); return; } }
        catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: telling Penumbra about {mod}"); }
    }
    /// <summary>The same, on the game's frame already.</summary>
    public void One(string mod, IReadOnlyList<string> files, IReadOnlyCollection<string>? newTicks)
    {
        if (!_stopped) { _p.Penumbra.StopPreview(); _stopped = true; } Reload(mod, newTicks); if (!_p.Gone) _p.FilesWritten?.Invoke(mod, files.ToList());
    }
    /// <summary>Penumbra reads the mod again. Its "Show parts" ticks stay as they were, by name (their order may have changed); ones that weren't there
    /// before are ticked, in a mod that had such a list as in one that gets its first. newTicks: ticked whatever they were.</summary>
    public void Reload(string mod, IReadOnlyCollection<string>? newTicks = null)
    {
        static IEnumerable<string> Ticks(IReadOnlyDictionary<string, (string[] options, int type)> groups) => PartSwitches.GroupsOf(groups.Keys).SelectMany(g => groups[g].options);
        var known = Ticks(_p.Penumbra.ModGroups(mod)).ToHashSet(); _p.Penumbra.ReloadMod(mod);
        if (_col is not { } c || _before.GetValueOrDefault(mod) is not { } had || PartSwitches.GroupsOf(had.Keys) is not { Count: > 0 } lists) return; var on = lists.SelectMany(g => had[g]).ToHashSet(); var groups = _p.Penumbra.ModGroups(mod);
        foreach (var g in PartSwitches.GroupsOf(groups.Keys)) _p.Penumbra.SetModChoices(c.id, mod, g, groups[g].options.Where(o => on.Contains(o) || !known.Contains(o) || newTicks?.Contains(o) == true).ToList(), out _);
    }
    public void Done() { if (_stopped && !_p.Gone) _p.Penumbra.RedrawPlayer(); }
}

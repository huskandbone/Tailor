// Tailor - what physics your character has right now (read only): which file
// Penumbra gives you, which mod it's from, that mod's physics options, and what
// the file does per body area.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Tailor.Core;

namespace Tailor;

public sealed class PhysicsInfo
{
    public string Race = "", GamePath = "", File = "", ModDir = "", ModName = "";
    public bool Vanilla;
    public PhybFile? Phyb;
    public Dictionary<PhysArea, PhysAreaInfo> Areas = new();
    public IReadOnlySet<string> Simulated = PhysicsReport.DefaultSimulated;
    public string Note = "Not looked yet.";
    public bool Loaded => Phyb != null;
    public Guid? Collection;
    public string CollectionName = "";
    public bool ModEnabled;
    // the physics mod's option groups that look like physics (name has "phys"), in mod order
    public List<(string Name, string[] Options, int Type)> Groups = new();
    public Dictionary<string, List<string>> Chosen = new();
    public DateTime When = DateTime.MinValue;
}

public sealed class PhysicsLoader
{
    readonly Plugin _p;
    public PhysicsInfo Info = new();
    public bool Loading;
    DateTime _again = DateTime.MaxValue;
    public string Error = "";

    public PhysicsLoader(Plugin p) { _p = p; }

    /// <summary>Look again in a moment (after an option change: Penumbra needs a frame or two).</summary>
    public void Soon(double seconds = 0.6) => _again = DateTime.UtcNow.AddSeconds(seconds);

    DateTime _watched = DateTime.MinValue, _polled = DateTime.MinValue;

    /// <summary>Call while the physics is on screen: changes made in Penumbra
    /// (other options, another mod) are picked up every few seconds.</summary>
    public void Watching() => _watched = DateTime.UtcNow;

    public void Update()
    {
        var now = DateTime.UtcNow;
        if (now >= _again && !Loading) { _again = DateTime.MaxValue; Load(); return; }
        if (Loading || (now - _watched).TotalSeconds > 1 || (now - _polled).TotalSeconds < 4) return;
        _polled = now;
        try { if (Changed()) Load(); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: physics check"); }
    }

    /// <summary>Did the physics file or the mod's ticked options change since we read them?</summary>
    bool Changed()
    {
        var i = Info;
        if (i.GamePath.Length == 0 || Plugin.Objects.LocalPlayer == null || !_p.Penumbra.Available) return false;
        var f = _p.Penumbra.ResolvePlayer(i.GamePath);
        string full = f;
        if (f.Length > 0) { try { full = Path.GetFullPath(f); } catch { } }
        if (!string.Equals(full, i.File, StringComparison.OrdinalIgnoreCase)) return true;
        if (i.ModDir.Length == 0 || i.Collection == null) return false;
        var now = _p.Penumbra.ModChoices(i.Collection.Value, i.ModDir, out var en);
        if (now == null) return false;
        if (en != i.ModEnabled) return true;
        foreach (var (g, _, _) in i.Groups)
        {
            var a = now.GetValueOrDefault(g) ?? new List<string>();
            var b = i.Chosen.GetValueOrDefault(g) ?? new List<string>();
            if (!a.OrderBy(x => x).SequenceEqual(b.OrderBy(x => x))) return true;
        }
        return false;
    }

    /// <summary>Asks Penumbra for your physics file and reads it. Game thread.</summary>
    public void Load()
    {
        var info = new PhysicsInfo { When = DateTime.UtcNow };
        var me = Plugin.Objects.LocalPlayer;
        if (me == null) { info.Note = "Waiting for your character..."; Info = info; Soon(3); return; }
        if (!_p.Penumbra.Available) { info.Note = "Penumbra isn't running."; Info = info; Soon(3); return; }
        info.Race = Plugin.RaceCode(me.Customize, out _);
        if (info.Race.Length == 0) { info.Note = "Couldn't tell your character's race."; Info = info; return; }
        info.GamePath = $"chara/human/{info.Race}/skeleton/base/b0001/phy_{info.Race}b0001.phyb";
        var file = _p.Penumbra.ResolvePlayer(info.GamePath);
        byte[]? vanilla = null;
        if (file.Length == 0)
        {
            info.Vanilla = true;
            try { vanilla = Plugin.Data.GetFile(info.GamePath)?.Data; } catch { }
            if (vanilla == null) { info.Note = "No physics file for your race (" + info.Race + ")."; Info = info; return; }
            info.ModName = "the game's own physics";
        }
        else
        {
            try { info.File = Path.GetFullPath(file); } catch { info.File = file; }
            info.ModDir = _p.Penumbra.ModDirOf(info.File);
            info.ModName = info.ModDir.Length > 0 ? _p.Penumbra.ModNameOf(info.File) : Path.GetFileName(info.File);
        }
        var coll = _p.Penumbra.PlayerCollection();
        if (coll != null) { info.Collection = coll.Value.id; info.CollectionName = coll.Value.name; }
        if (info.ModDir.Length > 0)
        {
            foreach (var (name, (opts, type)) in _p.Penumbra.ModGroups(info.ModDir))
                if (name.Contains("phys", StringComparison.OrdinalIgnoreCase) && opts.Length > 0)
                    info.Groups.Add((name, opts, type));
            if (info.Collection != null)
                info.Chosen = _p.Penumbra.ModChoices(info.Collection.Value, info.ModDir, out info.ModEnabled) ?? new();
        }
        Loading = true;
        var path = info.File;
        Task.Run(() =>
        {
            string note;
            PhybFile? ph = null;
            try
            {
                ph = PhybFile.Read(vanilla ?? System.IO.File.ReadAllBytes(path));
                note = "";
            }
            catch (Exception e) { note = "Couldn't read the physics file: " + e.Message; }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                Loading = false;
                info.Note = note;
                if (ph != null)
                {
                    info.Phyb = ph;
                    info.Areas = PhysicsReport.Areas(ph);
                    info.Simulated = PhysicsReport.Simulated(ph);
                }
                Info = info;
            });
        });
    }

    /// <summary>Ticks options in your physics mod (same as in Penumbra), then looks again.</summary>
    public void Choose(string group, List<string> options)
    {
        var i = Info;
        if (i.Collection == null || i.ModDir.Length == 0) { Error = "Penumbra didn't say which collection you're using."; return; }
        if (!_p.Penumbra.SetModChoices(i.Collection.Value, i.ModDir, group, options, out var err)) { Error = "Couldn't change it: " + err; return; }
        Error = "";
        i.Chosen[group] = options;
        _p.Penumbra.RedrawPlayer();
        Soon();
    }
}

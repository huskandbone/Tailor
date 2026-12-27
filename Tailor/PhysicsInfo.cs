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
    public string OptionsOf = "", OptionsDir = "";   // 0.2.70: the options shown are another mod's (the last physics mod)
    public Dictionary<string, List<string>> Chosen = new();
    public DateTime When = DateTime.MinValue;
    // 0.2.71: the file Tailor's changes go on (the physics mod's own, even while Tailor's own physics mod or preview is on)
    public bool Tailored;                        // the physics in use is Tailor's (its mod, or the preview)
    public byte[]? Base;
    public string BaseFrom = "";
    public Dictionary<PhysArea, PhysAreaInfo> BaseAreas = new();
}

public sealed class PhysicsLoader
{
    readonly Plugin _p;
    public PhysicsInfo Info = new();
    public bool Loading;
    // 0.2.70: the physics mod last seen, so its options stay on the tab when every one of them is unticked (then the game's own
    // physics is used and nothing points back at the mod)
    string _lastModDir => _p.Config.PhysicsModDir;
    string _lastModName => _p.Config.PhysicsModName;
    bool _searched;
    DateTime _again = DateTime.MaxValue;
    public string Error = "";

    public PhysicsLoader(Plugin p) { _p = p; }

    // ------------------------------------------------------------------ 0.2.71: changing it
    public const string OwnMod = "Tailor body physics", SettingsFile = "tailor_physics.json", PreviewTag = "Tailor physics";
    const int PreviewPriority = 99998;
    public Dictionary<PhysArea, AreaTune> Tune = new();
    public bool TuneChanged;                     // changed since the last save
    public bool Previewing, Saving;
    public string TuneNote = "";
    bool _tuneRead;
    DateTime _previewAt = DateTime.MaxValue;
    int _previewN;
    volatile bool _closed;
    public string OwnFolder => Path.Combine(_p.Penumbra.ModDirectory(), OwnMod);

    public AreaTune TuneOf(PhysArea a) { if (!Tune.TryGetValue(a, out var t)) Tune[a] = t = new AreaTune(); return t; }

    /// <summary>A slider moved: shown on your character a moment later (not on every frame of a drag).</summary>
    public void TuneMoved() { TuneChanged = true; _previewAt = DateTime.UtcNow.AddSeconds(0.35); }

    void ReadTune()
    {
        if (_tuneRead) return;
        _tuneRead = true;
        try { var f = Path.Combine(OwnFolder, SettingsFile); if (File.Exists(f)) Tune = BodyPhysics.Load(File.ReadAllText(f)); } catch { }
    }

    void PreviewNow()
    {
        var i = Info;
        if (i.Base == null || i.GamePath.Length == 0) return;
        var b = i.Base; var tune = Tune.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()); string gp = i.GamePath;
        string file = Path.Combine(_p.ConfigDir, $"physics_preview_{++_previewN % 2}.phyb");
        Task.Run(() =>
        {
            string err = "";
            try { File.WriteAllBytes(file, BodyPhysics.Apply(b, tune).file); }
            catch (Exception e) { err = e.Message; }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (_closed) return;      // Tailor was switched off meanwhile: nothing would take the preview down again
                if (err.Length > 0) { TuneNote = "Couldn't show it: " + err; return; }
                if (!_p.Penumbra.PreviewAs(PreviewTag, PreviewPriority, new Dictionary<string, string> { [gp] = file }, out var e2)) { TuneNote = "Couldn't show it: " + e2; return; }
                Previewing = true; TuneNote = "";
                _p.Penumbra.RedrawPlayer();
            });
        });
    }

    /// <summary>When Tailor closes: the preview goes (Penumbra keeps temporary mods otherwise).</summary>
    public void Close() { _closed = true; if (Previewing) { _p.Penumbra.StopPreviewAs(PreviewTag, PreviewPriority); _p.Penumbra.RedrawPlayer(); } }

    public void StopPreview()
    {
        if (!Previewing) return;
        _p.Penumbra.StopPreviewAs(PreviewTag, PreviewPriority);
        Previewing = false;
        _p.Penumbra.RedrawPlayer();
        Soon();
    }

    /// <summary>Back to what was saved (or the physics mod's own, if nothing was).</summary>
    public void Undo()
    {
        _tuneRead = false; Tune = new(); ReadTune();
        TuneChanged = false; StopPreview(); TuneNote = "Back to what was saved.";
    }

    /// <summary>Writes Tailor's own physics mod (made the first time) with the changes, turns it on above the physics mod.</summary>
    public void Save()
    {
        var i = Info;
        if (i.Base == null || i.GamePath.Length == 0 || Saving) return;
        if (i.Collection == null) { TuneNote = "Penumbra didn't say which collection you're using."; return; }
        Saving = true;
        var b = i.Base; var tune = Tune.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()); string gp = i.GamePath, folder = OwnFolder;
        bool isNew = !Directory.Exists(folder);
        string from = i.BaseFrom;
        Task.Run(() =>
        {
            string err = ""; int chains = 0;
            try
            {
                var (file, n) = BodyPhysics.Apply(b, tune); chains = n;
                void Fill(string to)
                {
                    var full = Path.Combine(to, gp.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                    // 0.2.95: each file whole or not at all (the game may be reading the one from before)
                    void Put(string name, string text) => BackupStore.WriteAtomic(Path.Combine(to, name), System.Text.Encoding.UTF8.GetBytes(text));
                    BackupStore.WriteAtomic(full, file);
                    Put(SettingsFile, BodyPhysics.Save(tune));
                    var meta = new System.Text.Json.Nodes.JsonObject
                    {
                        ["FileVersion"] = 3, ["Name"] = OwnMod, ["Author"] = "Tailor",
                        ["Description"] = $"Body physics changed in Tailor, on top of {from}. Turn this mod off to go back to it.",
                        ["Version"] = "1.0", ["Website"] = "", ["ModTags"] = new System.Text.Json.Nodes.JsonArray(),
                    };
                    Put("meta.json", meta.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                    var files = new System.Text.Json.Nodes.JsonObject();
                    foreach (var f in Directory.EnumerateFiles(Path.Combine(to, "chara"), "*.phyb", SearchOption.AllDirectories))
                        files[Path.GetRelativePath(to, f).Replace(Path.DirectorySeparatorChar, '/')] = Path.GetRelativePath(to, f);
                    var def = new System.Text.Json.Nodes.JsonObject
                    {
                        ["Name"] = "", ["Priority"] = 0, ["Files"] = files, ["FileSwaps"] = new System.Text.Json.Nodes.JsonObject(),
                        ["Manipulations"] = new System.Text.Json.Nodes.JsonArray(),
                    };
                    Put("default_mod.json", def.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                }
                // 0.2.96: the first time, whole or not there (the next save took a half-made one for one Penumbra knows)
                if (isNew) BackupStore.NewFolder(folder, Fill); else Fill(folder);
            }
            catch (Exception e)
            {
                err = e.Message;
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                Saving = false;
                if (err.Length > 0) { TuneNote = "Not saved: " + err; return; }
                if (isNew) { if (!_p.Penumbra.AddMod(OwnMod, out var ae)) { TuneNote = $"Made the folder \"{OwnMod}\", but Penumbra didn't take it ({ae}). Use Penumbra's Reload mods."; return; } }
                else _p.Penumbra.ReloadMod(OwnMod);
                var col = i.Collection!.Value;
                _p.Penumbra.SetModEnabled(col, OwnMod, true, out _);
                string physMod = _p.Config.PhysicsModDir;
                int prio = physMod.Length > 0 ? _p.Penumbra.ModPriority(col, physMod) + 1 : 1;
                _p.Penumbra.SetModPriority(col, OwnMod, Math.Max(prio, _p.Penumbra.ModPriority(col, OwnMod)));
                TuneChanged = false;
                _p.Penumbra.StopPreviewAs(PreviewTag, PreviewPriority); Previewing = false;
                _p.Penumbra.RedrawPlayer();
                TuneNote = $"Saved: \"{OwnMod}\" is on above {_lastModName} ({chains} chains changed). Turn it off in Penumbra to go back.";
                Soon();
            });
        });
    }

    /// <summary>Turns Tailor's own physics mod off (the physics mod's own physics again); the changes stay on the sliders.</summary>
    public void TakeOff()
    {
        var i = Info;
        if (i.Collection == null) return;
        StopPreview();
        _p.Penumbra.SetModEnabled(i.Collection.Value, OwnMod, false, out _);
        _p.Penumbra.RedrawPlayer();
        TuneNote = $"\"{OwnMod}\" is off: your physics mod's own physics again.";
        Soon();
    }

    /// <summary>Look again in a moment (after an option change: Penumbra needs a frame or two).</summary>
    public void Soon(double seconds = 0.6) => _again = DateTime.UtcNow.AddSeconds(seconds);

    DateTime _watched = DateTime.MinValue, _polled = DateTime.MinValue;

    /// <summary>Call while the physics is on screen: changes made in Penumbra
    /// (other options, another mod) are picked up every few seconds.</summary>
    public void Watching() => _watched = DateTime.UtcNow;

    public void Update()
    {
        var now = DateTime.UtcNow;
        if (now >= _previewAt && !Loading && Info.Base != null) { _previewAt = DateTime.MaxValue; PreviewNow(); }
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
            string cfg = Path.GetFullPath(_p.ConfigDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (info.File.StartsWith(cfg, StringComparison.OrdinalIgnoreCase) || string.Equals(info.ModDir, OwnMod, StringComparison.OrdinalIgnoreCase))
            {
                info.Tailored = true;
                info.ModName = info.ModDir.Length > 0 ? OwnMod : "Tailor's preview";
                info.ModDir = "";
            }
        }
        ReadTune();
        var coll = _p.Penumbra.PlayerCollection();
        if (coll != null) { info.Collection = coll.Value.id; info.CollectionName = coll.Value.name; }
        string optsDir = info.ModDir;
        if (optsDir.Length > 0 && _p.Penumbra.ModGroups(optsDir).Any(g => g.Key.Contains("phys", StringComparison.OrdinalIgnoreCase)))
        {
            if (_p.Config.PhysicsModDir != optsDir) { _p.Config.PhysicsModDir = optsDir; _p.Config.PhysicsModName = info.ModName; _p.SaveConfig(); }
        }
        else if (info.Vanilla && _lastModDir.Length == 0 && !_searched && info.Collection != null)
        {
            // never seen one: look for a mod that has a file for this physics path and options named "physics" (off the frame)
            _searched = true;
            string root = _p.Penumbra.ModDirectory(), want = info.GamePath;
            Task.Run(() =>
            {
                var found = new List<string>();
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(root))
                        foreach (var j in Directory.EnumerateFiles(dir, "*.json"))
                        {
                            if (new FileInfo(j).Length > 4_000_000) continue;
                            if (File.ReadAllText(j).Contains(want, StringComparison.OrdinalIgnoreCase)) { found.Add(Path.GetFileName(dir)); break; }
                        }
                }
                catch { }
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    foreach (var d in found)
                    {
                        if (!_p.Penumbra.ModGroups(d).Any(g => g.Key.Contains("phys", StringComparison.OrdinalIgnoreCase))) continue;
                        _p.Penumbra.ModChoices(info.Collection!.Value, d, out bool on);
                        if (!on && _p.Config.PhysicsModDir.Length > 0) continue;
                        _p.Config.PhysicsModDir = d; _p.Config.PhysicsModName = _p.Penumbra.ModList().GetValueOrDefault(d, d); _p.SaveConfig();
                        if (on) break;
                    }
                    if (_p.Config.PhysicsModDir.Length > 0) Soon(0);
                });
            });
        }
        else if ((info.Vanilla || info.Tailored) && _lastModDir.Length > 0)
        {
            optsDir = _lastModDir;
            if (!info.Tailored) info.Note = $"None of {_lastModName}'s physics options is on, so the game's own physics is used. Tick one below to turn it back on.";
        }
        if (optsDir.Length > 0)
        {
            var keepDir = info.ModDir; info.ModDir = optsDir;
            foreach (var (name, (opts, type)) in _p.Penumbra.ModGroups(info.ModDir))
                if (name.Contains("phys", StringComparison.OrdinalIgnoreCase) && opts.Length > 0)
                    info.Groups.Add((name, opts, type));
            if (info.Collection != null)
                info.Chosen = _p.Penumbra.ModChoices(info.Collection.Value, info.ModDir, out info.ModEnabled) ?? new();
            if (keepDir.Length == 0) { info.OptionsOf = _lastModName; info.ModDir = keepDir; info.OptionsDir = optsDir; }
        }
        Loading = true;
        var path = info.File;
        // 0.2.71: the base for changes - with Tailor's own physics on, the physics mod's own file for the ticked options
        string baseFile = info.Tailored ? "" : path;
        byte[]? baseVanilla = vanilla;
        string lastDir = _lastModDir, lastName = _lastModName, modsDir = _p.Penumbra.ModDirectory();
        info.BaseFrom = info.ModName;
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
            // 0.2.95: the reading and the sums here, not on the game's frame ("physics" in frame-costs.log)
            if (ph != null)
                try { var ar = PhysicsReport.Areas(ph); var sim = PhysicsReport.Simulated(ph); info.Phyb = ph; info.Areas = ar; info.Simulated = sim; }
                catch (Exception e) { ph = null; note = "Couldn't read the physics file: " + e.Message; }
            if (info.Tailored)
            {
                try { if (lastDir.Length > 0) baseFile = BodyPhysics.ModFileFor(Path.Combine(modsDir, lastDir), info.GamePath, info.Chosen); }
                catch (Exception e) { Plugin.Log.Warning(e, "Tailor: looking for the physics mod's own file"); }
                if (baseFile.Length == 0) try { baseVanilla = Plugin.Data.GetFile(info.GamePath)?.Data; } catch { }
                info.BaseFrom = baseFile.Length > 0 ? lastName : "the game's own physics";
            }
            byte[]? bs = null; Dictionary<PhysArea, PhysAreaInfo>? ba = null;
            try { bs = baseFile.Length > 0 ? System.IO.File.ReadAllBytes(baseFile) : baseVanilla; if (bs != null) ba = PhysicsReport.Areas(PhybFile.Read(bs)); }
            catch { bs = null; }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                Loading = false;
                info.Note = note;
                info.Base = bs; if (ba != null) info.BaseAreas = ba;
                Info = info;
            });
        });
    }

    /// <summary>Ticks options in your physics mod (same as in Penumbra), then looks again.</summary>
    public void Choose(string group, List<string> options)
    {
        var i = Info;
        string dir = i.ModDir.Length > 0 ? i.ModDir : i.OptionsDir;
        if (i.Collection == null || dir.Length == 0) { Error = "Penumbra didn't say which collection you're using."; return; }
        if (!_p.Penumbra.SetModChoices(i.Collection.Value, dir, group, options, out var err)) { Error = "Couldn't change it: " + err; return; }
        Error = "";
        i.Chosen[group] = options;
        _p.Penumbra.RedrawPlayer();
        Soon();
    }
}

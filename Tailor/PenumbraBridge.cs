// Tailor - everything it asks Penumbra.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Plugin;

namespace Tailor;

/// <summary>A model file on the character that comes from a Penumbra mod.</summary>
public sealed class WornModel
{
    public string FullPath = "";          // the file on disk
    public string ModDir = "";            // the mod's folder name (what Penumbra calls its directory)
    public string ModName = "";
    public string RelPath = "";           // inside the mod folder
    public List<string> GamePaths = new();
    public string Label => $"{SlotName} - {ModName}";
    public string SlotName
    {
        get
        {
            var g = GamePaths.FirstOrDefault() ?? RelPath;
            var f = Path.GetFileNameWithoutExtension(g).ToLowerInvariant();
            if (f.EndsWith("_top")) return "Chest";
            if (f.EndsWith("_dwn")) return "Legs";
            if (f.EndsWith("_glv")) return "Hands";
            if (f.EndsWith("_sho")) return "Feet";
            if (f.EndsWith("_met")) return "Head";
            if (f.EndsWith("_ear")) return "Earrings";
            if (f.EndsWith("_nek")) return "Necklace";
            if (f.EndsWith("_wrs")) return "Bracelets";
            if (f.EndsWith("_rir") || f.EndsWith("_ril")) return "Ring";
            if (g.Contains("/hair/")) return "Hair";
            if (g.Contains("/tail/")) return "Tail";
            if (g.Contains("/body/")) return "Body";
            if (g.Contains("/face/")) return "Face";
            return "Model";
        }
    }
    /// <summary>The race code in the game path (c0201...), or "".</summary>
    public string Race
    {
        get
        {
            var name = Path.GetFileName(GamePaths.FirstOrDefault() ?? "");
            return name.Length >= 5 && name[0] == 'c' ? name.Substring(0, 5) : "";
        }
    }
}

/// <summary>Penumbra's IPC, called by label (the same labels and types as
/// Penumbra.Api 5.19, without shipping that package and its UI library).</summary>
public sealed class PenumbraBridge
{
    public const string Tag = "Tailor";
    public const int Priority = 99999;
    const int Success = 0;            // PenumbraApiEc.Success
    const int RedrawTypeRedraw = 0;   // RedrawType.Redraw
    readonly IDalamudPluginInterface _pi;

    public PenumbraBridge(IDalamudPluginInterface pi) { _pi = pi; }

    public bool Available
    {
        get
        {
            try { var v = _pi.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5").InvokeFunc(); return v.Item1 >= 5; }
            catch { return false; }
        }
    }

    public string ModDirectory()
    {
        try { return _pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory").InvokeFunc() ?? ""; } catch { return ""; }
    }

    public Dictionary<string, string> ModList()
    {
        try { return _pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList").InvokeFunc() ?? new(); } catch { return new(); }
    }

    /// <summary>The .mdl files from mods on the player right now.</summary>
    /// <summary>The file Penumbra gives your character for a game path, or "" when no mod changes it.</summary>
    public string ResolvePlayer(string gamePath)
    {
        try
        {
            var r = _pi.GetIpcSubscriber<string, string>("Penumbra.ResolvePlayerPath").InvokeFunc(gamePath) ?? "";
            if (r.StartsWith('|'))
            {
                int end = r.IndexOf('|', 1);
                r = end < 0 ? "" : r.Substring(end + 1);
            }
            if (r.Length == 0 || string.Equals(r.Replace('\\', '/'), gamePath, StringComparison.OrdinalIgnoreCase)) return "";
            return r;
        }
        catch { return ""; }
    }

    /// <summary>The mod folder (directory name) a file on disk belongs to, or "".</summary>
    public string ModDirOf(string fullPath)
    {
        var dir = ModDirectory();
        if (dir.Length == 0) return "";
        string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "";
        var rel = fullPath.Substring(root.Length);
        int cut = rel.IndexOfAny(new[] { '\\', '/' });
        return cut <= 0 ? "" : rel.Substring(0, cut);
    }

    /// <summary>The collection your character uses (id, name); null if Penumbra can't say.</summary>
    public (Guid id, string name)? PlayerCollection()
    {
        try
        {
            var r = _pi.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5").InvokeFunc(0);
            return r.Item1 ? r.Item3 : null;
        }
        catch { return null; }
    }

    /// <summary>A mod's option groups: name -> (options, type 0 single / 1 multi / 2 imc / 3 combining).</summary>
    public IReadOnlyDictionary<string, (string[] options, int type)> ModGroups(string modDir)
    {
        try
        {
            var r = _pi.GetIpcSubscriber<string, string, IReadOnlyDictionary<string, (string[], int)>?>("Penumbra.GetAvailableModSettings.V5")
                       .InvokeFunc(modDir, string.Empty);
            return r == null ? new Dictionary<string, (string[], int)>() : r.ToDictionary(kv => kv.Key, kv => (kv.Value.Item1, kv.Value.Item2));
        }
        catch { return new Dictionary<string, (string[], int)>(); }
    }

    /// <summary>What's ticked in a mod for a collection: group -> chosen options (null if unknown).</summary>
    public Dictionary<string, List<string>>? ModChoices(Guid collection, string modDir, out bool enabled)
    {
        enabled = false;
        try
        {
            var (ec, t) = _pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>("Penumbra.GetCurrentModSettings.V5")
                             .InvokeFunc(collection, modDir, string.Empty, false);
            if (ec != Success || t == null) return null;
            enabled = t.Value.Item1;
            return t.Value.Item3;
        }
        catch { return null; }
    }

    /// <summary>Ticks exactly these options of a group (same as clicking them in Penumbra).</summary>
    public bool SetModChoices(Guid collection, string modDir, string group, IReadOnlyList<string> options, out string error)
    {
        error = "";
        try
        {
            int ec = _pi.GetIpcSubscriber<Guid, string, string, string, IReadOnlyList<string>, int>("Penumbra.TrySetModSettings.V5")
                        .InvokeFunc(collection, modDir, string.Empty, group, options);
            if (ec != Success && ec != 1) { error = "Penumbra error " + ec; return false; }
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    /// <summary>The mod a file on disk belongs to (its name), or "" when it isn't in Penumbra's mod folder.</summary>
    public string ModNameOf(string fullPath, Dictionary<string, string>? names = null)
    {
        var dir = ModDirectory();
        if (dir.Length == 0) return "";
        string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "";
        var rel = fullPath.Substring(root.Length);
        int cut = rel.IndexOfAny(new[] { '\\', '/' });
        if (cut <= 0) return "";
        var modDir = rel.Substring(0, cut);
        return (names ?? ModList()).GetValueOrDefault(modDir, modDir);
    }

    /// <summary>0.2.8: every file on your character right now, modded or not - models, textures, materials, skeletons,
    /// physics...: (file or game path, game paths). Game thread.</summary>
    public List<(string actual, List<string> games)> AllFiles()
    {
        var res = new List<(string, List<string>)>();
        Dictionary<string, HashSet<string>>?[] all;
        try
        {
            all = _pi.GetIpcSubscriber<ushort[], Dictionary<string, HashSet<string>>?[]>("Penumbra.GetGameObjectResourcePaths.V5")
                     .InvokeFunc(new ushort[] { 0 });
        }
        catch { return res; }
        var paths = all != null && all.Length > 0 ? all[0] : null;
        if (paths == null) return res;
        foreach (var (actual, games) in paths)
        {
            // Penumbra can put "|prefix|" in front of a path; the file is what follows
            var path = actual;
            if (path.StartsWith('|'))
            {
                int end = path.IndexOf('|', 1);
                if (end < 0) continue;
                path = path.Substring(end + 1);
            }
            res.Add((path, games.ToList()));
        }
        return res;
    }

    /// <summary>0.2.91: the game paths a file loaded on your character stands for (null: not one Penumbra knows of). Asks Penumbra once, when first needed. Game thread.</summary>
    public Func<string, List<string>?> GamePathsOfLoaded()
    {
        static string Key(string p) { if (p.StartsWith('|') && p.IndexOf('|', 1) is var e && e > 0) p = p.Substring(e + 1); return p.Replace('\\', '/'); }
        Dictionary<string, List<string>>? map = null;
        return file =>
        {
            if (!file.EndsWith(".sklb", StringComparison.OrdinalIgnoreCase)) return null;
            if (map == null) { map = new(StringComparer.OrdinalIgnoreCase); foreach (var (actual, games) in AllFiles()) map[Key(actual)] = games; }
            return map.GetValueOrDefault(Key(file));
        };
    }

    /// <summary>Every model on your character, modded or not: (file or game path, game paths). Game thread.</summary>
    public List<(string actual, List<string> games)> AllModels() =>
        AllFiles().Where(f => f.actual.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>0.2.9: every mod's settings in a collection at once, inheritance counted, temporary settings left out:
    /// mod folder -> (on, priority, group -> picked options). Null if Penumbra can't say.</summary>
    public Dictionary<string, (bool on, int priority, Dictionary<string, List<string>> choices)>? AllModSettings(Guid collection)
    {
        try
        {
            var (ec, all) = _pi.GetIpcSubscriber<Guid, bool, bool, int, (int, Dictionary<string, (bool, int, Dictionary<string, List<string>>, bool, bool)>?)>("Penumbra.GetAllModSettings")
                               .InvokeFunc(collection, false, true, 0);
            if (ec != Success || all == null) return null;
            return all.ToDictionary(kv => kv.Key, kv => (kv.Value.Item1, kv.Value.Item2, kv.Value.Item3 ?? new()), StringComparer.OrdinalIgnoreCase);
        }
        catch { return null; }
    }

    /// <summary>0.2.9: one mod's settings in a collection (the slower way, mod by mod, if AllModSettings isn't there).</summary>
    public (bool on, int priority, Dictionary<string, List<string>> choices)? ModSettings(Guid collection, string modDir)
    {
        try
        {
            var (ec, t) = _pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>("Penumbra.GetCurrentModSettings.V5")
                             .InvokeFunc(collection, modDir, string.Empty, false);
            if (ec != Success || t == null) return null;
            return (t.Value.Item1, t.Value.Item2, t.Value.Item3 ?? new());
        }
        catch { return null; }
    }

    /// <summary>0.2.9: opens Penumbra's window on a mod (TabType.Mods = 1).</summary>
    public bool OpenMod(string modDir, out string error)
    {
        error = "";
        try
        {
            int ec = _pi.GetIpcSubscriber<int, string, string, int>("Penumbra.OpenMainWindow.V5").InvokeFunc(1, modDir, string.Empty);
            if (ec != Success) { error = "Penumbra error " + ec; return false; }
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    /// <summary>0.2.8: Penumbra's texture converter: writes <paramref name="input"/> as <paramref name="output"/> in a
    /// TextureType (Penumbra.Api Enums/TextureType), with its smaller copies. Null (and why) if Penumbra won't start it.</summary>
    public System.Threading.Tasks.Task? ConvertTexture(string input, string output, int textureType, bool mipMaps, out string error)
    {
        error = "";
        try
        {
            return _pi.GetIpcSubscriber<string, string, int, bool, System.Threading.Tasks.Task>("Penumbra.ConvertTextureFile")
                      .InvokeFunc(input, output, textureType, mipMaps);
        }
        catch (Exception e) { error = e.Message; return null; }
    }

    /// <summary>0.2.8: turns a whole mod on or off in a collection (the same as its tick box in Penumbra).</summary>
    public bool SetModEnabled(Guid collection, string modDir, bool on, out string error)
    {
        error = "";
        try
        {
            int ec = _pi.GetIpcSubscriber<Guid, string, string, bool, int>("Penumbra.TrySetMod.V5")
                        .InvokeFunc(collection, modDir, string.Empty, on);
            if (ec != Success && ec != 1) { error = "Penumbra error " + ec; return false; }
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    public List<WornModel> WornModels()
    {
        var res = new List<WornModel>();
        var dir = ModDirectory();
        if (dir.Length == 0) return res;
        string root = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var names = ModList();
        foreach (var (path, games) in AllModels())
        {
            string full;
            try { full = Path.GetFullPath(path); } catch { continue; }
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // the game's own file, or ours
            var rel = full.Substring(root.Length);
            int cut = rel.IndexOfAny(new[] { '\\', '/' });
            if (cut <= 0) continue;
            var modDir = rel.Substring(0, cut);
            res.Add(new WornModel
            {
                FullPath = full, ModDir = modDir, ModName = names.GetValueOrDefault(modDir, modDir),
                RelPath = rel.Substring(cut + 1), GamePaths = games.OrderBy(x => x).ToList(),
            });
        }
        return res.OrderBy(m => m.SlotName).ThenBy(m => m.ModName).ToList();
    }

    /// <summary>Shows files in place of the game paths, on everyone, above every mod (with Penumbra edits such as a hair's EST
    /// entry, in Penumbra's own string form - see Manips).</summary>
    public bool Preview(Dictionary<string, string> gamePathToFile, out string error, string manips = "")
    {
        error = "";
        try
        {
            StopPreview();
            int ec = _pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll.V5")
                        .InvokeFunc(Tag, gamePathToFile, manips ?? string.Empty, Priority);
            if (ec != Success) { error = "Penumbra error " + ec; return false; }
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    /// <summary>Penumbra edits in the form its temporary mods take them (Core.PenumbraMeta).</summary>
    public static string Manips(IEnumerable<System.Text.Json.Nodes.JsonObject> edits) => Tailor.Core.PenumbraMeta.Encode(edits);

    /// <summary>0.2.71: a second preview of Tailor's own (body physics), beside the piece preview.</summary>
    public bool PreviewAs(string tag, int priority, Dictionary<string, string> gamePathToFile, out string error)
    {
        error = "";
        try
        {
            StopPreviewAs(tag, priority);
            int ec = _pi.GetIpcSubscriber<string, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryModAll.V5")
                        .InvokeFunc(tag, gamePathToFile, string.Empty, priority);
            if (ec != Success) { error = "Penumbra error " + ec; return false; }
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    public void StopPreviewAs(string tag, int priority)
    {
        try { _pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll.V5").InvokeFunc(tag, priority); } catch { }
    }

    /// <summary>0.2.71: a mod's priority in a collection (0 when unknown).</summary>
    public int ModPriority(Guid collection, string modDir)
    {
        try
        {
            var (ec, t) = _pi.GetIpcSubscriber<Guid, string, string, bool, (int, (bool, int, Dictionary<string, List<string>>, bool)?)>("Penumbra.GetCurrentModSettings.V5")
                             .InvokeFunc(collection, modDir, string.Empty, false);
            return ec == Success && t != null ? t.Value.Item2 : 0;
        }
        catch { return 0; }
    }

    public bool SetModPriority(Guid collection, string modDir, int priority)
    {
        try
        {
            int ec = _pi.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.TrySetModPriority.V5").InvokeFunc(collection, modDir, string.Empty, priority);
            return ec == Success || ec == 1;
        }
        catch { return false; }
    }

    public void StopPreview()
    {
        try { _pi.GetIpcSubscriber<string, int, int>("Penumbra.RemoveTemporaryModAll.V5").InvokeFunc(Tag, Priority); } catch { }
    }

    /// <summary>0.2.29: tells Penumbra about a mod folder just made in its mod folder.</summary>
    public bool AddMod(string modDir, out string error)
    {
        error = "";
        try
        {
            int ec = _pi.GetIpcSubscriber<string, int>("Penumbra.AddMod.V5").InvokeFunc(modDir);
            if (ec != Success) { error = "Penumbra error " + ec; return false; }
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    public void ReloadMod(string modDir)
    {
        try { _pi.GetIpcSubscriber<string, string, int>("Penumbra.ReloadMod.V5").InvokeFunc(modDir, string.Empty); } catch { }
    }

    public void RedrawPlayer()
    {
        try { _pi.GetIpcSubscriber<int, int, object>("Penumbra.RedrawObject.V5").InvokeAction(0, RedrawTypeRedraw); } catch { }
    }
}

// Tailor - the models an installed Penumbra mod brings, whether it's on or not (0.1.18). Read from the mod's
// own option files (default_mod.json, group_*.json).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Tailor.Core;

public sealed class ModModel
{
    public string RelPath = "";                    // inside the mod folder, with forward slashes
    public List<string> GamePaths = new();
    public List<string> Options = new();           // "Default", "Group: Option"...
    public string Slot
    {
        get
        {
            var g = GamePaths.FirstOrDefault() ?? RelPath;
            var f = Path.GetFileNameWithoutExtension(g).ToLowerInvariant();
            foreach (var (end, name) in new[] { ("_top", "Chest"), ("_dwn", "Legs"), ("_glv", "Hands"), ("_sho", "Feet"), ("_met", "Head"), ("_ear", "Earrings"),
                                                ("_nek", "Necklace"), ("_wrs", "Bracelets"), ("_rir", "Ring"), ("_ril", "Ring") })
                if (f.EndsWith(end, StringComparison.Ordinal)) return name;
            if (g.Contains("/hair/")) return "Hair";
            if (g.Contains("/tail/")) return "Tail";
            if (g.Contains("/body/")) return "Body";
            if (g.Contains("/face/")) return "Face";
            if (g.Contains("/zear/")) return "Ears";
            return "Model";
        }
    }
}

public static class ModModels
{
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>Every model file the mod's options put into the game (each once, with all its game paths and options), the ones
    /// that are really in the folder, by slot then name.</summary>
    public static List<ModModel> List(string modRoot)
    {
        var opts = new ModOptions(modRoot);
        var byRel = new Dictionary<string, ModModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in opts.Containers())
        {
            if (c.Node["Files"] is not JsonObject files) continue;
            foreach (var (gp, v) in files)
            {
                if (!gp.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || v is not JsonValue jv || !jv.TryGetValue<string>(out var rel) || rel.Length == 0) continue;
                var r = Norm(rel);
                if (!byRel.TryGetValue(r, out var m)) byRel[r] = m = new ModModel { RelPath = r };
                var g = Norm(gp).ToLowerInvariant();
                if (!m.GamePaths.Contains(g)) m.GamePaths.Add(g);
                if (!m.Options.Contains(c.Name)) m.Options.Add(c.Name);
            }
        }
        return byRel.Values.Where(m => File.Exists(Path.Combine(modRoot, m.RelPath)))
                    .Select(m => { m.GamePaths.Sort(StringComparer.Ordinal); return m; })
                    .OrderBy(m => m.Slot, StringComparer.Ordinal).ThenBy(m => m.RelPath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>0.2.82: what a model needs from its own mod to look right on you while that mod is off (game path -> file on
    /// disk): the materials, textures and bones of the option it's in, then, from the other options, what belongs to the same
    /// piece - the first one the mod has of each.</summary>
    public static Dictionary<string, string> Along(ModOptions mod, string relPath, IEnumerable<string> gamePaths)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string model = Norm(relPath);
        var folders = gamePaths.Select(g => Norm(g).ToLowerInvariant()).Where(g => g.Contains("/model/"))
                               .Select(g => g[..(g.IndexOf("/model/", StringComparison.Ordinal) + 1)]).Distinct().ToList();
        var all = mod.Containers().Select(c => c.Node["Files"] as JsonObject).Where(f => f != null)
                     .Select(f => f!.Where(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var r) && r.Length > 0)
                                    .Select(kv => (game: Norm(kv.Key).ToLowerInvariant(), rel: Norm(kv.Value!.GetValue<string>()))).ToList()).ToList();
        bool Has(List<(string game, string rel)> f) => f.Any(x => string.Equals(x.rel, model, StringComparison.OrdinalIgnoreCase));
        void Take(IEnumerable<(string game, string rel)> files)
        {
            foreach (var (g, r) in files)
            {
                if (g.EndsWith(".mdl", StringComparison.Ordinal) || res.ContainsKey(g)) continue;
                var full = Path.GetFullPath(Path.Combine(mod.Root, r));
                if (File.Exists(full)) res[g] = full;
            }
        }
        if (all.FirstOrDefault(Has) is { } own) Take(own);
        foreach (var f in all) Take(f.Where(x => folders.Any(d => x.game.StartsWith(d, StringComparison.Ordinal))));
        return res;
    }
}

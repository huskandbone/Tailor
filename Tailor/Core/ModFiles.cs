// Tailor - the files a mod puts into the game with the options picked in a collection (0.2.9, for the Size tab), and
// what kind of file each is. Reads the mod's own option files (both layouts, through ModOptions); never writes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class ModFiles
{
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>Game path -> file inside the mod folder, for the default option and the options picked
    /// (<paramref name="choices"/>: group name -> picked option names; a group missing from it gets its own default).
    /// Within the mod, a group with a higher Priority wins a game path, as in Penumbra.</summary>
    public static Dictionary<string, string> Chosen(string modRoot, IReadOnlyDictionary<string, List<string>>? choices)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var opts = new ModOptions(modRoot);
        if (opts.Default(create: false) is { } def) Add(res, def.Node);
        var groups = new List<JsonObject>();
        foreach (var (file, root) in opts.Files)
        {
            if (opts.OneFile) { if (root["Groups"] is JsonArray ga) groups.AddRange(ga.OfType<JsonObject>()); }
            else if (file.StartsWith("group_", StringComparison.OrdinalIgnoreCase) && root is JsonObject go) groups.Add(go);
        }
        foreach (var g in groups.Select((g, i) => (g, i)).OrderBy(x => Int(x.g["Priority"])).ThenBy(x => x.i).Select(x => x.g))
        {
            string name = Str(g["Name"]);
            string type = Str(g["Type"]);
            if (type.Equals("Imc", StringComparison.OrdinalIgnoreCase)) continue;          // switches only, no files
            var options = g["Options"] as JsonArray ?? new JsonArray();
            var names = options.Select(o => Str((o as JsonObject)?["Name"])).ToList();
            var picked = Picked(g, type, names, choices != null && choices.TryGetValue(name, out var c) ? c : null);
            if (type.Equals("Combining", StringComparison.OrdinalIgnoreCase))
            {
                int mask = 0;
                for (int i = 0; i < names.Count && i < 31; i++) if (picked.Contains(i)) mask |= 1 << i;
                if (g["Containers"] is JsonArray cs && mask < cs.Count && cs[mask] is JsonObject co) Add(res, co);
                continue;
            }
            foreach (int i in picked.OrderBy(i => Int((options[i] as JsonObject)?["Priority"])).ThenBy(i => i))
                if (options[i] is JsonObject o) Add(res, o);
        }
        return res;
    }

    /// <summary>The picked options' indices: from the collection's choices, or the group's DefaultSettings (an index for a
    /// single-choice group, a bit mask for the others).</summary>
    static HashSet<int> Picked(JsonObject g, string type, List<string> names, List<string>? chosen)
    {
        var res = new HashSet<int>();
        if (chosen != null)
        {
            foreach (var n in chosen)
            {
                int i = names.FindIndex(x => string.Equals(x, n, StringComparison.Ordinal));
                if (i >= 0) res.Add(i);
            }
            return res;
        }
        long d = Int(g["DefaultSettings"]);
        if (type.Equals("Single", StringComparison.OrdinalIgnoreCase)) { if (d >= 0 && d < names.Count) res.Add((int)d); }
        else for (int i = 0; i < names.Count && i < 63; i++) if ((d & (1L << i)) != 0) res.Add(i);
        return res;
    }

    static void Add(Dictionary<string, string> res, JsonObject container)
    {
        if (container["Files"] is not JsonObject files) return;
        foreach (var (gp, v) in files)
            if (v is JsonValue jv && jv.TryGetValue<string>(out var rel) && rel.Length > 0)
                res[Norm(gp).ToLowerInvariant()] = Norm(rel);
    }

    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static long Int(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<long>(out var l) ? l : v.TryGetValue<int>(out var i) ? i : 0) : 0;

    // ------------------------------------------------------------------ kinds
    public const string Textures = "Textures", Models = "Models", Materials = "Materials", Animations = "Emotes and animations",
                        Effects = "Effects", Sounds = "Sounds", Skeleton = "Skeleton and physics", Other = "Other";
    public static readonly string[] Kinds = { Textures, Animations, Effects, Sounds, Models, Materials, Skeleton, Other };

    /// <summary>What kind of file a game path is, in plain words.</summary>
    public static string KindOf(string gamePath)
    {
        string g = Norm(gamePath).ToLowerInvariant();
        string ext = Path.GetExtension(g).TrimStart('.');
        if (ext is "avfx" or "atex" || (ext == "tex" && g.StartsWith("vfx/"))) return Effects;
        return ext switch
        {
            "tex" => Textures,
            "mdl" => Models,
            "mtrl" => Materials,
            "pap" or "tmb" => Animations,
            "scd" => Sounds,
            "sklb" or "skp" or "phyb" or "pbd" or "eid" => Skeleton,
            _ => Other,
        };
    }

    static readonly Regex RaceDir = new(@"^chara/human/(c\d{4})/", RegexOptions.Compiled);
    static readonly Regex GearDir = new(@"^(chara/(?:equipment|accessory|weapon)/[a-z]\d{4}/)", RegexOptions.Compiled);

    /// <summary>What's on the character now, for deciding what else could travel with them: the race folders their files
    /// come from (their own and the ones the game falls back to) and the gear folders they wear.</summary>
    public sealed class Wearer
    {
        public readonly HashSet<string> Races = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Gear = new(StringComparer.OrdinalIgnoreCase);

        public Wearer(IEnumerable<string> loadedGamePaths)
        {
            foreach (var raw in loadedGamePaths)
            {
                var g = Norm(raw).ToLowerInvariant();
                var r = RaceDir.Match(g); if (r.Success) Races.Add(r.Groups[1].Value);
                var e = GearDir.Match(g); if (e.Success) Gear.Add(e.Groups[1].Value);
            }
        }
    }

    /// <summary>Whether a file a mod swaps in could load on this character later (and so travel to other players) even
    /// though it isn't loaded now: their emotes and animations, effects and sounds - for their race and the gear they
    /// wear. Menus, places, monsters and mounts, other races and gear they don't wear are left out.</summary>
    public static bool CouldTravel(string gamePath, Wearer w)
    {
        string g = Norm(gamePath).ToLowerInvariant();
        string kind = KindOf(g);
        bool moving = kind is Animations or Effects or Sounds || g.StartsWith("vfx/") || g.StartsWith("sound/");
        if (!moving) return false;
        if (g.StartsWith("ui/") || g.StartsWith("bg/") || g.StartsWith("bgcommon/") || g.StartsWith("chara/monster/") || g.StartsWith("chara/demihuman/"))
            return false;
        var r = RaceDir.Match(g);
        if (r.Success) return w.Races.Contains(r.Groups[1].Value);
        var e = GearDir.Match(g);
        if (e.Success) return w.Gear.Contains(e.Groups[1].Value);
        return true;      // chara/action, vfx/, sound/, chara/common...: anyone's emotes and casts
    }
}

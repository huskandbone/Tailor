// Tailor - the game's per-item switches (EQP, "equipment parameters"). One of them, "Disable Breast Physics", stops the
// breasts bouncing while a top is worn: no weights can make that top move (seen on a top for item e0461:
// only that top lost its bounce). This reads the game's table and a mod's own EQP edits, and adds the edit that turns
// breast physics back on - in the mod option that brings the top's model, in Penumbra's format.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class Eqp
{
    public const string GamePath = "chara/xls/equipmentparameter/equipmentparameter.eqp";
    /// <summary>The game's value for sets the table leaves out (Penumbra's Eqp.DefaultEntry).</summary>
    public const ulong DefaultEntry = 0x3fe00070603f00;
    public const ulong BodyMask = 0xFFFF;                     // the body (chest) slot's switches: the low 16 bits
    public const ulong BodyDisableBreastPhysics = 0x4000;
    const int BlockSize = 160, NumBlocks = 64;

    /// <summary>The game's entry for a gear set, as Penumbra reads it (ExpandedEqpGmpBase.GetDefaultInternal): the first
    /// 8 bytes say which blocks of 160 sets are in the file; a missing block means the default entry.</summary>
    public static ulong Entry(byte[] file, int setId)
    {
        if (setId <= 0) setId = 1;
        int block = setId / BlockSize;
        if (block >= NumBlocks || file.Length < 8) return DefaultEntry;
        ulong control = BitConverter.ToUInt64(file, 0);
        ulong bit = 1ul << block;
        if ((control & bit) == 0) return DefaultEntry;
        int count = BitOperations.PopCount(control & (bit - 1));
        long at = ((long)BlockSize * count + setId % BlockSize) * 8;
        return at + 8 <= file.Length ? BitConverter.ToUInt64(file, (int)at) : DefaultEntry;
    }

    // 0.1.29, a hat's switches: the head slot's 24 bits, from bit 40 (names as Penumbra shows them)
    public const ulong HeadMask = 0xFFFFFFul << 40;
    public const ulong HeadHideScalp = 0x02ul << 40;            // "Hide Scalp": hides the hair's parts marked to hide under hats
    public const ulong HeadHideHair = 0x04ul << 40;             // "Hide Hair": hides all of the hair
    public const ulong HeadShowHairOverride = 0x08ul << 40;
    public const ulong HeadShowEarHuman = 0x0400ul << 40, HeadShowEarMiqote = 0x0800ul << 40, HeadShowEarAuRa = 0x1000ul << 40, HeadShowEarViera = 0x2000ul << 40;
    public const ulong HeadDisableBangsPhysics = 0x4000ul << 40, HeadDisableHairPhysics = 0x8000ul << 40;
    public const ulong HeadShowHrothgarHat = 0x010000ul << 40, HeadShowVieraHat = 0x020000ul << 40;

    static readonly Regex HatPath = new(@"chara/equipment/e(\d{4})/model/c\d{4}e\d{4}_met\.mdl$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>"chara/equipment/e0461/model/c0201e0461_met.mdl" -> 461; -1 for anything that isn't a hat.</summary>
    public static int HatSetId(IEnumerable<string> gamePaths)
    {
        foreach (var g in gamePaths)
        {
            var m = HatPath.Match(g.Replace('\\', '/'));
            if (m.Success) return int.Parse(m.Groups[1].Value);
        }
        return -1;
    }

    static readonly Regex TopPath = new(@"chara/equipment/e(\d{4})/model/c\d{4}e\d{4}_top\.mdl$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>"chara/equipment/e0461/model/c0201e0461_top.mdl" -> 461; -1 for anything that isn't a top.</summary>
    public static int TopSetId(IEnumerable<string> gamePaths)
    {
        foreach (var g in gamePaths)
        {
            var m = TopPath.Match(g.Replace('\\', '/'));
            if (m.Success) return int.Parse(m.Groups[1].Value);
        }
        return -1;
    }
}

/// <summary>A Penumbra mod's options as editable JSON. Two layouts: the older one, a default_mod.json and a group_*.json per
/// group; and the one-file one (mod format 4, Penumbra from late August 2026), where meta.json holds it all - "DefaultData"
/// for the default option and "Groups" for the rest - and the old files are left behind as .bak.
/// 0.2.0: before, only the older layout was read. On a one-file mod every option edit (the chest's physics switch, a
/// hat's switches, a hair's skeleton) went into a new default_mod.json that Penumbra no longer opens, so it did nothing.</summary>
public sealed class ModOptions
{
    public sealed record Container(string File, string Name, JsonObject Node);

    public const string MetaFile = "meta.json", DefaultFile = "default_mod.json";

    public readonly string Root;
    public readonly Dictionary<string, JsonNode> Files = new(StringComparer.OrdinalIgnoreCase);   // file name -> its JSON
    readonly Dictionary<string, bool> _bom = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The mod keeps everything in meta.json (mod format 4 and later).</summary>
    public bool OneFile { get; private set; }

    static (JsonNode? node, bool bom) ReadJson(string path) => ReadJson(File.ReadAllBytes(path));
    static (JsonNode? node, bool bom) ReadJson(byte[] raw)
    {
        bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        return (JsonNode.Parse(Encoding.UTF8.GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0))), bom);
    }

    /// <summary>Whether a mod folder is in the one-file layout: its meta.json says format 4 or later.</summary>
    public static bool IsOneFile(string modRoot)
    {
        try
        {
            var p = Path.Combine(modRoot, MetaFile);
            return File.Exists(p) && ReadJson(p).node is JsonObject o && o["FileVersion"] is JsonValue v && v.TryGetValue<int>(out var ver) && ver >= 4;
        }
        catch { return false; }
    }

    /// <param name="instead">0.2.21: option files as they were at some time (from a backup; null: not there), read in place of
    /// the ones on disk.</param>
    public ModOptions(string modRoot, IReadOnlyDictionary<string, byte[]?>? instead = null)
    {
        Root = modRoot;
        byte[]? Raw(string name) => instead != null && instead.TryGetValue(name, out var old) ? old
            : File.Exists(Path.Combine(modRoot, name)) ? File.ReadAllBytes(Path.Combine(modRoot, name)) : null;
        if (Raw(MetaFile) is { } meta)
        {
            var (mn, mbom) = ReadJson(meta);
            if (mn is JsonObject mo && mo["FileVersion"] is JsonValue fv && fv.TryGetValue<int>(out var ver) && ver >= 4)
            {
                OneFile = true; Files[MetaFile] = mo; _bom[MetaFile] = mbom;
                return;      // a default_mod.json or group file lying beside it is not part of the mod any more
            }
        }
        var names = new List<string>();
        names.Add(DefaultFile);
        names.AddRange(Directory.EnumerateFiles(modRoot, "group_*.json").Select(f => Path.GetFileName(f)!)
            .Concat(instead?.Keys.Where(k => k.StartsWith("group_", StringComparison.OrdinalIgnoreCase)) ?? Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        foreach (var n in names)
        {
            if (Raw(n) is not { } raw) continue;
            var (node, bom) = ReadJson(raw);
            if (node is JsonObject) { Files[n] = node; _bom[n] = bom; }
        }
    }

    static IEnumerable<Container> GroupContainers(string file, JsonObject group, string fallbackName)
    {
        string name = group["Name"]?.GetValue<string>() ?? fallbackName;
        foreach (var key in new[] { "Options", "Containers" })
            if (group[key] is JsonArray arr)
                for (int i = 0; i < arr.Count; i++)
                    if (arr[i] is JsonObject o) yield return new Container(file, $"{name}: {o["Name"]?.GetValue<string>() ?? $"#{i + 1}"}", o);
    }

    /// <summary>Every place that holds Files / Manipulations: the default option, each option of a group, each container of
    /// a combining group.</summary>
    public IEnumerable<Container> Containers()
    {
        foreach (var (file, root) in Files)
        {
            if (OneFile)
            {
                if (root["DefaultData"] is JsonObject dd) yield return new Container(file, "Default", dd);
                if (root["Groups"] is JsonArray groups)
                    for (int g = 0; g < groups.Count; g++)
                        if (groups[g] is JsonObject go)
                            foreach (var c in GroupContainers(file, go, $"Group {g + 1}")) yield return c;
                continue;
            }
            if (string.Equals(file, DefaultFile, StringComparison.OrdinalIgnoreCase)) { yield return new Container(file, "Default", (JsonObject)root); continue; }
            foreach (var c in GroupContainers(file, (JsonObject)root, file)) yield return c;
        }
    }

    /// <summary>The mod's option groups, in their order, whichever layout it's in.</summary>
    public List<JsonObject> Groups()
    {
        var res = new List<JsonObject>();
        foreach (var (file, root) in Files)
        {
            if (OneFile) { if (root["Groups"] is JsonArray ga) res.AddRange(ga.OfType<JsonObject>()); }
            else if (file.StartsWith("group_", StringComparison.OrdinalIgnoreCase) && root is JsonObject go) res.Add(go);
        }
        return res;
    }

    /// <summary>The mod's default option (always on with the mod) - where an edit goes when no option brings the file. Made
    /// when the mod has none (create), in the layout the mod is in.</summary>
    public Container? Default(bool create = true)
    {
        if (OneFile)
        {
            var root = (JsonObject)Files[MetaFile];
            if (root["DefaultData"] is not JsonObject dd)
            {
                if (!create) return null;
                root["DefaultData"] = dd = new JsonObject { ["Files"] = new JsonObject(), ["Manipulations"] = new JsonArray() };
            }
            return new Container(MetaFile, "Default", dd);
        }
        if (!Files.TryGetValue(DefaultFile, out var def))
        {
            if (!create) return null;
            Files[DefaultFile] = def = new JsonObject { ["Version"] = 0, ["Files"] = new JsonObject(), ["FileSwaps"] = new JsonObject(), ["Manipulations"] = new JsonArray() };
        }
        return new Container(DefaultFile, "Default", (JsonObject)def);
    }

    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>The option that puts this file (path inside the mod folder) into the game - where its EQP edit belongs.</summary>
    public Container? Providing(string relPath)
    {
        string want = Norm(relPath);
        foreach (var c in Containers())
            if (c.Node["Files"] is JsonObject files && files.Any(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s) && string.Equals(Norm(s), want, StringComparison.OrdinalIgnoreCase)))
                return c;
        return null;
    }

    static bool IsBodyEqp(JsonNode? n, int setId) =>
        n is JsonObject o && string.Equals(o["Type"]?.GetValue<string>(), "Eqp", StringComparison.OrdinalIgnoreCase)
        && o["Manipulation"] is JsonObject m && m["SetId"] is JsonValue sid && sid.TryGetValue<int>(out var id) && id == setId
        && string.Equals(m["Slot"]?.GetValue<string>(), "Body", StringComparison.OrdinalIgnoreCase);

    static bool IsSlotEqp(JsonNode? n, int setId, string slot) =>
        n is JsonObject o && string.Equals(o["Type"]?.GetValue<string>(), "Eqp", StringComparison.OrdinalIgnoreCase)
        && o["Manipulation"] is JsonObject m && m["SetId"] is JsonValue sid && sid.TryGetValue<int>(out var id) && id == setId
        && string.Equals(m["Slot"]?.GetValue<string>(), slot, StringComparison.OrdinalIgnoreCase);

    /// <summary>0.1.29: the head (hat) EQP value this mod sets for the set, if any (the providing option's first, else any option's).</summary>
    public ulong? HeadEqp(int setId, Container? prefer = null)
    {
        foreach (var c in (prefer != null ? new[] { prefer } : Array.Empty<Container>()).Concat(Containers()))
            if (c.Node["Manipulations"] is JsonArray arr)
                foreach (var n in arr)
                    if (IsSlotEqp(n, setId, "Head") && n!["Manipulation"]!["Entry"] is JsonValue e && e.TryGetValue<ulong>(out var v))
                        return v;
        return null;
    }

    /// <summary>Puts the head EQP edit for the set into the container (replacing one already there), as Penumbra writes it.</summary>
    public string SetHeadEqp(Container c, int setId, ulong headEntry)
    {
        if (c.Node["Manipulations"] is not JsonArray arr) c.Node["Manipulations"] = arr = new JsonArray();
        for (int i = arr.Count - 1; i >= 0; i--) if (IsSlotEqp(arr[i], setId, "Head")) arr.RemoveAt(i);
        arr.Add(new JsonObject
        {
            ["Type"] = "Eqp",
            ["Manipulation"] = new JsonObject { ["SetId"] = setId, ["Slot"] = "Head", ["Entry"] = headEntry & Eqp.HeadMask },
        });
        return c.File;
    }

    /// <summary>The body EQP value this mod sets for the set, if any (the providing option's first, else any option's).</summary>
    public ulong? BodyEqp(int setId, Container? prefer = null)
    {
        foreach (var c in (prefer != null ? new[] { prefer } : Array.Empty<Container>()).Concat(Containers()))
            if (c.Node["Manipulations"] is JsonArray arr)
                foreach (var n in arr)
                    if (IsBodyEqp(n, setId) && n!["Manipulation"]!["Entry"] is JsonValue e && e.TryGetValue<ulong>(out var v))
                        return v;
        return null;
    }

    /// <summary>Puts the body EQP edit for the set into the container (replacing one already there), as Penumbra writes it:
    /// {"Type": "Eqp", "Manipulation": {"SetId": 461, "Slot": "Body", "Entry": value}}. Returns its file.</summary>
    public string SetBodyEqp(Container c, int setId, ulong bodyEntry)
    {
        if (c.Node["Manipulations"] is not JsonArray arr) c.Node["Manipulations"] = arr = new JsonArray();
        for (int i = arr.Count - 1; i >= 0; i--) if (IsBodyEqp(arr[i], setId)) arr.RemoveAt(i);
        arr.Add(new JsonObject
        {
            ["Type"] = "Eqp",
            ["Manipulation"] = new JsonObject { ["SetId"] = setId, ["Slot"] = "Body", ["Entry"] = bodyEntry & Eqp.BodyMask },
        });
        return c.File;
    }

    /// <summary>Every option that puts this file into the game (a hair's EST edit and skeleton files go in each).</summary>
    public List<Container> AllProviding(string relPath)
    {
        string want = Norm(relPath);
        return Containers().Where(c => c.Node["Files"] is JsonObject files
            && files.Any(kv => kv.Value is JsonValue v && v.TryGetValue<string>(out var s) && string.Equals(Norm(s), want, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>Puts a file into the game from this option: Files[game path] = path inside the mod (as Penumbra writes it, with
    /// backslashes). Returns its option file.</summary>
    public string SetFile(Container c, string gamePath, string relPath)
    {
        if (c.Node["Files"] is not JsonObject files) c.Node["Files"] = files = new JsonObject();
        foreach (var k in files.Select(kv => kv.Key).Where(k => string.Equals(Norm(k), Norm(gamePath), StringComparison.OrdinalIgnoreCase)).ToList()) files.Remove(k);
        files[gamePath] = relPath.Replace('/', '\\');
        return c.File;
    }

    /// <summary>Puts the hair's EST edit (race, hairstyle -> skeleton) into this option, replacing one already there.</summary>
    public string SetHairEst(Container c, string race, int set, int skel)
    {
        if (c.Node["Manipulations"] is not JsonArray arr) c.Node["Manipulations"] = arr = new JsonArray();
        for (int i = arr.Count - 1; i >= 0; i--) if (Est.IsHairEst(arr[i], race, set)) arr.RemoveAt(i);
        arr.Add(Est.Manipulation(race, set, skel));
        return c.File;
    }

    /// <summary>The file (inside the mod) an option of this mod puts at a game path, if any.</summary>
    public string? FileFor(string gamePath)
    {
        foreach (var c in Containers())
            if (c.Node["Files"] is JsonObject files)
                foreach (var kv in files)
                    if (string.Equals(Norm(kv.Key), Norm(gamePath), StringComparison.OrdinalIgnoreCase) && kv.Value is JsonValue v && v.TryGetValue<string>(out var r) && r.Length > 0)
                        return Norm(r);
        return null;
    }

    /// <summary>The skeleton number this mod's EST edits give the hairstyle, if any.</summary>
    public int? HairEst(string race, int set)
    {
        foreach (var c in Containers())
            if (c.Node["Manipulations"] is JsonArray arr)
                foreach (var n in arr)
                    if (Est.IsHairEst(n, race, set) && n!["Manipulation"]!["Entry"] is JsonValue e && e.TryGetValue<int>(out var v)) return v;
        return null;
    }

    static int PriorityOf(JsonObject g) => g["Priority"] is JsonValue v && v.TryGetValue<int>(out var x) ? x : 0;
    static string NameOf(JsonObject o) => o["Name"] is JsonValue v && v.TryGetValue<string>(out var x) ? x : "";

    /// <summary>0.2.4: Tailor's own pick-one group in this mod (made if it isn't here: its first option `first`, empty) and
    /// its option `option` (made, or emptied if it's there). The group sits above the mod's other groups, so its files win
    /// while one of its options is on. Returns the option.</summary>
    public Container TailorOption(string group, string first, string option, string description = "")
    {
        JsonObject NewOption(string name, string desc) => OneFile
            ? new JsonObject { ["Id"] = Guid.NewGuid().ToString(), ["Name"] = name, ["Files"] = new JsonObject(), ["Manipulations"] = new JsonArray() }
            : new JsonObject { ["Name"] = name, ["Description"] = desc, ["Files"] = new JsonObject(), ["FileSwaps"] = new JsonObject(), ["Manipulations"] = new JsonArray() };
        JsonObject? g = null; string file = "";
        int top = 0;
        if (OneFile)
        {
            var root = (JsonObject)Files[MetaFile];
            if (root["Groups"] is not JsonArray groups) root["Groups"] = groups = new JsonArray();
            foreach (var n in groups)
                if (n is JsonObject go) { if (NameOf(go) == group) g = go; else top = Math.Max(top, PriorityOf(go)); }
            if (g == null)
            {
                g = new JsonObject { ["Type"] = "Single", ["Id"] = Guid.NewGuid().ToString(), ["Name"] = group, ["Options"] = new JsonArray { NewOption(first, "") } };
                groups.Add(g);
            }
            file = MetaFile;
        }
        else
        {
            foreach (var (f, n) in Files)
                if (f.StartsWith("group_", StringComparison.OrdinalIgnoreCase) && n is JsonObject go)
                { if (NameOf(go) == group) { g = go; file = f; } else top = Math.Max(top, PriorityOf(go)); }
            if (g == null)
            {
                int idx = Files.Keys.Count(f => f.StartsWith("group_", StringComparison.OrdinalIgnoreCase)) + 1;
                var bad = Path.GetInvalidFileNameChars();
                var fname = new string(group.ToLowerInvariant().Select(ch => bad.Contains(ch) ? '_' : ch).ToArray());
                file = $"group_{idx:D3}_{fname}.json";
                g = new JsonObject { ["Version"] = 0, ["Name"] = group, ["Description"] = description, ["Priority"] = 0, ["Type"] = "Single", ["DefaultSettings"] = 0,
                                     ["Options"] = new JsonArray { NewOption(first, "") } };
                Files[file] = g;
            }
        }
        // above every other group of the mod (the one-file layout leaves a priority of 0 out)
        if (PriorityOf(g) <= top || g["Priority"] == null) g["Priority"] = top + 1;
        var arr = g["Options"] as JsonArray ?? (JsonArray)(g["Options"] = new JsonArray());
        var o = arr.OfType<JsonObject>().FirstOrDefault(x => NameOf(x) == option);
        if (o == null) { o = NewOption(option, description); arr.Add(o); }
        else o["Files"] = new JsonObject();
        return new Container(file, $"{group}: {option}", o);
    }

    /// <summary>0.2.74: the "Show parts" switches - a multi group, one option per part (all on by default), each turning its
    /// part's attribute on; the default option turns them off, so an unticked part is hidden. The group's other ticks (another
    /// piece of the same mod, 0.2.75) stay. 0.4.2: every tick stays where it is (the places are what other collections remember), and
    /// what's over the most Penumbra takes in one group goes in the next one.
    /// Returns the files changed.</summary>
    public HashSet<string> SetPartSwitches(IReadOnlyList<(string attr, string label)> parts, IEnumerable<string> oldAttrs)
    {
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var drop = new HashSet<string>(oldAttrs.Concat(parts.Select(p => p.attr)), StringComparer.Ordinal); var label = new Dictionary<string, string>(); foreach (var p in parts) label.TryAdd(p.attr, p.label);
        static string AttrOf(JsonNode? n) => n is JsonObject o && o["Type"] is JsonValue t && t.TryGetValue<string>(out var type) && type.Equals("Atr", StringComparison.OrdinalIgnoreCase) && (o["Manipulation"] as JsonObject)?["Attribute"] is JsonValue v && v.TryGetValue<string>(out var a) ? a : "";
        JsonObject Atr(string attr, bool on) => new() { ["Type"] = "Atr", ["Manipulation"] = new JsonObject { ["Attribute"] = attr, ["Entry"] = on } };
        // the default: every switched part off (the group's options turn them on)
        var def = Default()!;
        if (def.Node["Manipulations"] is not JsonArray dm) def.Node["Manipulations"] = dm = new JsonArray();
        for (int i = dm.Count - 1; i >= 0; i--) if (drop.Contains(AttrOf(dm[i]))) dm.RemoveAt(i);
        foreach (var attr in label.Keys) dm.Add((JsonNode)Atr(attr, false));
        changed.Add(def.File);
        JsonObject Opt(string attr, string name) => OneFile
            ? new JsonObject { ["Id"] = Guid.NewGuid().ToString(), ["Name"] = name, ["Priority"] = 0, ["Files"] = new JsonObject(), ["Manipulations"] = new JsonArray { Atr(attr, true) } }
            : new JsonObject { ["Name"] = name, ["Description"] = "", ["Priority"] = 0, ["Files"] = new JsonObject(), ["FileSwaps"] = new JsonObject(), ["Manipulations"] = new JsonArray { Atr(attr, true) } };
        static List<string> AttrsOf(JsonObject o) => (o["Manipulations"] as JsonArray)?.Select(AttrOf).ToList() ?? new();

        // the groups there are, each with its ticks: ours that are still wanted stay in their place, the others go
        var lists = new SortedDictionary<int, (string file, JsonObject group, List<JsonObject> ticks)>(); var placed = new HashSet<string>();
        IEnumerable<(string file, JsonObject go)> all = OneFile ? ((Files[MetaFile] as JsonObject)?["Groups"] as JsonArray)?.OfType<JsonObject>().Select(g => (MetaFile, g)) ?? Enumerable.Empty<(string, JsonObject)>()
                                                               : Files.Where(kv => kv.Key.StartsWith("group_", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonObject).Select(kv => (kv.Key, (JsonObject)kv.Value));
        foreach (var (file, go) in all.ToList())
        {
            if (PartSwitches.IsGroup(NameOf(go)) is not (> 0 and var n) || lists.ContainsKey(n)) continue; var ticks = new List<JsonObject>();
            foreach (var o in (go["Options"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                var c = (JsonObject)o.DeepClone(); if (c["Manipulations"] is not JsonArray { Count: > 0 } ms) continue; string name = NameOf(c); bool alone = AttrsOf(c).All(drop.Contains);
                // (a tick for this file's piece alone takes its new name; one shared with other sizes is another tick then)
                for (int i = ms.Count - 1; i >= 0; i--) if (AttrOf(ms[i]) is var a && drop.Contains(a)) { if (label.TryGetValue(a, out var now) && (now == name || alone && ms.Count == 1) && placed.Add(a)) c["Name"] = now; else ms.RemoveAt(i); }
                if (ms.Count > 0) ticks.Add(c);
            }
            lists[n] = (file, go, ticks);
        }
        // 0.4.1: one tick can be for a piercing in every size of an outfit (each size's file has a mark of its own)
        var over = new List<JsonObject>(); foreach (var l in lists.Values) if (l.ticks.Count > PartSwitches.Most) { over.AddRange(l.ticks.Skip(PartSwitches.Most)); l.ticks.RemoveRange(PartSwitches.Most, l.ticks.Count - PartSwitches.Most); }
        foreach (var (attr, name) in label)
        {
            if (placed.Contains(attr)) continue;
            if (Jewels.IsMark(attr) && lists.Values.SelectMany(l => l.ticks).Concat(over).FirstOrDefault(o => NameOf(o) == name && AttrsOf(o) is var on && on.All(Jewels.IsMark) && !on.Any(a => Jewels.SameTag(a, attr))) is { } same) ((JsonArray)same["Manipulations"]!).Add((JsonNode)Atr(attr, true));
            else over.Add(Opt(attr, name));
        }
        for (int n = 1; over.Count > 0; n++)
        {
            if (!lists.TryGetValue(n, out var l)) lists[n] = l = ("", new JsonObject(), new());
            int room = Math.Min(over.Count, PartSwitches.Most - l.ticks.Count); if (room <= 0) continue; l.ticks.AddRange(over.Take(room)); over.RemoveRange(0, room);
        }

        const string desc = "Made by Tailor: untick a part to hide it."; var root = Files.GetValueOrDefault(MetaFile) as JsonObject;
        foreach (var (n, l) in lists)
        {
            string name = PartSwitches.GroupAt(n); var opts = new JsonArray(); foreach (var o in l.ticks) opts.Add((JsonNode)o); long on = (1L << l.ticks.Count) - 1;
            if (OneFile)
            {
                changed.Add(MetaFile); if (root!["Groups"] is not JsonArray groups) root["Groups"] = groups = new JsonArray();
                if (l.ticks.Count == 0) { groups.Remove(l.group); continue; }
                if (l.file.Length > 0) { l.group["Options"] = opts; l.group["DefaultSettings"] = on; }
                else groups.Add((JsonNode)new JsonObject { ["Type"] = "Multi", ["Id"] = Guid.NewGuid().ToString(), ["Name"] = name, ["Description"] = desc, ["DefaultSettings"] = on, ["Options"] = opts });
                continue;
            }
            string file = l.file;
            for (int i = Files.Keys.Count(f => f.StartsWith("group_", StringComparison.OrdinalIgnoreCase)) + 1; file.Length == 0; i++) if ($"group_{i:D3}_{name.ToLowerInvariant()}.json" is var f && !Files.Keys.Any(k => k.StartsWith($"group_{i:D3}_", StringComparison.OrdinalIgnoreCase))) file = f;
            if (l.file.Length > 0) { l.group["Options"] = opts; l.group["DefaultSettings"] = on; }
            else Files[file] = new JsonObject { ["Version"] = 0, ["Name"] = name, ["Description"] = desc, ["Priority"] = 0, ["Type"] = "Multi", ["DefaultSettings"] = on, ["Options"] = opts };
            changed.Add(file);
        }
        if (OneFile) changed.Add(MetaFile);
        return changed;
    }

    public byte[] Bytes(string file)
    {
        // meta.json carries the mod's name and description: keep them readable (♥, é ...) the way Penumbra writes them
        var jo = new JsonSerializerOptions { WriteIndented = true };
        if (OneFile) jo.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        var text = Files[file].ToJsonString(jo);
        var body = Encoding.UTF8.GetBytes(text);
        return _bom.GetValueOrDefault(file) ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray() : body;
    }
}

/// <summary>0.2.0: switches that builds before 0.2.0 saved where a current Penumbra no longer looks. On a one-file mod they
/// wrote a default_mod.json of their own (nothing in it but EQP / EST edits); this finds those and moves the edits into the
/// mod's meta.json, where they finally count. The stray file is left alone - Penumbra ignores it.</summary>
public static class StraySwitches
{
    /// <summary>The edits waiting in a mod's stray default_mod.json: only if the mod is one-file, the file is one of Tailor's
    /// (no files, no swaps, only EQP / EST edits) and meta.json has no edit of its own for the same switch. 0.2.12: one it
    /// has, even with other values, is newer than the stray file (made before 0.2.0) and wins - before, a different value
    /// counted as waiting, and "Put them right" put the old one back (a top's Show necklace / Show bracelet, set in
    /// Penumbra, turned off again).</summary>
    public static List<JsonObject> Waiting(string modRoot)
    {
        var res = new List<JsonObject>();
        try
        {
            var stray = Path.Combine(modRoot, ModOptions.DefaultFile);
            if (!File.Exists(stray) || !ModOptions.IsOneFile(modRoot)) return res;
            var raw = File.ReadAllBytes(stray);
            int skip = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF ? 3 : 0;
            if (JsonNode.Parse(Encoding.UTF8.GetString(raw, skip, raw.Length - skip)) is not JsonObject o) return res;
            if (o["Files"] is JsonObject f && f.Count > 0) return res;
            if (o["FileSwaps"] is JsonObject fs && fs.Count > 0) return res;
            if (o["Manipulations"] is not JsonArray arr || arr.Count == 0) return res;
            var mine = new List<JsonObject>();
            foreach (var n in arr)
            {
                if (n is not JsonObject mo || mo["Manipulation"] is not JsonObject) return new List<JsonObject>();
                string type = mo["Type"]?.GetValue<string>() ?? "";
                if (type != "Eqp" && type != "Est") return new List<JsonObject>();      // not one of Tailor's files
                mine.Add(mo);
            }
            var opts = new ModOptions(modRoot);
            var have = opts.Containers().SelectMany(c => c.Node["Manipulations"] is JsonArray a ? a.OfType<JsonObject>() : Enumerable.Empty<JsonObject>())
                           .Select(Key).ToHashSet();
            foreach (var mo in mine) if (!have.Contains(Key(mo))) res.Add(mo);
        }
        catch { res.Clear(); }
        return res;
    }

    /// <summary>Which switch an edit is for (type, set, slot / race and gender), whatever its values.</summary>
    static string Key(JsonObject x) => $"{x["Type"]}|{x["Manipulation"]?["SetId"]}|{x["Manipulation"]?["Slot"]}|{x["Manipulation"]?["Race"]}|{x["Manipulation"]?["Gender"]}";

    /// <summary>meta.json with the waiting edits moved in - (new bytes, current bytes) - or null when nothing waits. An EQP
    /// edit goes to the option that brings a model of that set (as 0.2.0 saves it), else to the default option. Only
    /// switches the mod has no edit for wait (see Waiting), so nothing of the mod's own is replaced.</summary>
    public static (byte[] now, byte[] before)? Fix(string modRoot)
    {
        var waiting = Waiting(modRoot);
        if (waiting.Count == 0) return null;
        var opts = new ModOptions(modRoot);
        foreach (var mo in waiting)
        {
            var man = (JsonObject)mo["Manipulation"]!;
            string type = mo["Type"]!.GetValue<string>();
            ModOptions.Container? c = null;
            if (man["SetId"] is JsonValue sv && sv.TryGetValue<int>(out var set))
            {
                string needle = type == "Eqp" ? $"/e{set:D4}/model/" : $"/h{set:D4}/model/";
                c = opts.Containers().FirstOrDefault(x => x.Node["Files"] is JsonObject files && files.Any(kv => kv.Key.Replace('\\', '/').Contains(needle, StringComparison.OrdinalIgnoreCase)));
            }
            c ??= opts.Default()!;
            if (c.Node["Manipulations"] is not JsonArray arr) c.Node["Manipulations"] = arr = new JsonArray();
            arr.Add(mo.DeepClone());
        }
        var path = Path.Combine(modRoot, ModOptions.MetaFile);
        return (opts.Bytes(ModOptions.MetaFile), File.ReadAllBytes(path));
    }
}

/// <summary>Breast physics for a worn top: what the game does with it, and the fix.</summary>
public static class BreastPhysics
{
    public sealed record State(int SetId, ulong Vanilla, ulong? ModValue, string Option)
    {
        /// <summary>The body switches as this mod leaves them (its own edit, else the game's).</summary>
        public ulong Body => ModValue ?? (Vanilla & Eqp.BodyMask);
        public bool Off => (Body & Eqp.BodyDisableBreastPhysics) != 0;
    }

    /// <summary>For a top (by its game paths) from a mod folder; null if it isn't a top or can't be read.</summary>
    public static State? Read(byte[] eqpFile, string modRoot, string relPath, IEnumerable<string> gamePaths)
    {
        int set = Eqp.TopSetId(gamePaths);
        if (set < 0) return null;
        var opts = new ModOptions(modRoot);
        var c = opts.Providing(relPath);
        return new State(set, Eqp.Entry(eqpFile, set), opts.BodyEqp(set, c), c?.Name ?? "Default");
    }

    /// <summary>The mod's option file with breast physics turned on for the top (the rest of the game's switches kept):
    /// (file name, new bytes, current bytes). Null if it's already on.</summary>
    public static (string file, byte[] now, byte[] before)? TurnOn(byte[] eqpFile, string modRoot, string relPath, IEnumerable<string> gamePaths)
        => Set(eqpFile, modRoot, relPath, gamePaths, true);

    /// <summary>Turned on or off (0.1.15: off = the top keeps its size but never bounces - "removing jiggle might be
    /// needed"). Null if it already is.</summary>
    public static (string file, byte[] now, byte[] before)? Set(byte[] eqpFile, string modRoot, string relPath, IEnumerable<string> gamePaths, bool on)
    {
        int set = Eqp.TopSetId(gamePaths);
        if (set < 0) return null;
        var opts = new ModOptions(modRoot);
        // the option that brings the piece; else the mod's default option (made if it has none)
        var c = opts.Providing(relPath) ?? opts.Default()!;
        ulong body = opts.BodyEqp(set, c) ?? (Eqp.Entry(eqpFile, set) & Eqp.BodyMask);
        bool isOff = (body & Eqp.BodyDisableBreastPhysics) != 0;
        if (isOff != on) return null;
        var file = opts.SetBodyEqp(c, set, on ? body & ~Eqp.BodyDisableBreastPhysics : body | Eqp.BodyDisableBreastPhysics);
        var path = Path.Combine(modRoot, file);
        return (file, opts.Bytes(file), File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>());
    }
}

/// <summary>0.1.29: a hat's switches in the game's equipment table (EQP) - whether it hides the top of the hair or all of it,
/// whether it shows on Viera and Hrothgar, which ears stay. Changed with an EQP edit in the hat's mod, like breast physics.</summary>
public static class HatSwitches
{
    public sealed record State(int SetId, ulong Vanilla, ulong? ModValue, string Option)
    {
        /// <summary>The head switches as this mod leaves them (its own edit, else the game's).</summary>
        public ulong Head => ModValue ?? (Vanilla & Eqp.HeadMask);
        public bool Has(ulong flag) => (Head & flag) != 0;
    }

    /// <summary>For a hat (by its game paths) from a mod folder; null if it isn't a hat.</summary>
    public static State? Read(byte[] eqpFile, string modRoot, string relPath, IEnumerable<string> gamePaths)
    {
        int set = Eqp.HatSetId(gamePaths);
        if (set < 0) return null;
        var opts = new ModOptions(modRoot);
        var c = opts.Providing(relPath);
        return new State(set, Eqp.Entry(eqpFile, set), opts.HeadEqp(set, c), c?.Name ?? "Default");
    }

    /// <summary>The mod's option file with the switch turned on or off for the hat (every other switch kept):
    /// (file name, new bytes, current bytes). Null if it already is.</summary>
    public static (string file, byte[] now, byte[] before)? Set(byte[] eqpFile, string modRoot, string relPath, IEnumerable<string> gamePaths, ulong flag, bool on)
    {
        int set = Eqp.HatSetId(gamePaths);
        if (set < 0) return null;
        var opts = new ModOptions(modRoot);
        var c = opts.Providing(relPath) ?? opts.Default()!;
        ulong head = opts.HeadEqp(set, c) ?? (Eqp.Entry(eqpFile, set) & Eqp.HeadMask);
        if (((head & flag) != 0) == on) return null;
        var file = opts.SetHeadEqp(c, set, on ? head | flag : head & ~flag);
        var path = Path.Combine(modRoot, file);
        return (file, opts.Bytes(file), File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>());
    }
}

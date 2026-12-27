// Tailor - a refit to ANOTHER BODY saved as a mod of its own (0.2.75: a refit within one body type
// - Neolithe M to L - overwrites the mod, with a backup; between body types - Neolithe to Bibo+ - makes a new mod). The new
// mod is the whole base mod - its other pieces, colours and options, set the way you have them - with the refitted model in
// place of every size of that piece. The base mod isn't touched. A second piece of the same outfit (the legs after the top)
// refitted to the same body goes into the new mod already made.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class RefitMod
{
    /// <summary>Where a size mod keeps its refitted models - what marks a mod as one.</summary>
    public const string Folder = "tailor refit";

    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    const string BodyFile = Folder + "/body.txt";
    /// <summary>The body a mod Tailor made by refitting is for; "" for any other mod.</summary>
    public static string BodyOf(string modRoot)
    {
        try { var f = Path.Combine(modRoot, BodyFile); return File.Exists(f) ? File.ReadAllText(f).Trim() : ""; } catch { return ""; }
    }

    static readonly Regex KnownBody = new(@"(?<![\p{L}\p{N}])(w25|q25|bibo|yab|rue|ruexb|lavabod|larue|neolithe|tre|rox|rosaline)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);
    /// <summary>The body type a shape belongs to: the body its option names (W25 and Q25 share one pack), else its pack's.
    /// Every pack of one body (Neolithe MAIN, EXTRA, YAS) is the same type.</summary>
    public static string BodyType(string pack, SizeOption o)
    {
        foreach (var t in new[] { o.Name, o.Section, o.Group, pack })
            if (KnownBody.Match(t) is { Success: true } m) return m.Value.ToLowerInvariant();
        return PackName(pack).ToLowerInvariant();
    }

    /// <summary>The shape or its pack names a body Tailor knows (Bibo+, W25, TBSE...).</summary>
    public static bool IsKnownBody(string pack, SizeOption o) => new[] { o.Name, o.Section, o.Group, pack }.Any(KnownBody.IsMatch) || Tbse.IsMatch(SizeOptions.Short(pack));

    /// <summary>0.2.77: what the lists call the body a shape belongs to: "Bibo+", "Neolithe", "TBSE-X", "Q25".</summary>
    public static string BodyName(string pack, SizeOption o)
    {
        foreach (var t in new[] { o.Name, o.Section, o.Group, pack })
            if (KnownBody.Match(t) is { Success: true } m)
                return m.Value.ToLowerInvariant() switch
                {
                    "w25" => "W25", "q25" => "Q25", "bibo" => "Bibo+", "yab" => "YAB", "rue" => "Rue+", "ruexb" => "RueXB", "lavabod" => "LavaBod",
                    "tre" => "TRE", var x => char.ToUpperInvariant(x[0]) + x[1..],
                };
        return PackName(pack);
    }

    public sealed class Plan
    {
        public string ModelRel = "";
        public readonly Dictionary<string, byte[]> Write = new(StringComparer.OrdinalIgnoreCase);   // path in the new mod -> bytes
        public readonly HashSet<string> Copy = new(StringComparer.OrdinalIgnoreCase);                // paths the base mod's options use, copied as they are
        public readonly List<string> Gone = new();      // option files with nothing left in them (older layout)
        public readonly List<string> Notes = new();
    }

    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <param name="name">The new mod's name; null: the mod stays the one it is (a second piece going into a size mod).</param>
    /// <param name="extra">Files of pieces added to this one (game path -> bytes).</param>
    /// <param name="choices">The base mod's picked options (group -> options): the new mod starts out set the same.</param>
    public static Plan Make(string baseRoot, string modelRel, IReadOnlyList<string> gamePaths, byte[] model, string? name, string note,
                            IReadOnlyDictionary<string, List<string>>? choices, string body = "", IReadOnlyDictionary<string, byte[]>? extra = null)
    {
        var plan = new Plan();
        var opts = new ModOptions(baseRoot);
        string want = Norm(modelRel);
        // every game path this model goes to (other races, other items that share it)
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var gp in gamePaths) paths[Norm(gp)] = Norm(gp);
        foreach (var c in opts.AllProviding(modelRel))
            foreach (var kv in (JsonObject)c.Node["Files"]!)
                if (string.Equals(Norm(Str(kv.Value)), want, StringComparison.OrdinalIgnoreCase)) paths[Norm(kv.Key)] = Norm(kv.Key);
        if (paths.Count == 0) throw new IOException("the piece has no game path");
        // the other sizes (and any other version) of this piece come out of every option
        var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var touched = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        foreach (var c in opts.Containers().ToList())
            if (c.Node["Files"] is JsonObject fo)
                foreach (var k in fo.Select(kv => kv.Key).Where(k => paths.ContainsKey(Norm(k))).ToList())
                {
                    var rel = Norm(Str(fo[k]));
                    if (rel.Length > 0 && !string.Equals(rel, want, StringComparison.OrdinalIgnoreCase)) others.Add(rel);
                    fo.Remove(k); touched.Add(c.Node);
                }
        string file = Path.GetFileName(paths.Keys.OrderBy(p => p, StringComparer.Ordinal).First());
        plan.ModelRel = $"{Folder}/{file}";
        // another piece's refit already under that name (the same file name in two sets can't happen, but never overwrite one)
        for (int n = 2; opts.Containers().Any(c => c.Node["Files"] is JsonObject f && f.Any(kv => string.Equals(Norm(Str(kv.Value)), plan.ModelRel, StringComparison.OrdinalIgnoreCase))); n++)
            plan.ModelRel = $"{Folder}/{n}/{file}";
        var def = opts.Default()!;
        foreach (var gp in paths.Keys) opts.SetFile(def, gp, plan.ModelRel);
        plan.Write[plan.ModelRel] = model;
        if (name != null) plan.Write[BodyFile] = Encoding.UTF8.GetBytes(body);
        if (extra != null)
            foreach (var (gp, b) in extra) { string rel = $"{AccessoryMerge.Folder}/{gp}"; plan.Write[rel] = b; opts.SetFile(def, gp, rel); }
        if (others.Count > 0) plan.Notes.Add($"{others.Count} other version{(others.Count == 1 ? "" : "s")} of this piece (its other sizes) left out.");

        // a size group with nothing left to pick goes; every other group starts the way it's set now
        bool Empty(JsonObject o) => (o["Files"] as JsonObject)?.Count is null or 0 && (o["FileSwaps"] as JsonObject)?.Count is null or 0 && (o["Manipulations"] as JsonArray)?.Count is null or 0;
        bool Spent(JsonObject g)
        {
            if (Str(g["Type"]) is not ("Single" or "Multi") || g["Options"] is not JsonArray a) return false;
            var os = a.OfType<JsonObject>().ToList();
            return os.Any(touched.Contains) && os.All(Empty);
        }
        bool PointedAt(JsonObject g, string all)
        {
            // other groups can depend on this one or an option of it (Condition, ParentSetting): then it stays
            foreach (var id in new[] { Str(g["Id"]) }.Concat((g["Options"] as JsonArray)?.OfType<JsonObject>().Select(o => Str(o["Id"])) ?? Array.Empty<string>()))
                if (id.Length > 0 && Regex.Matches(all, Regex.Escape(id), RegexOptions.IgnoreCase).Count > 1) return true;
            return false;
        }
        void Set(JsonObject g)
        {
            if (choices == null || g["Options"] is not JsonArray a) return;
            string gn = Str(g["Name"]);
            if (!choices.TryGetValue(gn, out var picked)) return;
            var names = a.Select(o => Str(o?["Name"])).ToList();
            if (Str(g["Type"]) == "Single")
            {
                int i = picked.Count > 0 ? names.IndexOf(picked[0]) : -1;
                if (i >= 0) g["DefaultSettings"] = i;
                return;
            }
            ulong bits = 0;
            for (int i = 0; i < names.Count && i < 64; i++) if (picked.Contains(names[i])) bits |= 1UL << i;
            g["DefaultSettings"] = bits;
        }
        JsonObject meta;
        if (opts.OneFile)
        {
            meta = (JsonObject)opts.Files[ModOptions.MetaFile];
            if (meta["Groups"] is JsonArray gs)
            {
                string all = meta.ToJsonString();
                for (int i = gs.Count - 1; i >= 0; i--)
                    if (gs[i] is JsonObject g) { if (Spent(g) && !PointedAt(g, all)) gs.RemoveAt(i); else Set(g); }
            }
        }
        else
        {
            foreach (var f in opts.Files.Keys.Where(f => f.StartsWith("group_", StringComparison.OrdinalIgnoreCase)).ToList())
                if (opts.Files[f] is JsonObject g) { if (Spent(g)) { opts.Files.Remove(f); plan.Gone.Add(f); } else Set(g); }
            meta = MetaOf(baseRoot);
        }
        if (name != null)
        {
            NewName(meta, opts.OneFile, name, note);
        }
        foreach (var f in opts.Files.Keys) plan.Write[f] = opts.Bytes(f);
        if (!opts.OneFile && name != null)
            plan.Write[ModOptions.MetaFile] = MetaBytes(meta);
        // the files the options still use
        string rootFull = Path.GetFullPath(baseRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        foreach (var c in opts.Containers())
            if (c.Node["Files"] is JsonObject fo)
                foreach (var kv in fo)
                {
                    var rel = Norm(Str(kv.Value));
                    if (rel.Length == 0 || plan.Write.ContainsKey(rel) || plan.Copy.Contains(rel)) continue;
                    var full = Path.GetFullPath(Path.Combine(baseRoot, rel));
                    if (full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) plan.Copy.Add(rel);
                }
        return plan;
    }

    static JsonObject MetaOf(string root)
    {
        var mp = Path.Combine(root, ModOptions.MetaFile);
        var raw = File.Exists(mp) ? File.ReadAllText(mp) : "";      // ReadAllText drops a byte order mark
        return (raw.Length > 0 ? JsonNode.Parse(raw) as JsonObject : null) ?? new JsonObject { ["FileVersion"] = 3 };
    }
    static byte[] MetaBytes(JsonObject meta) => Encoding.UTF8.GetBytes(meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    /// <summary>A new mod's own name, and what it was made from in its description.</summary>
    static void NewName(JsonObject meta, bool oneFile, string name, string note)
    {
        meta["Name"] = name;
        if (oneFile || meta["Identifier"] != null) meta["Identifier"] = Guid.NewGuid().ToString();
        if (oneFile || meta["LastWrite"] != null) meta["LastWrite"] = DateTime.UtcNow.ToString("o");
        string d = Str(meta["Description"]);
        meta["Description"] = d.Length > 0 ? note + "\r\n\r\n" + d : note;
    }
    /// <summary>0.3.1: writes the meta.json of a copy of a whole mod: its new name, all else as it was.</summary>
    /// <param name="instead">Option files already changed (the one-file layout keeps its options in meta.json).</param>
    public static void Rename(string baseRoot, string newRoot, IReadOnlyDictionary<string, byte[]?> instead, string name, string note)
    {
        var opts = new ModOptions(baseRoot, instead); var meta = opts.OneFile ? (JsonObject)opts.Files[ModOptions.MetaFile] : MetaOf(baseRoot);
        NewName(meta, opts.OneFile, name, note);
        File.WriteAllBytes(Path.Combine(newRoot, ModOptions.MetaFile), opts.OneFile ? opts.Bytes(ModOptions.MetaFile) : MetaBytes(meta));
    }

    /// <summary>Writes a plan as a new mod folder. If anything goes wrong the half-made folder is taken away again.</summary>
    public static void WriteNew(Plan plan, string baseRoot, string newRoot) =>
        BackupStore.NewFolder(newRoot, folder =>
        {
            foreach (var rel in plan.Copy)
            {
                var to = BackupStore.Within(folder, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(Path.Combine(baseRoot, rel), to);
            }
            foreach (var (rel, b) in plan.Write)
            {
                var to = BackupStore.Within(folder, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.WriteAllBytes(to, b);
            }
        });

    /// <summary>0.2.95: the piece's on/off switches, put into the plan's own option files: the old names off, the new ones on. They
    /// were written into the mod after the plan was, so a failure between the two left a mod with half of its switches - and saving
    /// into a mod made before, that second write wasn't in the backup.</summary>
    public static void SetSwitches(Plan plan, string baseRoot, string? oldTag, string newTag, IReadOnlyList<(string attr, string name)> switches)
    {
        void Set(string tag, IReadOnlyList<(string attr, string name)> p)
        {
            var now = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in plan.Gone) now[g] = null;
            foreach (var (f, b) in plan.Write) if (f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !f.Contains('/')) now[f] = b;
            foreach (var (f, b) in PartSwitches.Files(baseRoot, tag, p, now)) plan.Write[f] = b;
        }
        if (oldTag != null && (oldTag != newTag || switches.Count == 0)) Set(oldTag, Array.Empty<(string, string)>());
        if (switches.Count > 0) Set(newTag, switches);
    }

    static readonly Regex Dressed = new(@"\b(sfw|underwear|undies|bra)\b", RegexOptions.IgnoreCase);
    /// <summary>0.2.75: the same shape with bare skin, for working the refit out on. A women's body in underwear has no skin
    /// under it, so cloth there had nothing to follow and nothing to stay outside of (Neolithe to Bibo+ "SFW Undies": 500
    /// points of a skirt went into the hips; on the bare body none). Men's packs stay as picked (their bare legs change the
    /// front's shape, and they were tuned on the SFW ones). The shape itself when there's no twin.</summary>
    public static SizeOption Bare(SizeOption o, string pack, string gamePath, IReadOnlyList<SizeOption> all)
    {
        var race = Regex.Match(gamePath, @"c(\d\d)\d\d");
        if (!race.Success || int.Parse(race.Groups[1].Value) % 2 != 0 || !Dressed.IsMatch(o.Name)) return o;
        string shape = ShapeName(pack, o);
        return all.FirstOrDefault(x => x.Mod == o.Mod && !Dressed.IsMatch(x.Name) && !x.Name.Contains("ivcs", StringComparison.OrdinalIgnoreCase)
                                       && ShapeName(pack, x) == shape && BodyType(pack, x) == BodyType(pack, o)) ?? o;
    }

    static readonly Regex Brackets = new(@"\s*[\[\(\{][^\]\)\}]*[\]\)\}]\s*");
    static readonly Regex Tbse = new(@"^(?:the\s+body\s+se|tbse)(?:\s*-\s*([a-z]))?(?![\p{L}\p{N}])", RegexOptions.IgnoreCase);
    static string PackName(string pack)
    {
        // "The Body SE", "The Body SE-X IVCS2 V1_1_1": TBSE and TBSE-X, whatever the version
        if (Tbse.Match(SizeOptions.Short(pack)) is { Success: true } t) return "TBSE" + (t.Groups[1].Success ? "-" + t.Groups[1].Value.ToUpperInvariant() : "");
        string p = Brackets.Replace(SizeOptions.Short(pack), " ").Trim();
        p = Regex.Replace(p, @"\s+YAS$", "", RegexOptions.IgnoreCase);
        return p.Length == 0 ? SizeOptions.Short(pack) : p;
    }

    /// <summary>The short name of a shape for a mod's name: "Bibo+ L", "Neolithe Almond M", "Q25".</summary>
    public static string ShapeName(string pack, SizeOption o)
    {
        string p = PackName(pack);
        if (new[] { o.Name, o.Section, o.Group }.Select(t => KnownBody.Match(t)).FirstOrDefault(m => m.Success) is { } own) p = own.Value;
        string text = Regex.Replace(o.Section + " " + o.Name, @"\b(x|extra)[\s-]*(large|small)\b", m => char.ToLowerInvariant(m.Groups[2].Value[0]) == 'l' ? "XL" : "XS", RegexOptions.IgnoreCase);
        string size = ""; var rest = new List<string>();
        foreach (Match m in Regex.Matches(text, @"[\p{L}\p{N}]+"))
        {
            string w = m.Value, l = w.ToLowerInvariant();
            string s = l switch { "xs" => "XS", "s" or "small" => "S", "m" or "medium" => "M", "l" or "large" => "L", "xl" => "XL", _ => "" };
            if (s.Length > 0) { size = s; continue; }
            if (SizeOptions.IsPlain(l) || rest.Contains(w, StringComparer.OrdinalIgnoreCase) || p.Contains(w, StringComparison.OrdinalIgnoreCase)) continue;
            rest.Add(w);
        }
        return string.Join(" ", new[] { p }.Concat(rest).Append(size).Where(x => x.Length > 0));
    }

    /// <summary>"Skirt Outfit" + "Bibo+ L" -> "Skirt Outfit (Bibo+ L)"; a size mod refitted again swaps the size it has.</summary>
    public static string NameFor(string modName, bool isSizeMod, string shape)
    {
        string b = HairMashup.BaseName(modName);
        if (isSizeMod) { var t = Regex.Replace(b, @"\s*\([^()]*\)$", "").Trim(); if (t.Length > 0) b = t; }
        return $"{b} ({shape})";
    }
}

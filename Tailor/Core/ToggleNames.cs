// Tailor - piercing toggles that switch each other: give a mod's "Add Toggles to Mod" names its own code.
//
// A toggle is a custom shape key shpx_<name> (and/or attribute atrx_<name>) on the parts, switched by Penumbra SHP / ATR
// changes. "Work on any item" aims those changes at every item in the slot, so two mods with the same name fight:
// only the higher-priority mod's change counts, and one mod's tick boxes switch the other mod's parts too.
// Core v1.9.0 (Blender, Add Toggles to Mod) gives each mod its own names; this does the same for mods that are already
// installed, without exporting again: the same 3-character code (crc32 of the mod's Identifier + "|" + Name, base 36)
// and the same rule (code + name, cut to the old length, so every model is renamed in place and nothing else moves).
// Only names in lists made by Add Toggles to Mod are touched, and only the ones another mod also switches - other
// creators' mods and shared body options (YAB's shpx_yab_..., seam connectors shpx_wa_/wr_/an_) are never renamed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public sealed class ModToggleInfo
{
    public string Dir = "", Name = "", Identifier = "";
    public readonly HashSet<string> Switched = new(StringComparer.Ordinal);   // full names (shpx_ / atrx_) its SHP/ATR changes switch
    public readonly HashSet<string> Lists = new(StringComparer.Ordinal);      // names (no prefix) in its Add Toggles lists
    public readonly List<string> JsonFiles = new();                           // its .json files that mention toggles
    public bool HasLists => Lists.Count > 0;
}

public sealed class TogglePlan
{
    public string Tag = "";
    public readonly SortedDictionary<string, string> Renames = new(StringComparer.Ordinal);       // name -> its own name
    public readonly SortedDictionary<string, List<string>> SharedWith = new(StringComparer.Ordinal); // name -> other mods
    public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);      // mod-relative path -> new bytes
    public readonly Dictionary<string, string> ShaBefore = new(StringComparer.OrdinalIgnoreCase);  // what each file was when planned
    public readonly List<string> NotInModels = new();
    public int Models, ListFiles;
    public bool Nothing => Renames.Count == 0;
}

public static class ToggleNames
{
    public const string Mark = "(Made by Add Toggles to Mod.)";
    public const string ShapePrefix = "shpx_", AttrPrefix = "atrx_";
    const string Chars = "0123456789abcdefghijklmnopqrstuvwxyz";
    static readonly Regex ManipRx = new("\"(Shape|Attribute)\"(\\s*):(\\s*)\"((?:shpx|atrx)_[^\"\\\\]*)\"", RegexOptions.Compiled);

    // ------------------------------------------------------------------ the code and the names (= Core v1.9.0)
    static readonly uint[] CrcTable = MakeTable();

    static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    /// <summary>zlib's crc32.</summary>
    public static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    /// <summary>The mod's 3-character code: crc32 of Identifier + "|" + Name, base 36, lowest digit first (Core's _tg_tag).</summary>
    public static string Tag(string identifier, string name)
    {
        uint n = Crc32(Encoding.UTF8.GetBytes((identifier ?? "") + "|" + (name ?? "")));
        var sb = new StringBuilder(3);
        for (int i = 0; i < 3; i++) { sb.Append(Chars[(int)(n % 36)]); n /= 36; }
        return sb.ToString();
    }

    /// <summary>Penumbra's seam shapes (waist / wrist / ankle) switch on by themselves between two slots - never toggles.</summary>
    public static bool IsConnector(string name) => name.StartsWith("wa_", StringComparison.Ordinal)
        || name.StartsWith("wr_", StringComparison.Ordinal) || name.StartsWith("an_", StringComparison.Ordinal);

    static string Cut(string s, int n) => s.Length <= n ? s : s.Substring(0, Math.Max(n, 0));

    /// <summary>{name: this mod's own name for it} - Core's _tg_own_names: code + name, never longer than the old name,
    /// a name that already starts with the code is kept. avoid: names the new one must not be (other mods', this mod's
    /// other toggles); with nothing to avoid the result is exactly Core's.</summary>
    public static Dictionary<string, string> OwnNames(IEnumerable<string> names, string tag, ICollection<string>? avoid = null)
    {
        var all = new HashSet<string>(names, StringComparer.Ordinal);
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        bool Taken(string x) => avoid != null && avoid.Contains(x);
        foreach (var b in all.OrderBy(x => x, StringComparer.Ordinal))
        {
            string nw;
            if (b.StartsWith(tag, StringComparison.Ordinal) && !Taken(b)) nw = b;
            else
            {
                nw = Cut(tag + b, b.Length);
                int k = 0;
                while (used.Contains(nw) || (nw != b && all.Contains(nw)) || Taken(nw))
                {
                    k++;
                    if (k >= 36 * 36) throw new InvalidOperationException("no free name for " + b);
                    string tail = Chars[k % 36].ToString() + (k >= 36 ? Chars[k / 36].ToString() : "");
                    nw = Cut(Cut(tag + b, Math.Max(b.Length - tail.Length, 1)) + tail, b.Length);
                }
            }
            used.Add(nw);
            res[b] = nw;
        }
        return res;
    }

    // ------------------------------------------------------------------ models (= Core's _mdl_rename)
    /// <summary>Start and size of a .mdl's string block. InvalidDataException if it isn't a model.</summary>
    public static (int start, int size) StringBlock(byte[] raw)
    {
        if (raw.Length < 0x44 + 8) throw new InvalidDataException("too short to be a model");
        int ndecl = BitConverter.ToUInt16(raw, 12);
        long off = 0x44 + (long)ndecl * 136;
        if (off + 8 > raw.Length) throw new InvalidDataException("not a model");
        long size = BitConverter.ToUInt32(raw, (int)off + 4);
        long start = off + 8;
        if (start + size > raw.Length) throw new InvalidDataException("not a model");
        return ((int)start, (int)size);
    }

    /// <summary>Every name in a model's string block.</summary>
    public static List<string> MdlStrings(byte[] raw)
    {
        var (start, size) = StringBlock(raw);
        var res = new List<string>();
        int pos = start, stop = start + size;
        while (pos < stop)
        {
            int end = Array.IndexOf(raw, (byte)0, pos, stop - pos);
            if (end < 0) end = stop;
            if (end > pos) res.Add(Encoding.UTF8.GetString(raw, pos, end - pos));
            pos = end + 1;
        }
        return res;
    }

    /// <summary>A copy of the model with whole names in its string block swapped (new never longer; leftover bytes
    /// zeroed, so nothing else moves). null if nothing matched.</summary>
    public static byte[]? RenameInMdl(byte[] raw, IReadOnlyDictionary<string, string> renames)
    {
        var (start, size) = StringBlock(raw);
        var buf = (byte[])raw.Clone();
        int pos = start, stop = start + size;
        bool hit = false;
        while (pos < stop)
        {
            int end = Array.IndexOf(buf, (byte)0, pos, stop - pos);
            if (end < 0) end = stop;
            string name = Encoding.UTF8.GetString(buf, pos, end - pos);
            if (renames.TryGetValue(name, out var nw) && nw != name)
            {
                var nb = Encoding.UTF8.GetBytes(nw);
                if (nb.Length > end - pos) throw new InvalidDataException("new name longer than the old one");
                Array.Copy(nb, 0, buf, pos, nb.Length);
                for (int i = pos + nb.Length; i < end; i++) buf[i] = 0;
                hit = true;
            }
            pos = end + 1;
        }
        return hit ? buf : null;
    }

    // ------------------------------------------------------------------ the mod's json files
    public static string ReadText(byte[] b, out bool bom)
    {
        bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        return new UTF8Encoding(false, true).GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0));
    }

    public static byte[] WriteText(string s, bool bom)
    {
        var body = new UTF8Encoding(false).GetBytes(s);
        if (!bom) return body;
        var res = new byte[body.Length + 3];
        res[0] = 0xEF; res[1] = 0xBB; res[2] = 0xBF;
        Array.Copy(body, 0, res, 3, body.Length);
        return res;
    }

    /// <summary>The shpx_/atrx_ names a json text's SHP / ATR changes switch.</summary>
    public static IEnumerable<string> NamesInJson(string text)
    {
        foreach (Match m in ManipRx.Matches(text)) yield return m.Groups[4].Value;
    }

    /// <summary>The text with the Shape / Attribute values in it renamed ({full old: full new}); nothing else changes.</summary>
    public static string RenameInJson(string text, IReadOnlyDictionary<string, string> full, out int count)
    {
        int n = 0;
        var res = ManipRx.Replace(text, m =>
        {
            var v = m.Groups[4].Value;
            if (!full.TryGetValue(v, out var nw) || nw == v) return m.Value;
            n++;
            return "\"" + m.Groups[1].Value + "\"" + m.Groups[2].Value + ":" + m.Groups[3].Value + "\"" + nw + "\"";
        });
        count = n;
        return res;
    }

    static void ListNames(JsonElement group, HashSet<string> into)
    {
        if (group.ValueKind != JsonValueKind.Object) return;
        if (!group.TryGetProperty("Description", out var d) || d.ValueKind != JsonValueKind.String || !(d.GetString() ?? "").Contains(Mark)) return;
        foreach (var key in new[] { "Options", "Containers" })
        {
            if (!group.TryGetProperty(key, out var opts) || opts.ValueKind != JsonValueKind.Array) continue;
            foreach (var o in opts.EnumerateArray())
            {
                if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("Manipulations", out var ms) || ms.ValueKind != JsonValueKind.Array) continue;
                foreach (var m in ms.EnumerateArray())
                {
                    if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("Type", out var t) || !m.TryGetProperty("Manipulation", out var body)) continue;
                    string type = t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
                    string field = type == "Shp" ? "Shape" : type == "Atr" ? "Attribute" : "";
                    if (field.Length == 0 || body.ValueKind != JsonValueKind.Object || !body.TryGetProperty(field, out var nv) || nv.ValueKind != JsonValueKind.String) continue;
                    var n = nv.GetString() ?? "";
                    if ((n.StartsWith(ShapePrefix, StringComparison.Ordinal) || n.StartsWith(AttrPrefix, StringComparison.Ordinal)) && n.Length > 5)
                        into.Add(n.Substring(5));
                }
            }
        }
    }

    /// <summary>What a mod folder's toggles are: its name, Identifier, every shpx_/atrx_ name its changes switch, and the
    /// names in its Add Toggles lists. null if the folder isn't there.</summary>
    public static ModToggleInfo? Scan(string folder, string dir)
    {
        if (!Directory.Exists(folder)) return null;
        var info = new ModToggleInfo { Dir = dir, Name = dir };
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly).ToList(); }
        catch { return info; }
        foreach (var f in files)
        {
            string text;
            try { text = ReadText(File.ReadAllBytes(f), out _); }
            catch { continue; }
            string fn = Path.GetFileName(f);
            bool meta = fn.Equals("meta.json", StringComparison.OrdinalIgnoreCase);
            bool toggles = text.Contains(ShapePrefix, StringComparison.Ordinal) || text.Contains(AttrPrefix, StringComparison.Ordinal);
            if (!meta && !toggles) continue;
            JsonDocument? doc = null;
            if (meta || text.Contains(Mark, StringComparison.Ordinal))
            {
                try { doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
                catch { doc = null; }
            }
            using (doc)
            {
                var root = doc?.RootElement;
                if (meta && root is { ValueKind: JsonValueKind.Object } r)
                {
                    if (r.TryGetProperty("Name", out var nm) && nm.ValueKind == JsonValueKind.String) info.Name = nm.GetString() ?? dir;
                    if (r.TryGetProperty("Identifier", out var id) && id.ValueKind == JsonValueKind.String) info.Identifier = id.GetString() ?? "";
                    if (r.TryGetProperty("Groups", out var gs) && gs.ValueKind == JsonValueKind.Array)
                        foreach (var g in gs.EnumerateArray()) ListNames(g, info.Lists);
                }
                else if (root is { ValueKind: JsonValueKind.Object } g)
                    ListNames(g, info.Lists);
            }
            if (!toggles) continue;
            info.JsonFiles.Add(fn);
            foreach (var n in NamesInJson(text)) info.Switched.Add(n);
        }
        return info;
    }

    // ------------------------------------------------------------------ the plan
    /// <summary>Everything that changes when this mod's toggles get their own names: which names (the ones in its Add
    /// Toggles lists that another mod also switches), and every json file and model of the mod with them renamed.
    /// Nothing is written. Each changed model is checked: same size, only its string block differs, it still reads.</summary>
    public static TogglePlan PlanUnique(string folder, ModToggleInfo mod, IEnumerable<ModToggleInfo> others)
    {
        var plan = new TogglePlan { Tag = Tag(mod.Identifier, mod.Name) };
        var otherFull = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var o in others)
        {
            if (string.Equals(o.Dir, mod.Dir, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var n in o.Switched)
            {
                if (!otherFull.TryGetValue(n, out var who)) otherFull[n] = who = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                who.Add(o.Name);
            }
        }
        var shared = new List<string>();
        foreach (var b in mod.Lists.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (IsConnector(b)) continue;
            var who = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in new[] { ShapePrefix, AttrPrefix })
                if (otherFull.TryGetValue(p + b, out var w)) who.UnionWith(w);
            if (who.Count == 0) continue;
            shared.Add(b);
            plan.SharedWith[b] = who.ToList();
        }
        if (shared.Count == 0) return plan;

        // the mod's models: their toggle names (a new name must not be one of them) - read once, renamed below
        var models = new List<string>();
        var modelNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(folder, "*.mdl", SearchOption.AllDirectories))
        {
            List<string> names;
            try { names = MdlStrings(File.ReadAllBytes(f)); }
            catch { continue; }
            bool any = false;
            foreach (var s in names)
                if ((s.StartsWith(ShapePrefix, StringComparison.Ordinal) || s.StartsWith(AttrPrefix, StringComparison.Ordinal)) && s.Length > 5)
                { modelNames.Add(s.Substring(5)); any = true; }
            if (any) models.Add(f);
        }
        var avoid = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in otherFull.Keys) if (n.Length > 5) avoid.Add(n.Substring(5));
        foreach (var n in mod.Switched) if (n.Length > 5) avoid.Add(n.Substring(5));
        avoid.UnionWith(mod.Lists);
        avoid.UnionWith(modelNames);
        foreach (var kv in OwnNames(shared, plan.Tag, avoid))
            if (kv.Value != kv.Key) plan.Renames[kv.Key] = kv.Value;
        if (plan.Renames.Count == 0) return plan;

        var full = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in plan.Renames)
        {
            full[ShapePrefix + kv.Key] = ShapePrefix + kv.Value;
            full[AttrPrefix + kv.Key] = AttrPrefix + kv.Value;
        }
        foreach (var fn in mod.JsonFiles)
        {
            var path = Path.Combine(folder, fn);
            var raw = File.ReadAllBytes(path);
            var text = ReadText(raw, out bool bom);
            var nt = RenameInJson(text, full, out int count);
            if (count == 0) continue;
            using (JsonDocument.Parse(nt, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })) { }
            if (NamesInJson(nt).Any(full.ContainsKey)) throw new InvalidDataException(fn + ": a toggle name was left behind");
            plan.Files[fn] = WriteText(nt, bom);
            plan.ShaBefore[fn] = BackupStore.Sha(raw);
            plan.ListFiles++;
        }
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in models)
        {
            var raw = File.ReadAllBytes(f);
            var nw = RenameInMdl(raw, full);
            if (nw == null) continue;
            var rel = Path.GetRelativePath(folder, f);
            var (start, size) = StringBlock(raw);
            if (nw.Length != raw.Length) throw new InvalidDataException(rel + ": size changed");
            for (int i = 0; i < raw.Length; i++)
                if (raw[i] != nw[i] && (i < start || i >= start + size)) throw new InvalidDataException(rel + ": a byte outside the names changed");
            var after = MdlStrings(nw);
            if (after.Any(full.ContainsKey)) throw new InvalidDataException(rel + ": a toggle name was left behind");
            try
            {
                var md = MdlFile.Read(nw);
                if (!md.Write().AsSpan().SequenceEqual(nw)) throw new InvalidDataException(rel + ": doesn't read back the same");
            }
            catch (MdlException e) { throw new InvalidDataException(rel + ": " + e.Message); }
            foreach (var s in MdlStrings(raw)) if (full.ContainsKey(s)) found.Add(s.Substring(5));
            plan.Files[rel] = nw;
            plan.ShaBefore[rel] = BackupStore.Sha(raw);
            plan.Models++;
        }
        foreach (var b in plan.Renames.Keys) if (!found.Contains(b)) plan.NotInModels.Add(b);
        return plan;
    }

    /// <summary>"belly button, chest dermals" - names the way the tick boxes read.</summary>
    public static string Pretty(IEnumerable<string> names) => string.Join(", ", names.Select(n => n.Replace('_', ' ').Trim()));
}

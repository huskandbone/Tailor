// Tailor - on/off switches for a piece's parts (0.2.74). Saving puts an attribute of its
// own on each chosen part (atrx_t<tag>p<N>) and a "Show parts" multi group in the mod, one tick per part, all ticked by
// default: the default option turns the attributes off and each tick turns its part's back on, so unticking a part in
// Penumbra hides it. The tag (made from the mod folder and the model's path) keeps two mods' switches apart: Penumbra's ATR
// changes reach every item that has the name. 0.4.2: it's 8 characters (3 were the same for a few pairs of files); a model that carries its old
// one keeps it. Penumbra takes 32 ticks in one group: more go in a second one ("Show parts 2"), and a tick stays in the group it's in.
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class PartSwitches
{
    public const string Group = "Show parts (Tailor)";

    /// <summary>The most ticks Penumbra takes in one group (its IModGroup.MaxMultiOptions).</summary>
    public const int Most = 32;
    static readonly Regex Ours = new(@"^Show parts(?: (\d+))? \(Tailor\)$");
    /// <summary>The name of the first, second... group of switches.</summary>
    public static string GroupAt(int n) => n <= 1 ? Group : $"Show parts {n} (Tailor)";
    /// <summary>Which of them a group is (0: none of ours).</summary>
    public static int IsGroup(string name) => Ours.Match(name) is { Success: true } m ? m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out int n) ? n : 1 : 0;
    /// <summary>Our groups among a mod's, in order.</summary>
    public static List<string> GroupsOf(IEnumerable<string> names) => names.Where(n => IsGroup(n) > 0).OrderBy(IsGroup).ToList();

    const string Chars = "0123456789abcdefghijklmnopqrstuvwxyz";
    /// <summary>The tag for one model of one mod.</summary>
    public static string Tag(string modDir, string relPath)
    {
        ulong n = System.BitConverter.ToUInt64(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(modDir.ToLowerInvariant() + "|" + relPath.Replace('\\', '/').ToLowerInvariant())), 0);
        var c = new char[8]; for (int i = 0; i < c.Length; i++) { c[i] = Chars[(int)(n % 36)]; n /= 36; } return new string(c);
    }
    /// <summary>...the one saves before 0.4.2 gave it (3 characters, as Add Toggles' codes).</summary>
    public static string OldTag(string modDir, string relPath) => ToggleNames.Tag(modDir, relPath.Replace('\\', '/').ToLowerInvariant());
    /// <summary>The tag this very model has or gets: its old one when an earlier save put that on it (its ticks are named after it).</summary>
    public static string TagOf(string modDir, string relPath, MdlFile m) => OldTag(modDir, relPath) is var old && m.AttributeNames.Any(n => IsOurs(n, old)) ? old : Tag(modDir, relPath);
    static bool IsOurs(string attr, string tag) => attr.StartsWith("atrx_t" + tag, System.StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(attr[(6 + tag.Length)..], @"^[pjg]\d+$");
    static readonly Regex AnyName = new(@"^atrx_t([a-z0-9]{3}|[a-z0-9]{8})[pjg]\d+$", RegexOptions.IgnoreCase);
    /// <summary>A name Tailor gave a part or a piece, in any file.</summary>
    public static bool IsName(string attr) => AnyName.IsMatch(attr);

    public static string Attr(string tag, int part) => $"atrx_t{tag}p{part + 1}";

    /// <summary>The mod has Tailor's "Show parts" group (so a save keeps it right, even with every switch taken off).</summary>
    public static bool InMod(string modRoot)
    {
        try
        {
            if (!System.IO.Directory.Exists(modRoot)) return false;
            return System.IO.Directory.EnumerateFiles(modRoot, "*.json").Any(f =>
                (System.IO.Path.GetFileName(f).StartsWith("group_", System.StringComparison.OrdinalIgnoreCase) || System.IO.Path.GetFileName(f).Equals("meta.json", System.StringComparison.OrdinalIgnoreCase))
                && Regex.IsMatch(System.IO.File.ReadAllText(f), @"""Show parts( \d+)? \(Tailor\)"""));
        }
        catch { return false; }
    }

    /// <summary>What each switched part's switch turns on and off: its own number's name, or the mark of a piece of jewellery (Jewels), which its
    /// stones and metal share. Jewellery isn't counted in the numbers: it's kept at the end of the file.</summary>
    public static List<(string attr, string name)> Attrs(MdlFile m, string tag, IReadOnlyDictionary<int, string> switches)
    {
        var res = new List<(string, string)>(); var lead = Jewels.Leads(m); int part = 0, plain = 0;
        foreach (int mi in m.LodMeshes(0))
        {
            string mark = Jewels.MarkOf(m, mi); int n = part++; string attr = mark.Length > 0 ? Jewels.Retagged(mark, tag) : Attr(tag, plain++);
            if (!lead.ContainsKey(n) && switches.TryGetValue(n, out var name)) res.Add((attr, name));
        }
        return res;
    }

    /// <summary>Puts the switches' names on the parts, and takes the names of switches taken off away; the parts changed. A piece of jewellery keeps
    /// its mark, switch or not.</summary>
    public static int Mark(MdlFile m, string tag, IReadOnlyDictionary<int, string> switches)
    {
        int res = Jewels.Retag(m, tag) ? 1 : 0;
        for (int lod = 0; lod < m.LodCount; lod++)
        {
            int part = 0, plain = 0;
            foreach (int mi in m.LodMeshes(lod).ToList())      // on the switched parts, off the others (a switch taken off)
            {
                int n = part++; if (Jewels.MarkOf(m, mi).Length > 0) continue;
                if (m.SetMeshAttribute(mi, Attr(tag, plain++), switches.ContainsKey(n))) res++;
            }
        }
        return res;
    }

    /// <summary>The same model with its switches named for another file of another mod.</summary>
    public static byte[] Renamed(byte[] model, string was, string now)
    {
        if (was == now) return model; var m = MdlFile.Read(model); bool any = false;
        for (int i = 0; i < m.AttributeNames.Count; i++)
            if (IsOurs(m.AttributeNames[i], was)) { m.RenameAttribute(i, $"atrx_t{now}" + m.AttributeNames[i][(6 + was.Length)..]); any = true; }
        return any ? m.Write() : model;
    }

    /// <summary>The parts of a model that already carry this tag's switch (an earlier save), with default names.</summary>
    public static SortedDictionary<int, string> Found(MdlFile m, string tag)
    {
        var res = new SortedDictionary<int, string>(); int p = 0, plain = 0;
        foreach (int mi in m.LodMeshes(0)) { int n = p++; if (Jewels.MarkOf(m, mi).Length == 0 && m.MeshHasAttribute(mi, Attr(tag, plain++))) res[n] = $"Part {n + 1}"; }
        return res;
    }
    /// <summary>...with the names the mod's ticks have, and the pieces of jewellery that have a tick.</summary>
    public static SortedDictionary<int, string> Found(MdlFile m, string tag, IReadOnlyDictionary<string, string> names)
    {
        var res = Found(m, tag); int p = 0, plain = 0;
        foreach (int mi in m.LodMeshes(0)) { int n = p++; if (Jewels.MarkOf(m, mi).Length == 0 && names.TryGetValue(Attr(tag, plain++), out var nm) && res.ContainsKey(n)) res[n] = nm; }
        foreach (var (mark, parts) in Jewels.On(m)) if (names.TryGetValue(mark, out var nm)) res[parts[0]] = nm;
        return res;
    }

    /// <summary>0.2.75: the names the mod's ticks have (attribute -> name), so opening a piece again keeps them.</summary>
    public static Dictionary<string, string> Names(string modRoot) { try { return Names(new ModOptions(modRoot)); } catch { return new(); } }
    public static Dictionary<string, string> Names(ModOptions opts)
    {
        var res = new Dictionary<string, string>();
        foreach (var c in opts.Containers())
            if (c.Name.IndexOf(": ", System.StringComparison.Ordinal) is var cut and > 0 && IsGroup(c.Name[..cut]) > 0 && c.Node["Manipulations"] is System.Text.Json.Nodes.JsonArray ms)
                foreach (var m in ms)
                    if (m?["Manipulation"]?["Attribute"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var a)) res[a] = c.Name[(cut + 2)..];
        return res;
    }

    /// <summary>The mod's option files with the switches set (paths inside the mod -> bytes): the parts as (part, name).</summary>
    /// <param name="instead">0.2.95: option files as they're about to be written, read in place of the ones on disk.</param>
    public static Dictionary<string, byte[]> Files(string modRoot, string tag, IReadOnlyDictionary<int, string> parts, IReadOnlyDictionary<string, byte[]?>? instead = null) =>
        Files(modRoot, tag, parts.OrderBy(k => k.Key).Select(k => (Attr(tag, k.Key), k.Value)).ToList(), instead);
    /// <summary>...as (what it turns off, name): Attrs.</summary>
    public static Dictionary<string, byte[]> Files(string modRoot, string tag, IReadOnlyList<(string attr, string name)> switches, IReadOnlyDictionary<string, byte[]?>? instead = null)
    {
        var opts = new ModOptions(modRoot, instead);
        return Put(opts, tag, switches).ToDictionary(f => f, f => opts.Bytes(f));
    }

    /// <summary>Sets the switches in a mod's options; the files that changed.</summary>
    public static HashSet<string> Put(ModOptions opts, string tag, IReadOnlyList<(string attr, string name)> switches)
    {
        // every number this model could have had a switch for (so taking one off clears its old entries)
        var old = Enumerable.Range(0, 64).Select(i => Attr(tag, i)).Concat(Enumerable.Range(0, 200).SelectMany(i => new[] { Jewels.Mark(tag, i), Jewels.Mark(tag, i, true) }));
        return opts.SetPartSwitches(switches, old);
    }
}

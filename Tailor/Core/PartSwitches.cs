// Tailor - on/off switches for a piece's parts (0.2.74). Saving puts an attribute of its
// own on each chosen part (atrx_t<tag>p<N>) and a "Show parts" multi group in the mod, one tick per part, all ticked by
// default: the default option turns the attributes off and each tick turns its part's back on, so unticking a part in
// Penumbra hides it. The tag (crc32 of the mod folder and the model's path) keeps two mods' switches apart: Penumbra's ATR
// changes reach every item that has the name.
using System.Collections.Generic;
using System.Linq;

namespace Tailor.Core;

public static class PartSwitches
{
    public const string Group = "Show parts (Tailor)";

    /// <summary>The tag for one model of one mod (3 characters, as Add Toggles' codes).</summary>
    public static string Tag(string modDir, string relPath) => ToggleNames.Tag(modDir, relPath.Replace('\\', '/').ToLowerInvariant());

    public static string Attr(string tag, int part) => $"atrx_t{tag}p{part + 1}";

    /// <summary>The mod has Tailor's "Show parts" group (so a save keeps it right, even with every switch taken off).</summary>
    public static bool InMod(string modRoot)
    {
        try
        {
            if (!System.IO.Directory.Exists(modRoot)) return false;
            return System.IO.Directory.EnumerateFiles(modRoot, "*.json").Any(f =>
                (System.IO.Path.GetFileName(f).StartsWith("group_", System.StringComparison.OrdinalIgnoreCase) || System.IO.Path.GetFileName(f).Equals("meta.json", System.StringComparison.OrdinalIgnoreCase))
                && System.IO.File.ReadAllText(f).Contains(Group, System.StringComparison.Ordinal));
        }
        catch { return false; }
    }

    /// <summary>The parts of a model that already carry this tag's switch (an earlier save), with default names.</summary>
    public static SortedDictionary<int, string> Found(MdlFile m, string tag)
    {
        var res = new SortedDictionary<int, string>();
        var lm = m.LodMeshes(0).ToList();
        for (int p = 0; p < lm.Count; p++) if (m.MeshHasAttribute(lm[p], Attr(tag, p))) res[p] = $"Part {p + 1}";
        return res;
    }

    /// <summary>0.2.75: the names the mod's ticks have (attribute -> name), so opening a piece again keeps them.</summary>
    public static Dictionary<string, string> Names(string modRoot)
    {
        var res = new Dictionary<string, string>();
        try
        {
            foreach (var c in new ModOptions(modRoot).Containers())
                if (c.Name.StartsWith(Group + ": ", System.StringComparison.Ordinal) && c.Node["Manipulations"] is System.Text.Json.Nodes.JsonArray ms)
                    foreach (var m in ms)
                        if (m?["Manipulation"]?["Attribute"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var a)) res[a] = c.Name[(Group.Length + 2)..];
        }
        catch { }
        return res;
    }

    /// <summary>The mod's option files with the switches set (paths inside the mod -> bytes): the parts as (part, name).</summary>
    public static Dictionary<string, byte[]> Files(string modRoot, string tag, IReadOnlyDictionary<int, string> parts)
    {
        var opts = new ModOptions(modRoot);
        return Put(opts, tag, parts).ToDictionary(f => f, f => opts.Bytes(f));
    }

    /// <summary>Sets the switches in a mod's options; the files that changed.</summary>
    public static HashSet<string> Put(ModOptions opts, string tag, IReadOnlyDictionary<int, string> parts)
    {
        // every part number this model could have had a switch for (so taking one off clears its old entries)
        var old = Enumerable.Range(0, 64).Select(i => Attr(tag, i));
        return opts.SetPartSwitches(Group, parts.OrderBy(k => k.Key).Select(k => (Attr(tag, k.Key), k.Value)).ToList(), old);
    }
}

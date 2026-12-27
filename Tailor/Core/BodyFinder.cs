// Tailor - the bodies you have (0.2.77).
// Refit used to ask for a body MOD out of your whole mod list, where "rue" finds jeans made for Rue. Now Tailor looks through
// the installed mods itself for the ones that are a body - they replace the bare body (equipment set 0000) with shapes of their
// own - and lists them as what they are: Neolithe, Bibo+, TBSE, W25, Q25. The packs of one body (Neolithe's MAIN, EXTRA
// and YAS) are one body; a pack with two bodies in it (W25 and Q25) is two.
// Only option files are read for the list, and a mod whose files haven't changed isn't read again.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Tailor.Core;

public static class BodyFinder
{
    static readonly Regex BarePath = new(@"chara[\\/]+equipment[\\/]+e0000[\\/]+model[\\/]+(c\d{4}e0000_(?:top|dwn)\.mdl)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>A mod that replaces the bare body: its folder name and the bare-body game paths it has models for.</summary>
    public sealed record Pack(string Dir, IReadOnlyList<string> Paths);

    static readonly ConcurrentDictionary<string, (string stamp, string[] paths)> Read = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The body packs among the mods in modDir. Slow the first time (every mod's option files); call it off the game's thread.</summary>
    public static List<Pack> Packs(string modDir)
    {
        if (modDir.Length == 0 || !Directory.Exists(modDir)) return new();
        var found = new ConcurrentBag<Pack>();
        Parallel.ForEach(Directory.EnumerateDirectories(modDir), new ParallelOptions { MaxDegreeOfParallelism = 4 }, root =>
        {
            try
            {
                var paths = PathsIn(root);
                if (paths.Length > 0) found.Add(new Pack(Path.GetFileName(root), paths));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }      // a mod being written right now: next time
        });
        return found.OrderBy(p => p.Dir, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string[] PathsIn(string root)
    {
        // the options: all in meta.json, or (older mods) in files beside it
        var files = new List<FileInfo>();
        foreach (var f in new DirectoryInfo(root).EnumerateFiles("*.json"))
            if (f.Name.Equals("meta.json", StringComparison.OrdinalIgnoreCase) || f.Name.Equals("default_mod.json", StringComparison.OrdinalIgnoreCase)
                || f.Name.StartsWith("group_", StringComparison.OrdinalIgnoreCase)) files.Add(f);
        files.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        string stamp = string.Join(";", files.Select(f => $"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}"));
        if (Read.TryGetValue(root, out var had) && had.stamp == stamp) return had.paths;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
            foreach (Match m in BarePath.Matches(File.ReadAllText(f.FullName)))
                paths.Add("chara/equipment/e0000/model/" + m.Groups[1].Value.ToLowerInvariant());
        var res = paths.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        Read[root] = (stamp, res);
        return res;
    }

    /// <summary>Every shape of every body you have for one bare-body model (chest or legs, women's or men's): the worn pack's
    /// first (with no pack in their key, as pieces store them), then the others'. A shape two packs of one body both have
    /// (Neolithe MAIN's "SFW M" and YAS's) is listed once.</summary>
    /// <param name="wornRoot">The worn body mod's folder; "" when there's none.</param>
    public static List<SizeOption> Shapes(string modDir, string wornRoot, string gamePath, IEnumerable<Pack> packs, Action<string, Exception>? failed = null)
    {
        static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
        var res = new List<SizeOption>(); var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string root, string dir, string mod, List<SizeOption> shapes)
        {
            if (mod.Length > 0 && shapes.Count > 0 && !RefitMod.IsKnownBody(dir, shapes[0]) && !MostlySkin(Path.Combine(root, shapes[0].RelPath))) return;
            var now = new List<string>();
            foreach (var o in shapes)
            {
                string type = RefitMod.BodyType(dir, o), same = type + "|" + SameShape(o);
                if (have.Contains(same) || !File.Exists(Path.Combine(root, o.RelPath))) continue;
                now.Add(same);                                             // one pack may name two of its own shapes alike: both stay
                res.Add(o with { Mod = mod, Body = RefitMod.BodyName(dir, o) });
            }
            have.UnionWith(now);
        }
        List<SizeOption> Of(string root, string dir)
        {
            try { return SizeOptions.For(root, gamePath); }
            catch (Exception e) { failed?.Invoke(dir, e); return new(); }
        }
        string worn = wornRoot.Length > 0 ? Full(wornRoot) : "";
        if (worn.Length > 0) Add(worn, Path.GetFileName(worn), "", Of(worn, Path.GetFileName(worn)));
        var rest = new List<(string root, string dir, List<SizeOption> shapes)>();
        foreach (var p in packs)
        {
            string root = Path.Combine(modDir, p.Dir);
            if (!p.Paths.Contains(gamePath, StringComparer.OrdinalIgnoreCase) || string.Equals(Full(root), worn, StringComparison.OrdinalIgnoreCase)) continue;
            rest.Add((root, p.Dir, Of(root, p.Dir)));
        }
        // the fuller pack of a body first, so the others only add what it lacks
        foreach (var (root, dir, shapes) in rest.OrderByDescending(r => r.shapes.Count).ThenBy(r => r.dir, StringComparer.OrdinalIgnoreCase)) Add(root, dir, dir, shapes);
        // the worn body first, then each body's shapes together
        var order = res.Select(o => o.Body).Distinct().ToList();
        return res.OrderBy(o => order.IndexOf(o.Body)).ToList();
    }

    /// <summary>A pack with no body's name to go by may be an outfit worn in the bare body's place: a body is mostly skin.</summary>
    static bool MostlySkin(string file)
    {
        try { var m = MdlFile.Read(File.ReadAllBytes(file)); return RefitField.SkinPoints(m) * 2 >= m.LodMeshes(0).Sum(mi => (int)m.Meshes[mi].VertexCount); }
        catch { return false; }
    }

    /// <summary>The other half of a shape's body (legs for a top) to refit over: the pack's own, else - a pack of tops only, like
    /// Neolithe's EXTRA - another pack's of the same body, the worn one before the rest. Null: none found.</summary>
    public static string? OtherHalf(string modDir, string wornRoot, SizeOption shape, string gamePath, IEnumerable<Pack> packs)
    {
        string other = gamePath.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase) ? gamePath[..^8] + "_dwn.mdl"
                     : gamePath.EndsWith("_dwn.mdl", StringComparison.OrdinalIgnoreCase) ? gamePath[..^8] + "_top.mdl" : "";
        if (other.Length == 0) return null;
        string own = shape.Mod.Length == 0 ? wornRoot : Path.Combine(modDir, shape.Mod);
        if (SizeOptions.Companion(shape.Name, SizeOptions.For(own, other)) is { } c) return Path.Combine(own, c.RelPath);
        string type = RefitMod.BodyType(Path.GetFileName(own.TrimEnd('\\', '/')), shape);
        foreach (var root in new[] { wornRoot }.Concat(packs.Where(p => p.Paths.Contains(other, StringComparer.OrdinalIgnoreCase)).Select(p => Path.Combine(modDir, p.Dir))))
        {
            if (root.Length == 0 || root == own) continue;
            string dir = Path.GetFileName(root.TrimEnd('\\', '/'));
            var same = SizeOptions.For(root, other).Where(o => RefitMod.BodyType(dir, o) == type).ToList();
            if (same.Count == 0) continue;
            if ((SizeOptions.Companion(shape.Name, same) ?? Closest(same, shape)) is { } x) return Path.Combine(root, x.RelPath);
        }
        return null;
    }

    /// <summary>A shape's name with the words that say nothing left out of its section: "SFW Almond M (Default Almond)" is "SFW Almond M".</summary>
    static string SameShape(SizeOption o)
    {
        var name = Regex.Matches(o.Name.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => Size(m.Value) is { Length: > 0 } z ? z : m.Value).ToList();
        var section = Regex.Matches(o.Section.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value).Where(w => w != "default" && !name.Contains(w));
        return string.Join(" ", name) + "|" + string.Join(" ", section);
    }

    static string Size(string word) => word.ToLowerInvariant() switch { "xs" => "XS", "s" or "small" => "S", "m" or "medium" => "M", "l" or "large" => "L", "xl" => "XL", _ => "" };

    static (string size, HashSet<string> words, bool dressed) Read1(SizeOption o)
    {
        string text = Regex.Replace(o.Section + " " + o.Name, @"\b(x|extra)[\s-]*(large|small)\b", m => char.ToLowerInvariant(m.Groups[2].Value[0]) == 'l' ? "XL" : "XS", RegexOptions.IgnoreCase);
        string size = ""; var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase); bool dressed = false;
        foreach (Match m in Regex.Matches(text, @"[\p{L}\p{N}]+"))
        {
            if (Size(m.Value) is { Length: > 0 } z) { size = z; continue; }
            if (m.Value.ToLowerInvariant() is "sfw" or "undies" or "underwear" or "bra") dressed = true;
            if (!SizeOptions.IsPlain(m.Value)) words.Add(m.Value);
        }
        return (size, words, dressed);
    }

    /// <summary>0.3.1: the size a shape names ("XS" to "XL"), or "".</summary>
    public static string SizeOf(SizeOption o) => Read1(o).size;
    /// <summary>The size an option's name says, or "".</summary>
    public static string SizeIn(string name) => Read1(new SizeOption("", "", name, "")).size;
    /// <summary>Of one body's shapes, the one like <paramref name="like"/> in that size, or the nearest size it has.</summary>
    public static SizeOption? AtSize(IEnumerable<SizeOption> shapes, SizeOption like, string size)
    {
        string text = Regex.Replace(like.Section + " " + like.Name, @"\b(x|extra)[\s-]*(large|small)\b", " ", RegexOptions.IgnoreCase);
        string rest = string.Join(" ", Regex.Matches(text, @"[\p{L}\p{N}]+").Select(m => m.Value).Where(w => Size(w).Length == 0));
        return Nearest(shapes, new SizeOption(like.Group, "", rest + " " + size, "")).FirstOrDefault();
    }

    static readonly string[] Ladder = { "XS", "S", "M", "L", "XL" };
    /// <summary>The shape of a body to start on when it's picked: the one most like <paramref name="like"/>, else its first.</summary>
    public static SizeOption? Closest(IEnumerable<SizeOption> shapes, SizeOption? like) => Nearest(shapes, like).FirstOrDefault();

    /// <summary>0.2.78: the shapes by how well a piece fits them, closest first. A piece that hides where shapes differ (shorts, on
    /// Neolithe's SFW, GEN and Cut legs) fits them all alike: then it's the one you wear, else the first ordinary one.</summary>
    public static List<(int idx, double score, string kind)> Best(IEnumerable<(int idx, double score, string kind)> scores, IReadOnlyList<SizeOption> sizes, int worn)
    {
        var all = scores.OrderBy(x => x.score).ThenBy(x => x.idx).ToList();
        if (all.Count < 2) return all;
        double tie = all[0].score + Alike;
        int Rank(int i) => i == worn ? 0 : Regex.IsMatch(sizes[i].Section + " " + sizes[i].Name, @"\b(cut|uncut|flaccid|erect|bulge)\b", RegexOptions.IgnoreCase) ? 2 : 1;
        return all.Where(x => x.score <= tie).OrderBy(x => Rank(x.idx)).ThenBy(x => x.idx).Concat(all.Where(x => x.score > tie)).ToList();
    }
    /// <summary>Fits this near each other (metres, on average) are the same.</summary>
    const double Alike = 0.00002;

    /// <summary>The shapes, the one most like <paramref name="like"/> first: its size, then underwear or bare, then the same words.</summary>
    /// <param name="dressed">Underwear (true) or bare (false) first, whatever <paramref name="like"/> is.</param>
    public static List<SizeOption> Nearest(IEnumerable<SizeOption> shapes, SizeOption? like, bool? dressed = null)
    {
        var all = shapes.ToList();
        if (like == null || all.Count < 2) return all;
        var (size, words, likeDressed) = Read1(like);
        bool want = dressed ?? likeDressed;
        int at = Array.IndexOf(Ladder, size.Length > 0 ? size : "M");
        return all.Select((o, i) =>
        {
            var (s, w, d) = Read1(o);
            int far = s.Length == 0 ? 2 : Math.Abs(Array.IndexOf(Ladder, s) - at);
            return (o, i, score: -10 * far + (d == want ? 5 : 0) + 2 * w.Count(words.Contains) - w.Count(x => !words.Contains(x)));
        }).OrderByDescending(x => x.score).ThenBy(x => x.i).Select(x => x.o).ToList();
    }

    /// <summary>Bodies people look for, for saying "not installed" in place of an empty list: name, words it's found by, women's.</summary>
    public static readonly (string name, string find, bool women)[] Known =
    {
        ("Bibo+", "bibo+ biboplus", true), ("Neolithe", "neolithe nl yas neobelly", true), ("Rue+", "rue+ rueplus", true), ("YAB", "yab yet another body", true), ("LavaBod", "lavabod+ lava", true),
        ("TBSE", "tbse the body se", false), ("TBSE-X", "tbse-x tbsex the body se-x", false), ("W25", "w25", false), ("Q25", "q25", false),
    };

    /// <summary>Whether a body is meant by what's typed.</summary>
    public static bool Matches(string body, string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0) return true;
        if (body.Contains(typed, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var k in Known)
            if (string.Equals(k.name, body, StringComparison.OrdinalIgnoreCase) && k.find.Contains(typed, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The bare-body model a piece of this race is fitted over: the one for its sex.</summary>
    public static string BarePathFor(string race, string code)
    {
        int n = race.Length == 5 && int.TryParse(race.AsSpan(1, 2), out var v) ? v : 2;
        return $"chara/equipment/e0000/model/c0{(n % 2 == 0 ? 2 : 1)}01e0000_{code}.mdl";
    }
    public static bool IsWomens(string gamePath) => Regex.Match(gamePath, @"c(\d\d)\d\d") is { Success: true } m && int.Parse(m.Groups[1].Value) % 2 == 0;
}

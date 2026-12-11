// Tailor - refit a piece from one body shape to another (0.1.16). A body mod's shape options (Neolithe's Chest XS - L, Almond / Hazelnut / Macadamia /
// Pushup, Default / Neobelly / Buff; Legs Small - Large) are the same skin in different shapes - the same UVs point for point -
// so how every skin point moves from one shape to another is known exactly, and a piece made for one shape moves with the
// skin around it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace Tailor.Core;

/// <summary>One body shape a body mod offers for a slot: the option that puts its own model at the slot's game path.</summary>
public sealed record SizeOption(string Group, string Section, string Name, string RelPath)
{
    /// <summary>The body pack's folder name when the shape comes from another body pack than the one worn; "" for the worn one.</summary>
    public string Mod { get; init; } = "";
    /// <summary>What a piece's settings store for this shape: the model path in the worn body mod (as before 0.2.0), or
    /// "pack folder|model path" for a shape of another pack.</summary>
    public string Key => Mod.Length == 0 ? RelPath : Mod + "|" + RelPath;
    /// <summary>"SFW M (Neobelly)", "SFW Hazelnut L (Default Hazelnut)", "Gen A Medium (Default)"; another pack's: "Torso · Q25 - W25 (Body)".</summary>
    public string Label => Mod.Length > 0 ? (Generic ? SizeOptions.Short(Mod) : $"{Name} - {SizeOptions.Short(Mod)}") : Section.Length > 0 ? $"{Name} ({Section})" : Name;
    /// <summary>0.2.6: an option named only "Core files" or the like (TBSE's torso): the pack's name says it all.</summary>
    bool Generic => Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => w.ToLowerInvariant() is "core" or "files" or "default" or "body" or "base");
}

public static class SizeOptions
{
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>A pack's folder name without the creator tag in front: "[HS] W25 (Body)" -> "W25 (Body)".</summary>
    public static string Short(string mod)
    {
        var t = mod.Trim();
        while (t.Length > 2 && (t[0] == '[' || t[0] == '{' || t[0] == '('))
        {
            int e = t.IndexOf(t[0] == '[' ? ']' : t[0] == '{' ? '}' : ')');
            if (e < 0 || e >= t.Length - 1) break;
            t = t[(e + 1)..].Trim();
        }
        return t.Length > 0 ? t : mod;
    }

    static readonly HashSet<string> Plain = new(StringComparer.OrdinalIgnoreCase)
    {
        "torso", "legs", "leg", "chest", "top", "tops", "bottom", "bottoms", "body", "smallclothes", "small", "clothes", "emperor", "emperors",
        "new", "the", "of", "s", "a", "b", "c", "d", "e", "sfw", "nsfw", "nude", "underwear", "undies", "bra", "bulge", "flat", "ivcs", "ivcs2",
        "gen", "type", "flaccid", "erect", "cut", "uncut", "nipples", "breasts", "core", "files", "default", "option", "options",
    };
    static readonly HashSet<string> SizeWords = new(StringComparer.OrdinalIgnoreCase) { "xs", "s", "m", "l", "xl", "small", "medium", "large", "x" };

    static List<string> Words(string name)
    {
        var res = new List<string>(); var sb = new StringBuilder();
        foreach (char ch in name + " ")
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (sb.Length > 0) { res.Add(sb.ToString()); sb.Clear(); }
        }
        return res;
    }

    /// <summary>The other piece of the same body in a pack: for "Torso · Q25" among the pack's legs, "Legs · Q25 - A" (they
    /// share the word that names the body; size words alone - Small, Large - count too). Of several, one with bare skin
    /// before one in underwear. Null when no name says they belong together.</summary>
    public static SizeOption? Companion(string name, List<SizeOption> others)
    {
        var mine = Words(name);
        var body = mine.Where(w => !Plain.Contains(w) || SizeWords.Contains(w) && w.Length > 1).ToHashSet();
        // 0.2.6: a pack that is one body (TBSE's "Core files", TBSE-X's "SFW" legs) names no body - its other piece is the pack's
        // other piece; of several, one with bare skin first
        if (body.Count == 0 || others.Count == 1)
        {
            if (others.Count == 0) return null;
            return others.OrderByDescending(o =>
            {
                var ws = Words(o.Name);
                return (ws.Any(w => w is "sfw" or "underwear" or "undies") ? 0 : 2) + (ws.Any(w => w is "ivcs" or "ivcs2") ? 0 : 1);
            }).First();
        }
        SizeOption? best = null; int bestScore = 0;
        foreach (var o in others)
        {
            var ws = Words(o.Name);
            int score = ws.Count(w => body.Contains(w)) * 4;
            if (score == 0) continue;
            if (!ws.Any(w => w is "sfw" or "underwear" or "undies")) score += 1;
            if (!ws.Any(w => w is "ivcs" or "ivcs2")) score += 1;
            if (score > bestScore) { bestScore = score; best = o; }
        }
        return best;
    }

    /// <summary>Splits a stored shape key into (pack folder or "", model path).</summary>
    public static (string mod, string rel) Split(string key)
    {
        int bar = key.IndexOf('|');
        return bar < 0 ? ("", key) : (key[..bar], key[(bar + 1)..]);
    }

    static string Title(string s) => string.Join(" ", s.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                                                       .Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));

    /// <summary>Every option of the mod that puts a model of its own at gamePath, in the mod's order, with the section header it
    /// sits under (options like "--- NEOBELLY ---" that hold nothing).</summary>
    public static List<SizeOption> For(string modRoot, string gamePath)
    {
        var res = new List<SizeOption>();
        string want = Norm(gamePath);
        foreach (var (group, opts) in Groups(modRoot))
        {
            string section = "";
            foreach (var o in opts)
            {
                string name = (o["Name"]?.GetValue<string>() ?? "").Trim();
                var files = o["Files"] as JsonObject;
                if (files == null || files.Count == 0)
                {
                    if (name.StartsWith("-")) { var t = name.Trim('-', ' '); if (t.Length > 0) section = Title(t); }
                    continue;
                }
                foreach (var kv in files)
                    if (string.Equals(Norm(kv.Key), want, StringComparison.OrdinalIgnoreCase) && kv.Value is JsonValue v && v.TryGetValue<string>(out var rel))
                    {
                        res.Add(new SizeOption(group, section, name, Norm(rel)));
                        break;
                    }
            }
        }
        return res;
    }

    /// <summary>The mod's options as groups: the one-file layout's "Groups" in meta.json (mod format 4, every mod on a current
    /// Penumbra), else the older group_*.json files in name order; the default option first, as a group of its own (a body
    /// pack that simply is one body keeps it there).</summary>
    static IEnumerable<(string name, List<JsonObject> options)> Groups(string modRoot)
    {
        if (!Directory.Exists(modRoot)) yield break;
        JsonObject? m = null;
        var meta = Path.Combine(modRoot, "meta.json");
        if (File.Exists(meta)) { try { m = Parse(File.ReadAllBytes(meta)) as JsonObject; } catch { } }
        bool oneFile = m?["FileVersion"] is JsonValue fv && fv.TryGetValue<int>(out var ver) && ver >= 4;
        var files = oneFile ? new List<string>()
            : Directory.EnumerateFiles(modRoot, "group_*.json").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();
        // the default option
        JsonObject? def = null;
        if (oneFile || files.Count == 0) def = m?["DefaultData"] as JsonObject;
        if (def == null && !oneFile)
        {
            var dp = Path.Combine(modRoot, "default_mod.json");
            if (File.Exists(dp)) { try { def = Parse(File.ReadAllBytes(dp)) as JsonObject; } catch { } }
        }
        if (def?["Files"] is JsonObject df && df.Count > 0)
            yield return ("Default", new List<JsonObject> { new JsonObject { ["Name"] = "Default", ["Files"] = df.DeepClone() } });
        if (files.Count > 0)
        {
            foreach (var f in files)
            {
                JsonObject? g = null;
                try { g = Parse(File.ReadAllBytes(f)) as JsonObject; } catch { }
                if (g == null) continue;
                yield return (g["Name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(f), Options(g));
            }
            yield break;
        }
        if (m?["Groups"] is not JsonArray arr) yield break;
        foreach (var n in arr)
            if (n is JsonObject g) yield return (g["Name"]?.GetValue<string>() ?? "", Options(g));
    }

    static List<JsonObject> Options(JsonObject g)
    {
        var res = new List<JsonObject>();
        foreach (var key in new[] { "Options", "Containers" })
            if (g[key] is JsonArray a)
                foreach (var o in a) if (o is JsonObject jo) res.Add(jo);
        return res;
    }

    static JsonNode? Parse(byte[] raw)
    {
        bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        return JsonNode.Parse(Encoding.UTF8.GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0)));
    }
}

/// <summary>How the skin moves from one body shape to another: the first shape's skin as a surface, and per point of it where
/// that point is in the second shape (paired by UV - the shapes are one mesh moved).</summary>
public sealed class RefitField
{
    public readonly BodySurface Source = new();
    public Vector3[] Move = Array.Empty<Vector3>();       // per Source point: second shape minus first
    public Vector3[] ToNormal = Array.Empty<Vector3>();   // per Source point: the second shape's normal there
    /// <summary>Skin points of the first shape: all; with the very same UV in the second (one mesh in two shapes); found by
    /// their place on the skin texture (two bodies sharing a skin layout); found nowhere and moved like the skin around them.</summary>
    public int Paired, Points, Mapped, Filled;
    /// <summary>0.2.6: texture matches that landed much farther off than the second body's surface really is (its own
    /// texture drawn a little differently, as W25's is against TBSE's): those points follow the surface instead.</summary>
    public int Slipped, Uncovered;
    /// <summary>0.2.6: per Source point, whether a triangle of the skin uses it. A body keeps extra copies of points for its
    /// shape keys (W25's calves and waist, tightened for boots and belts) inside the body; those aren't skin you see and
    /// don't steer the refit.</summary>
    public bool[] Used = Array.Empty<bool>();
    /// <summary>0.2.6: the second body's skin (kept from the slip check), for keeping cloth outside it after the move.</summary>
    public BodySurface? Target;
    /// <summary>0.2.6: cloth that sat outside the first body keeps at least this much room over the second (or what it had).</summary>
    public static float KeepGap = 0.0015f;
    /// <summary>0.2.6: how far round a push the cloth goes with it (an elastic brush, never single points).</summary>
    public static float PushReach = 0.025f;
    public int ShapeOnly => Used.Count(u => !u);
    /// <summary>The two skins don't share a texture layout: looking a point up by its UV lands it somewhere else on the body.</summary>
    public bool LayoutMismatch;
    public int Matched => Paired + Mapped;
    /// <summary>"Made for: the body inside this piece" - the piece's own skin stands in for the body it was made on, so a
    /// piece for a body you don't own can still be refitted (as far as it shows skin).</summary>
    public const string Self = "@self";

    /// <summary>How many skin points a model carries (LOD 0).</summary>
    public static int SkinPoints(MdlFile m) => SkinMeshes(m).Sum(mi => (int)m.Meshes[mi].VertexCount);

    /// <summary>How much of a piece's cloth has skin of the first shape near it (within 6 cm) - with "the body inside this
    /// piece", cloth far from any skin the piece shows only follows a guess.</summary>
    public float ClothNearSkin(MdlFile piece)
    {
        int near = 0, all = 0;
        foreach (int mi in piece.LodMeshes(0))
        {
            var me = piece.Meshes[mi];
            if (me.VertexCount == 0 || BodySurface.IsSkinMaterial(MatOf(piece, mi))) continue;
            var pe = piece.Element(mi, VUsage.Position);
            if (pe == null) continue;
            int step = Math.Max(1, me.VertexCount / 1500);
            for (int v = 0; v < me.VertexCount; v += step)
            {
                var (d, _, _) = Source.Nearest(V3(piece.ReadVec(mi, pe, v)), 0.06f);
                all++; if (d < 0.06f) near++;
            }
        }
        return all == 0 ? 1f : near / (float)all;
    }
    public string Key = "";
    // the source points in a grid, for "every skin point within r"
    float _cell = 0.02f; Vector3 _lo;
    readonly Dictionary<(int, int, int), List<int>> _grid = new();

    static IEnumerable<int> SkinMeshes(MdlFile m) => m.LodMeshes(0).Where(mi =>
        m.Meshes[mi].VertexCount > 0 && m.Element(mi, VUsage.Position) != null
        && BodySurface.IsSkinMaterial(m.Meshes[mi].MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[m.Meshes[mi].MaterialIndex] : ""));

    static string MatOf(MdlFile m, int mi) => m.Meshes[mi].MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[m.Meshes[mi].MaterialIndex] : "";

    static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
    static Vector3 Nrm(VElement ne, Vector4 n4)
    {
        var n = ne.Type == 8 ? V3(n4) * 2 - Vector3.One : V3(n4);
        return n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
    }
    static (long, long) UvKey(Vector4 u) => ((long)MathF.Round(u.X * 65536), (long)MathF.Round(u.Y * 65536));

    /// <summary>For each skin point of model a, its partner in model b's skin: the same UV (on the mesh with the same material,
    /// else b's first skin mesh), the nearest of several - mirrored halves share UVs. -1 where there's none.
    /// Lists per skin mesh of a, in its order.</summary>
    public static List<(int meshA, int meshB, int[] pair)> PairByUv(MdlFile a, MdlFile b)
    {
        var res = new List<(int, int, int[])>();
        var bs = SkinMeshes(b).ToList();
        foreach (int ma in SkinMeshes(a))
        {
            int mb = bs.FirstOrDefault(x => string.Equals(MatOf(b, x), MatOf(a, ma), StringComparison.OrdinalIgnoreCase), bs.Count > 0 ? bs[0] : -1);
            var pair = Enumerable.Repeat(-1, a.Meshes[ma].VertexCount).ToArray();
            var ua = a.Element(ma, VUsage.UV); var pa = a.Element(ma, VUsage.Position)!;
            if (mb < 0 || ua == null || b.Element(mb, VUsage.UV) is not { } ub) { res.Add((ma, mb, pair)); continue; }
            var pb = b.Element(mb, VUsage.Position)!;
            var map = new Dictionary<(long, long), List<int>>();
            for (int v = 0; v < b.Meshes[mb].VertexCount; v++)
            {
                var k = UvKey(b.ReadVec(mb, ub, v));
                if (!map.TryGetValue(k, out var l)) map[k] = l = new List<int>();
                l.Add(v);
            }
            for (int v = 0; v < pair.Length; v++)
            {
                if (!map.TryGetValue(UvKey(a.ReadVec(ma, ua, v)), out var l)) continue;
                if (l.Count == 1) { pair[v] = l[0]; continue; }
                var p = V3(a.ReadVec(ma, pa, v));
                float best = float.MaxValue;
                foreach (int j in l)
                {
                    float d = (V3(b.ReadVec(mb, pb, j)) - p).LengthSquared();
                    if (d < best) { best = d; pair[v] = j; }
                }
            }
            res.Add((ma, mb, pair));
        }
        return res;
    }

    /// <summary>The move from shape <paramref name="from"/> to shape <paramref name="to"/> (both a body mod's models for one slot).</summary>
    /// <param name="toOther">The second body's other piece (its legs when refitting a top, its torso for bottoms), when
    /// known: two bodies of a family can cut the waist at different heights (W25's seam sits apart from TBSE's), so skin
    /// near the waist of one's torso is on the other's legs.</param>
    public static RefitField Build(MdlFile from, MdlFile to, string key, MdlFile? toOther = null)
    {
        var f = new RefitField { Key = key };
        f.Source.Add(from, "from", (_, mat, n) => n > 0 && BodySurface.IsSkinMaterial(mat));
        var move = new List<Vector3>(); var tn = new List<Vector3>();
        var holes = new List<int>();          // points found nowhere in the second shape
        var mapped = new List<int>();         // points found by their place on the skin texture
        SkinMap? map = null;
        foreach (var (ma, mb, pair) in PairByUv(from, to))
        {
            var pa = from.Element(ma, VUsage.Position)!; var na = from.Element(ma, VUsage.Normal);
            var ua = from.Element(ma, VUsage.UV);
            var pb = mb >= 0 ? to.Element(mb, VUsage.Position) : null; var nb = mb >= 0 ? to.Element(mb, VUsage.Normal) : null;
            for (int v = 0; v < pair.Length; v++)
            {
                var p = V3(from.ReadVec(ma, pa, v));
                var n0 = na != null ? Nrm(na, from.ReadVec(ma, na, v)) : Vector3.UnitY;
                if (pair[v] >= 0 && pb != null)
                {
                    move.Add(V3(to.ReadVec(mb, pb, pair[v])) - p);
                    tn.Add(nb != null ? Nrm(nb, to.ReadVec(mb, nb, pair[v])) : n0);
                    f.Paired++;
                    continue;
                }
                // no point with the very same UV: the two shapes aren't one mesh (another body of the same family, or a
                // size with its own cuts). Bodies that wear the same skin texture still agree on where each spot of that
                // texture is - look the point up by its place on the texture.
                if (ua != null)
                {
                    map ??= toOther != null ? SkinMap.Of(to, toOther) : SkinMap.Of(to);
                    var uv = from.ReadVec(ma, ua, v);
                    if (map.Find(new Vector2(uv.X, uv.Y), p, out var q, out var qn))
                    {
                        mapped.Add(move.Count);
                        move.Add(q - p); tn.Add(qn);
                        continue;
                    }
                }
                holes.Add(move.Count);
                move.Add(Vector3.Zero); tn.Add(n0);
            }
        }
        f.Points = move.Count;
        // two skins with different layouts: the lookup "finds" every point - somewhere else on the body. No real body
        // differs from another by a hand's width; many such jumps mean the layouts differ, a few are stray matches.
        int wild = 0;
        foreach (int i in mapped) if (move[i].LengthSquared() > WildMove * WildMove) wild++;
        if (mapped.Count > 0 && wild > mapped.Count * 0.08f) f.LayoutMismatch = true;
        foreach (int i in mapped)
        {
            if (move[i].LengthSquared() > WildMove * WildMove) { holes.Add(i); move[i] = Vector3.Zero; }
            else f.Mapped++;
        }
        f.Move = move.ToArray(); f.ToNormal = tn.ToArray();
        f.Source.Build();
        if (f.Source.P.Count != f.Move.Length) throw new MdlException("refit: the skin's points didn't line up");
        f._lo = new Vector3(float.MaxValue);
        foreach (var p in f.Source.P) f._lo = Vector3.Min(f._lo, p);
        f.Used = new bool[f.Source.P.Count];
        foreach (var (ta, tb, tc) in f.Source.Tris) { f.Used[ta] = true; f.Used[tb] = true; f.Used[tc] = true; }
        for (int i = 0; i < f.Source.P.Count; i++)
        {
            if (!f.Used[i]) continue;          // shape-key copies: not in the grid the cloth and the holes read from
            var c = f.CellOf(f.Source.P[i]);
            if (!f._grid.TryGetValue(c, out var l)) f._grid[c] = l = new List<int>();
            l.Add(i);
        }
        f.CheckSlips(mapped, holes, to, toOther);
        f.FillHoles(holes);
        return f;
    }

    /// <summary>0.2.6: how much farther than the other body's surface a texture match may land before it's taken as a slip.
    /// Real bodies of a family differ by a centimetre or two; a texture drawn a little differently puts points 3-7 cm off.</summary>
    public const float SlipAllowed = 0.012f;
    /// <summary>0.2.6: bodies of a family are within ~1.5 cm of each other; skin farther than this from the second body's skin
    /// sits where that body has none (under its underwear) and moves like the skin around it.</summary>
    public const float NoSkinThere = 0.025f;

    /// <summary>0.2.6: bodies of one family wear "the same" texture, but each pack draws it its own way in places (W25 vs
    /// TBSE: the backs of the legs and the lower back). A texture match much farther off than the second body's nearest
    /// surface is a slip: such a point goes to that surface instead, the way its neighbours do.</summary>
    void CheckSlips(List<int> mapped, List<int> holes, MdlFile to, MdlFile? toOther)
    {
        var target = new BodySurface();
        target.Add(to, "to", (_, mat, n) => n > 0 && BodySurface.IsSkinMaterial(mat));
        if (toOther != null) target.Add(toOther, "other", (_, mat, n) => n > 0 && BodySurface.IsSkinMaterial(mat));
        target.Build();
        Target = target;
        var hole = new HashSet<int>(holes);
        foreach (int i in mapped)
        {
            if (hole.Contains(i) || !Used[i]) continue;
            var p = Source.P[i];
            var (d, _, at, nn) = target.NearestDetail(p, 0.2f);
            if (d > NoSkinThere)
            {
                // the second body has no skin near here at all (its underwear covers this spot): move like the skin around it
                if (Move[i].Length() > d + SlipAllowed || d >= 0.2f) { holes.Add(i); Move[i] = Vector3.Zero; Uncovered++; Mapped--; }
                continue;
            }
            // a true partner lies on the second body's surface near its nearest spot; one farther along the surface than
            // this landed on the wrong part of a texture drawn differently
            if ((p + Move[i] - at).Length() <= SlipAllowed) continue;
            Move[i] = at - p; ToNormal[i] = nn;
            Slipped++; Mapped--;
        }
    }

    /// <summary>A looked-up move longer than this (15 cm) isn't a body changing shape - it's a point landing on another part.</summary>
    public const float WildMove = 0.15f;

    /// <summary>Points found nowhere in the second shape (skin it doesn't have: under its underwear, past its seam) move like
    /// the matched skin around them - before 0.2.0 they stayed where they were, a dent in an otherwise moved surface.</summary>
    void FillHoles(List<int> holes)
    {
        if (holes.Count == 0 || holes.Count == Move.Length) return;
        var isHole = new bool[Move.Length];
        foreach (int i in holes) isHole[i] = true;
        var filled = new Vector3[holes.Count];
        var got = new bool[holes.Count];
        System.Threading.Tasks.Parallel.For(0, holes.Count, h =>
        {
            var p = Source.P[holes[h]];
            for (float r = 0.03f; r <= 0.5f; r *= 2)
            {
                float r2 = r * r, inv = 1f / (0.25f * r2);
                var (cx, cy, cz) = CellOf(p);
                int k = (int)MathF.Ceiling(r / _cell);
                Vector3 sum = Vector3.Zero; float tot = 0;
                for (int x = cx - k; x <= cx + k; x++)
                    for (int y = cy - k; y <= cy + k; y++)
                        for (int z = cz - k; z <= cz + k; z++)
                        {
                            if (!_grid.TryGetValue((x, y, z), out var l)) continue;
                            foreach (int i in l)
                            {
                                if (isHole[i]) continue;
                                float d2 = (Source.P[i] - p).LengthSquared();
                                if (d2 > r2) continue;
                                float g = MathF.Exp(-d2 * inv);
                                sum += Move[i] * g; tot += g;
                            }
                        }
                if (tot > 1e-9f) { filled[h] = sum / tot; got[h] = true; break; }
            }
        });
        for (int h = 0; h < holes.Count; h++)
            if (got[h]) { Move[holes[h]] = filled[h]; Filled++; }
    }

    (int, int, int) CellOf(Vector3 p) { var q = (p - _lo) / _cell; return ((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y), (int)MathF.Floor(q.Z)); }

    /// <summary>Cloth: the sphere of skin whose moves are averaged reaches this far, plus this many times the cloth's distance.</summary>
    public static float SpreadBase = 0.015f, SpreadPerDist = 1f;

    /// <summary>The largest move of any skin point (how different the two shapes are).</summary>
    public float MostMove => Move.Length == 0 ? 0 : Move.Max(m => m.Length());

    /// <summary>Where a point of a piece goes, and how its surface turns. On the skin (skin parts): exactly the move of the spot
    /// under it. Cloth: the moves of the skin around it, averaged over a sphere that grows with how far out the cloth is (1.5 cm
    /// plus its distance), so cloth spanning a gap (the cleavage, between the legs) takes both sides - a cloth point never
    /// follows one breast and its neighbour the other.</summary>
    public (Vector3 move, Quaternion turn) At(Vector3 p, bool skin)
    {
        var (d, tri, bar) = Source.NearestTri(p, 0.5f);
        if (tri < 0) return (Vector3.Zero, Quaternion.Identity);
        var (a, b, c) = Source.Tris[tri];
        if (skin || d < 1e-4f)
        {
            var mv = Move[a] * bar.X + Move[b] * bar.Y + Move[c] * bar.Z;
            var ns = Source.N[a] * bar.X + Source.N[b] * bar.Y + Source.N[c] * bar.Z;
            var nt = ToNormal[a] * bar.X + ToNormal[b] * bar.Y + ToNormal[c] * bar.Z;
            return (mv, Turn(ns, nt));
        }
        float r = SpreadBase + SpreadPerDist * d, r2 = r * r, inv = 1f / (0.25f * r2);
        var (cx, cy, cz) = CellOf(p);
        int k = (int)MathF.Ceiling(r / _cell);
        Vector3 sum = Vector3.Zero, sn = Vector3.Zero, st = Vector3.Zero; float tot = 0;
        for (int x = cx - k; x <= cx + k; x++)
            for (int y = cy - k; y <= cy + k; y++)
                for (int z = cz - k; z <= cz + k; z++)
                {
                    if (!_grid.TryGetValue((x, y, z), out var l)) continue;
                    foreach (int i in l)
                    {
                        float d2 = (Source.P[i] - p).LengthSquared();
                        if (d2 > r2) continue;
                        float g = MathF.Exp(-d2 * inv);
                        sum += Move[i] * g; sn += Source.N[i] * g; st += ToNormal[i] * g; tot += g;
                    }
                }
        if (tot <= 1e-9f)
        {
            var mv = Move[a] * bar.X + Move[b] * bar.Y + Move[c] * bar.Z;
            return (mv, Turn(Source.N[a] * bar.X + Source.N[b] * bar.Y + Source.N[c] * bar.Z, ToNormal[a] * bar.X + ToNormal[b] * bar.Y + ToNormal[c] * bar.Z));
        }
        return (sum / tot, Turn(sn, st));
    }

    /// <summary>The turn taking direction a to direction b (shortest arc).</summary>
    static Quaternion Turn(Vector3 a, Vector3 b)
    {
        if (a.LengthSquared() < 1e-12f || b.LengthSquared() < 1e-12f) return Quaternion.Identity;
        a = Vector3.Normalize(a); b = Vector3.Normalize(b);
        float dot = Math.Clamp(Vector3.Dot(a, b), -1f, 1f);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.9999f) return Quaternion.Identity;      // flipped: leave it (never happens between shapes of one body)
        var axis = Vector3.Cross(a, b);
        var q = new Quaternion(axis, 1f + dot);
        return Quaternion.Normalize(q);
    }

    /// <summary>Every point of the model's meshes (all LODs): its move and turn. Index: mesh number in the file.</summary>
    public Dictionary<int, (Vector3[] move, Quaternion[] turn)> ForModel(MdlFile m, CancellationToken ct = default)
    {
        var res = new Dictionary<int, (Vector3[], Quaternion[])>();
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            var pe = m.Element(mi, VUsage.Position);
            int n = m.Meshes[mi].VertexCount;
            if (pe == null || n == 0) continue;
            bool skin = BodySurface.IsSkinMaterial(MatOf(m, mi));
            var pts = new Vector3[n];
            for (int v = 0; v < n; v++) pts[v] = V3(m.ReadVec(mi, pe, v));
            var mv = new Vector3[n]; var tq = new Quaternion[n];
            System.Threading.Tasks.Parallel.For(0, n, new System.Threading.Tasks.ParallelOptions { CancellationToken = ct }, v =>
            {
                var (a, b) = At(pts[v], skin);
                mv[v] = a; tq[v] = b;
            });
            if (!skin) KeepOutside(pts, mv);
            res[mi] = (mv, tq);
        }
        return res;
    }

    /// <summary>0.2.6: after the move, cloth that sat outside the first body and now dips into the second (a fuller shoulder or
    /// chest drawn with more points than the first body has) is lifted back out along the second body's surface - with the cloth
    /// around it, fading out over <see cref="PushReach"/>, like an elastic brush. Cloth made to sit inside the skin stays as made.</summary>
    void KeepOutside(Vector3[] pts, Vector3[] mv)
    {
        if (Target == null || Target.Empty || Source.Empty) return;
        int n = pts.Length;
        var push = new float[n]; var dir = new Vector3[n];
        System.Threading.Tasks.Parallel.For(0, n, v =>
        {
            var p = pts[v];
            var (d0, _, a0, n0) = Source.NearestDetail(p, 0.05f);
            if (d0 >= 0.049f) return;
            float g0 = Vector3.Dot(p - a0, n0);
            if (g0 < 0) return;                                   // made to sit inside: leave it
            var q = p + mv[v];
            var (d1, _, a1, n1) = Target.NearestDetail(q, 0.05f);
            if (d1 >= 0.049f) return;
            float g1 = Vector3.Dot(q - a1, n1), want = MathF.Min(g0, KeepGap);
            if (g1 < want) { push[v] = want - g1; dir[v] = n1; }
        });
        var pushed = new List<int>();
        for (int v = 0; v < n; v++) if (push[v] > 0) pushed.Add(v);
        if (pushed.Count == 0) return;
        // a grid of the pushed points; every cloth point takes the strongest faded push near it
        float cell = PushReach;
        var grid = new Dictionary<(int, int, int), List<int>>();
        (int, int, int) C(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
        foreach (int u in pushed)
        {
            var c = C(pts[u] + mv[u]);
            if (!grid.TryGetValue(c, out var l)) grid[c] = l = new List<int>();
            l.Add(u);
        }
        var add = new Vector3[n];
        System.Threading.Tasks.Parallel.For(0, n, v =>
        {
            var q = pts[v] + mv[v];
            var (cx, cy, cz) = C(q);
            float best = 0; Vector3 bd = Vector3.Zero;
            for (int x = cx - 1; x <= cx + 1; x++)
                for (int y = cy - 1; y <= cy + 1; y++)
                    for (int z = cz - 1; z <= cz + 1; z++)
                    {
                        if (!grid.TryGetValue((x, y, z), out var l)) continue;
                        foreach (int u in l)
                        {
                            float t = (pts[u] + mv[u] - q).Length() / PushReach;
                            if (t >= 1) continue;
                            float f = 1 - t * t * (3 - 2 * t);           // smooth fall-off
                            float amt = push[u] * f;
                            if (amt > best) { best = amt; bd = dir[u]; }
                        }
                    }
            if (best > 0) add[v] = bd * best;
        });
        for (int v = 0; v < n; v++) mv[v] += add[v];
    }

    /// <summary>How well a piece sits on this field's first shape: the mean distance from the piece's skin to that skin (by UV
    /// pairs when they line up, else to the nearest spot), or - a piece with no skin - how its cloth sits on it (cloth inside
    /// the skin counts heavily). Smaller = closer. kind: "skin" or "cloth".</summary>
    public static (double score, string kind) Fit(MdlFile piece, MdlFile shape, BodySurface? shapeSurface = null)
    {
        var skinPairs = PairByUv(piece, shape);
        int pts = 0, paired = 0; double sum = 0;
        foreach (var (ma, mb, pair) in skinPairs)
        {
            var pa = piece.Element(ma, VUsage.Position)!;
            var pb = mb >= 0 ? shape.Element(mb, VUsage.Position) : null;
            for (int v = 0; v < pair.Length; v++)
            {
                pts++;
                if (pair[v] < 0 || pb == null) continue;
                paired++;
                sum += (V3(piece.ReadVec(ma, pa, v)) - V3(shape.ReadVec(mb, pb, pair[v]))).Length();
            }
        }
        if (pts > 0 && paired >= pts / 2) return (sum / paired, "skin");
        var surf = shapeSurface;
        if (surf == null)
        {
            surf = new BodySurface();
            surf.Add(shape, "shape", (_, mat, n) => n > 0 && BodySurface.IsSkinMaterial(mat));
            surf.Build();
        }
        if (surf.Empty) return (double.MaxValue, "cloth");
        if (pts > 0)
        {
            // skin, but not the same UVs: the distance to the nearest spot
            double s2 = 0; int n2 = 0;
            foreach (var (ma, _, pair) in skinPairs)
            {
                var pa = piece.Element(ma, VUsage.Position)!;
                for (int v = 0; v < pair.Length; v += 3) { var (d, _, _) = surf.Nearest(V3(piece.ReadVec(ma, pa, v)), 0.2f); if (d < 0.2f) { s2 += d; n2++; } }
            }
            if (n2 > 0) return (s2 / n2, "skin");
        }
        // cloth only: within 4 cm of the skin, how far out (inside counts 20 times)
        double sc = 0; int nc = 0;
        foreach (int mi in piece.LodMeshes(0))
        {
            var pe = piece.Element(mi, VUsage.Position);
            if (pe == null) continue;
            int step = Math.Max(1, piece.Meshes[mi].VertexCount / 1500);
            for (int v = 0; v < piece.Meshes[mi].VertexCount; v += step)
            {
                var p = V3(piece.ReadVec(mi, pe, v));
                var (d, _, at, nn) = surf.NearestDetail(p, 0.04f);
                if (d > 0.04f) continue;
                float sd = Vector3.Dot(p - at, nn);
                sc += sd < 0 ? -sd * 20 : sd; nc++;
            }
        }
        return (nc > 0 ? sc / nc : double.MaxValue, "cloth");
    }
}

/// <summary>A body's skin as a map from its texture to the body: where any spot of the skin texture sits on this shape.
/// Bodies of one family (TBSE, TBSE-X, W25, Q25; or Bibo+, YAB, Rue) are different meshes that wear the same texture, so
/// this is what tells how one becomes the other.</summary>
public sealed class SkinMap
{
    readonly List<Vector2> _ua = new(), _ub = new(), _uc = new();
    readonly List<Vector3> _pa = new(), _pb = new(), _pc = new(), _na = new(), _nb = new(), _nc = new();
    readonly Dictionary<(int, int), List<int>> _cells = new();
    const float Cell = 1f / 256f;
    public int Triangles => _ua.Count;

    static (int, int) CellOf(Vector2 u) => ((int)MathF.Floor(u.X / Cell), (int)MathF.Floor(u.Y / Cell));

    public static SkinMap Of(params MdlFile[] models)
    {
        var m = new SkinMap();
        foreach (var mdl in models)
            foreach (int mi in mdl.LodMeshes(0))
            {
                var me = mdl.Meshes[mi];
                string mat = me.MaterialIndex < mdl.MaterialNames.Count ? mdl.MaterialNames[me.MaterialIndex] : "";
                if (me.VertexCount == 0 || !BodySurface.IsSkinMaterial(mat)) continue;
                var pe = mdl.Element(mi, VUsage.Position); var ue = mdl.Element(mi, VUsage.UV); var ne = mdl.Element(mi, VUsage.Normal);
                if (pe == null || ue == null) continue;
                var P = new Vector3[me.VertexCount]; var U = new Vector2[me.VertexCount]; var N = new Vector3[me.VertexCount];
                for (int v = 0; v < me.VertexCount; v++)
                {
                    var p = mdl.ReadVec(mi, pe, v); P[v] = new Vector3(p.X, p.Y, p.Z);
                    var u = mdl.ReadVec(mi, ue, v); U[v] = new Vector2(u.X, u.Y);
                    if (ne != null)
                    {
                        var n4 = mdl.ReadVec(mi, ne, v);
                        var n = ne.Type == 8 ? new Vector3(n4.X, n4.Y, n4.Z) * 2 - Vector3.One : new Vector3(n4.X, n4.Y, n4.Z);
                        N[v] = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
                    }
                    else N[v] = Vector3.UnitY;
                }
                var idx = mdl.ReadIndices(mi);
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                    if (a >= P.Length || b >= P.Length || c >= P.Length) continue;
                    m.Add(U[a], U[b], U[c], P[a], P[b], P[c], N[a], N[b], N[c]);
                }
            }
        return m;
    }

    public void Add(Vector2 ua, Vector2 ub, Vector2 uc, Vector3 pa, Vector3 pb, Vector3 pc, Vector3 na, Vector3 nb, Vector3 nc)
    {
        float area = (ub.X - ua.X) * (uc.Y - ua.Y) - (uc.X - ua.X) * (ub.Y - ua.Y);
        if (MathF.Abs(area) < 1e-12f) return;       // no room on the texture: nothing can be looked up in it
        // a texture repeats: W25 keeps its skin one whole tile below TBSE's (v from -1 to 0, not 0 to 1) and shows the
        // very same picture. Every triangle is kept in the tile from 0 to 1, whole (by its middle - one that crosses the
        // tile's edge stays in one piece).
        var mid = (ua + ub + uc) / 3f;
        var shift = new Vector2(MathF.Floor(mid.X), MathF.Floor(mid.Y));
        ua -= shift; ub -= shift; uc -= shift;
        int id = _ua.Count;
        _ua.Add(ua); _ub.Add(ub); _uc.Add(uc); _pa.Add(pa); _pb.Add(pb); _pc.Add(pc); _na.Add(na); _nb.Add(nb); _nc.Add(nc);
        var lo = Vector2.Min(ua, Vector2.Min(ub, uc)); var hi = Vector2.Max(ua, Vector2.Max(ub, uc));
        var (x0, y0) = CellOf(lo); var (x1, y1) = CellOf(hi);
        if (x1 - x0 > 64 || y1 - y0 > 64) { x1 = Math.Min(x1, x0 + 64); y1 = Math.Min(y1, y0 + 64); }
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                if (!_cells.TryGetValue((x, y), out var l)) _cells[(x, y)] = l = new List<int>();
                l.Add(id);
            }
    }

    /// <summary>Where the spot uv of the skin texture is on this body. Mirrored halves share their texture, so of several
    /// spots the one nearest to <paramref name="near"/> (the same point on the other body) is meant. A spot just outside
    /// the skin's edge (a seam cut a hair differently) takes the edge. False: this body has no skin there.</summary>
    public bool Find(Vector2 uv, Vector3 near, out Vector3 pos, out Vector3 normal)
    {
        uv -= new Vector2(MathF.Floor(uv.X), MathF.Floor(uv.Y));      // the same spot of the picture, in the tile from 0 to 1
        if (FindIn(uv, near, out pos, out normal)) return true;
        // a triangle crossing the tile's edge is kept whole, so part of it lies just outside the tile
        const float m = 0.15f;
        if (uv.X < m && FindIn(uv + Vector2.UnitX, near, out pos, out normal)) return true;
        if (uv.X > 1 - m && FindIn(uv - Vector2.UnitX, near, out pos, out normal)) return true;
        if (uv.Y < m && FindIn(uv + Vector2.UnitY, near, out pos, out normal)) return true;
        if (uv.Y > 1 - m && FindIn(uv - Vector2.UnitY, near, out pos, out normal)) return true;
        return false;
    }

    bool FindIn(Vector2 uv, Vector3 near, out Vector3 pos, out Vector3 normal)
    {
        pos = default; normal = Vector3.UnitY;
        float best = float.MaxValue; bool found = false;
        var (cx, cy) = CellOf(uv);
        if (_cells.TryGetValue((cx, cy), out var here))
            foreach (int t in here)
            {
                if (!Bary(t, uv, out float w0, out float w1, out float w2)) continue;
                const float e = -1e-4f;
                if (w0 < e || w1 < e || w2 < e) continue;
                var q = _pa[t] * w0 + _pb[t] * w1 + _pc[t] * w2;
                float d = (q - near).LengthSquared();
                if (d < best) { best = d; pos = q; normal = Norm(_na[t] * w0 + _nb[t] * w1 + _nc[t] * w2); found = true; }
            }
        if (found) return true;
        // just past an edge: the nearest spot of the texture within a few texels, then nearest on the body among those
        float bestUv = Edge * Edge;
        for (int x = cx - 1; x <= cx + 1; x++)
            for (int y = cy - 1; y <= cy + 1; y++)
            {
                if (!_cells.TryGetValue((x, y), out var l)) continue;
                foreach (int t in l)
                {
                    var (w0, w1, w2) = Closest(t, uv);
                    var u = _ua[t] * w0 + _ub[t] * w1 + _uc[t] * w2;
                    float du = (u - uv).LengthSquared();
                    if (du > Edge * Edge) continue;
                    var q = _pa[t] * w0 + _pb[t] * w1 + _pc[t] * w2;
                    float d = (q - near).LengthSquared();
                    // nearer on the texture wins; of two equally near (the mirrored halves), nearer on the body
                    if (du < bestUv - 1e-9f || (MathF.Abs(du - bestUv) <= 1e-9f && d < best) || !found)
                    { bestUv = du; best = d; pos = q; normal = Norm(_na[t] * w0 + _nb[t] * w1 + _nc[t] * w2); found = true; }
                }
            }
        return found;
    }

    /// <summary>How far past the skin's edge on the texture a spot may be and still take the edge (about 3 texels of a 1024 map).</summary>
    public const float Edge = 0.003f;

    static Vector3 Norm(Vector3 n) => n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;

    bool Bary(int t, Vector2 u, out float w0, out float w1, out float w2)
    {
        var a = _ua[t]; var b = _ub[t]; var c = _uc[t];
        float d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        w0 = w1 = w2 = 0;
        if (MathF.Abs(d) < 1e-12f) return false;
        w1 = ((u.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (u.Y - a.Y)) / d;
        w2 = ((b.X - a.X) * (u.Y - a.Y) - (u.X - a.X) * (b.Y - a.Y)) / d;
        w0 = 1 - w1 - w2;
        return true;
    }

    /// <summary>The weights of the triangle's point nearest to u on the texture (inside: u itself).</summary>
    (float, float, float) Closest(int t, Vector2 u)
    {
        if (Bary(t, u, out float w0, out float w1, out float w2) && w0 >= 0 && w1 >= 0 && w2 >= 0) return (w0, w1, w2);
        var a = _ua[t]; var b = _ub[t]; var c = _uc[t];
        (float, float, float) bestW = (1, 0, 0); float best = float.MaxValue;
        void Seg(Vector2 p, Vector2 q, int which)
        {
            var pq = q - p; float len = pq.LengthSquared();
            float s = len < 1e-18f ? 0 : Math.Clamp(Vector2.Dot(u - p, pq) / len, 0f, 1f);
            float d = (p + pq * s - u).LengthSquared();
            if (d >= best) return;
            best = d;
            bestW = which == 0 ? (1 - s, s, 0) : which == 1 ? (0, 1 - s, s) : (s, 0, 1 - s);
        }
        Seg(a, b, 0); Seg(b, c, 1); Seg(c, a, 2);
        return bestW;
    }
}

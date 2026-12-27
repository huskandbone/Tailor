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
    /// <summary>0.2.77: the body it's a shape of ("Bibo+", "Q25"), as the lists call it.</summary>
    public string Body { get; init; } = "";
    /// <summary>What a piece's settings store for this shape: the model path in the worn body mod (as before 0.2.0), or
    /// "pack folder|model path" for a shape of another pack.</summary>
    public string Key => Mod.Length == 0 ? RelPath : Mod + "|" + RelPath;
    /// <summary>"SFW M (Neobelly)", "SFW Hazelnut L (Default Hazelnut)", "Gen A Medium (Default)"; another pack's: "Torso · Q25 - W25 (Body)".</summary>
    public string Label => Body.Length > 0 && Mod.Length > 0 ? (Generic ? Body : Body + " " + Shape) : Mod.Length > 0 ? (Generic ? SizeOptions.Short(Mod) : $"{Name} - {SizeOptions.Short(Mod)}") : Section.Length > 0 ? $"{Name} ({Section})" : Name;
    /// <summary>The shape's own name, with its section when it has one: "SFW M (Neobelly)".</summary>
    public string Shape => Section.Length > 0 ? $"{Name} ({Section})" : Name;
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
    /// <summary>A word that names no body or shape ("SFW", "Torso", "Type").</summary>
    public static bool IsPlain(string word) => Plain.Contains(word);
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
            if (me.VertexCount == 0 || BodySurface.IsSkin(piece, mi)) continue;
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
        && BodySurface.IsSkin(m, mi));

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
            // 0.2.76: one mesh in two shapes mostly keeps its points in order too. Then a point's own number says which of several
            // on one spot of the texture it is (a layer tucked under the skin, a mirrored half), however far the shape moved it.
            static bool[] Drawn(MdlFile m, int mi)
            {
                var d = new bool[m.Meshes[mi].VertexCount];
                foreach (var i in m.ReadIndices(mi)) if (i < d.Length) d[i] = true;
                return d;
            }
            var drawnA = Drawn(a, ma); var drawnB = Drawn(b, mb);
            int same = 0, sameOrder = 0;
            for (int v = 0; v < pair.Length; v++)
                if (map.TryGetValue(UvKey(a.ReadVec(ma, ua, v)), out var l0)) { same++; if (l0.Contains(v)) sameOrder++; }
            bool inOrder = a.Meshes[ma].VertexCount == b.Meshes[mb].VertexCount && same > 0 && sameOrder > same * 0.98f;
            for (int v = 0; v < pair.Length; v++)
            {
                if (!map.TryGetValue(UvKey(a.ReadVec(ma, ua, v)), out var l)) continue;
                if (l.Count == 1) { pair[v] = l[0]; continue; }
                if (inOrder && l.Contains(v)) { pair[v] = v; continue; }
                // skin you see goes with skin you see, a shape-key copy (drawn in boots, under a belt) with a copy
                bool alike = l.Any(j => drawnB[j] == drawnA[v]);
                var p = V3(a.ReadVec(ma, pa, v));
                float best = float.MaxValue;
                foreach (int j in l)
                {
                    if (alike && drawnB[j] != drawnA[v]) continue;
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
        f.Source.Add(from, "from", BodySurface.SkinOf(from));
        // skin tucked under other skin on the first body keeps its depth under it: it moves as the outer skin over it does
        var under = new bool[f.Source.P.Count];
        var fromMap = SkinMap.Of(from); var fromTucked = fromMap.Tucked();
        var overIt = new Dictionary<int, Vector3>();      // a tucked point: the outer skin over it
        if (fromTucked.Count > 0)
        {
            var part = new BodySurface();
            part.Add(from, "outer", BodySurface.SkinOf(from), (sl, t) => !fromTucked.Contains((0, sl, t)));
            var outer = new HashSet<int>(); foreach (var (a, b, c) in part.Tris) { outer.Add(a); outer.Add(b); outer.Add(c); }
            foreach (var (a, b, c) in f.Source.Tris) foreach (int i in new[] { a, b, c }) under[i] = !outer.Contains(i);
        }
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
                    var spot = new Vector2(uv.X, uv.Y); var at = p;
                    if (under[move.Count] && fromMap.Find(spot, p, out var top, out _)) { at = top; overIt[move.Count] = top; }
                    if (map.Find(spot, at, out var q, out var qn))
                    {
                        mapped.Add(move.Count);
                        move.Add(q - at); tn.Add(qn);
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
        // 0.3.2: a point out of reach, or not a number, moves nothing near it (its move spread over the whole piece)
        f._lo = new Vector3(float.MaxValue);
        for (int i = 0; i < f.Move.Length; i++) { if (Reach.Ok(f.Source.P[i])) f._lo = Vector3.Min(f._lo, f.Source.P[i]); if (!Reach.Ok(f.Source.P[i]) || !Reach.Ok(f.Move[i])) f.Move[i] = Vector3.Zero; }
        f.Used = new bool[f.Source.P.Count];
        foreach (var (ta, tb, tc) in f.Source.Tris) { f.Used[ta] = true; f.Used[tb] = true; f.Used[tc] = true; }
        f._area = new float[f.Source.P.Count];
        foreach (var (ta, tb, tc) in f.Source.Tris)
        {
            if (!Reach.Ok(f.Source.P[ta], f.Source.P[tb], f.Source.P[tc])) continue;
            float ar = Vector3.Cross(f.Source.P[tb] - f.Source.P[ta], f.Source.P[tc] - f.Source.P[ta]).Length() / 6f;
            f._area[ta] += ar; f._area[tb] += ar; f._area[tc] += ar;
        }
        for (int i = 0; i < f.Source.P.Count; i++)
        {
            if (!f.Used[i] || !Reach.Ok(f.Source.P[i])) continue;          // shape-key copies: not in the grid the cloth and the holes read from
            var c = f.CellOf(f.Source.P[i]);
            if (!f._grid.TryGetValue(c, out var l)) f._grid[c] = l = new List<int>();
            l.Add(i);
        }
        f.CheckSlips(mapped, holes, overIt, to, toOther, map ?? (toOther != null ? SkinMap.Of(to, toOther) : SkinMap.Of(to)));
        f.FillHoles(holes);
        return f;
    }

    /// <summary>0.2.6: how much farther than the other body's surface a texture match may land before it's taken as a slip.
    /// Real bodies of a family differ by a centimetre or two; a texture drawn a little differently puts points 3-7 cm off.</summary>
    public const float SlipAllowed = 0.012f;
    /// <summary>0.2.89: and this much more for each bit the two bodies are apart there. Without it a third of a much bigger bust was
    /// taken for slips and dropped onto the nearest skin: a ledge where those points met the rest. Good matches measured up to 1.3,
    /// real slips from 2.3. Where they're farther apart than NoSkinThere (flat to X-Large), good ones
    /// measured up to 2.2.</summary>
    public static float SlipPerDist = 1.5f, SlipPerFar = 2.5f;
    /// <summary>0.2.89: the most that's let through for a point that moves like a good one beside it: it may differ from that one by
    /// this many times the way between them. (Same-sized busts of two bodies are 1 cm or 2 off along the skin and next to nothing apart.)</summary>
    public static float SlipPerMost = 4f, SlipStretch = 2f, SlipAlong = 0.03f;
    /// <summary>For the tests: every texture match looked at, how far apart the bodies are there and how far off it landed (null: not kept).</summary>
    public static List<(Vector3 p, float d, float off)>? SlipLog;
    /// <summary>0.2.6: bodies of a family are within ~1.5 cm of each other; skin farther than this from the second body's skin
    /// sits where that body has none (under its underwear) and moves like the skin around it.</summary>
    public const float NoSkinThere = 0.025f;

    /// <summary>0.2.6: bodies of one family wear "the same" texture, but each pack draws it its own way in places (W25 vs
    /// TBSE: the backs of the legs and the lower back). A texture match much farther off than the second body's nearest
    /// surface is a slip: such a point goes to that surface instead, the way its neighbours do.</summary>
    void CheckSlips(List<int> mapped, List<int> holes, Dictionary<int, Vector3> overIt, MdlFile to, MdlFile? toOther, SkinMap map)
    {
        var tucked = map.Tucked();          // the second body's outer skin only: nothing is to land on a layer under it
        var target = new BodySurface();
        target.Add(to, "to", BodySurface.SkinOf(to), (sl, t) => !tucked.Contains((0, sl, t)));
        if (toOther != null) target.Add(toOther, "other", BodySurface.SkinOf(toOther), (sl, t) => !tucked.Contains((1, sl, t)));
        target.Build();
        Target = target;
        var hole = new HashSet<int>(holes);
        var look = mapped.Where(i => !hole.Contains(i) && Used[i]).ToArray(); var seen = new (float d, Vector3 at, Vector3 n, float off)[look.Length];
        Vector3 From(int i) => overIt.TryGetValue(i, out var top) ? top : Source.P[i];
        System.Threading.Tasks.Parallel.For(0, look.Length, k =>
        {
            var p = From(look[k]); var (d, _, at, nn) = target.NearestDetail(p, 0.2f); seen[k] = (d, at, nn, (p + Move[look[k]] - at).Length());
        });
        if (SlipLog != null) for (int k = 0; k < look.Length; k++) SlipLog.Add((From(look[k]), seen[k].d, seen[k].off));
        // a true partner lies on the second body's surface near its nearest spot; one farther along the surface than this landed on
        // the wrong part of a texture drawn differently. A much bigger shape carries its skin along as well as out (a bust from S
        // to X-Large: 3 cm along for 2 cm out), so the farther apart the two are, the more is let through
        var good = new bool[Move.Length]; var maybe = new bool[Move.Length];
        for (int k = 0; k < look.Length; k++)
        {
            var (d, _, _, off) = seen[k]; if (d >= 0.2f) continue;
            good[look[k]] = off <= SlipAllowed + (d > NoSkinThere ? SlipPerFar : SlipPerDist) * d; maybe[look[k]] = off <= MathF.Max(SlipAlong, SlipAllowed + SlipPerMost * d);
        }
        // and past that, one that goes along with a good one beside it: a slip jumps, skin that grew doesn't
        for (bool more = true; more;)
        {
            more = false;
            foreach (var (a, b, c) in Source.Tris) { Along(a, b); Along(b, c); Along(c, a); }
            void Along(int x, int y)
            {
                if (good[x] == good[y]) return; if (good[y]) (x, y) = (y, x);
                if (maybe[y] && (Move[x] - Move[y]).Length() <= SlipStretch * (From(x) - From(y)).Length()) { good[y] = true; more = true; }
            }
        }
        for (int k = 0; k < look.Length; k++)
        {
            int i = look[k]; if (good[i]) continue; var (d, at, nn, _) = seen[k];
            if (d > NoSkinThere)
            {
                // the second body has no skin near here at all (its underwear covers this spot): move like the skin around it
                if (Move[i].Length() > d + SlipAllowed || d >= 0.2f) { holes.Add(i); Move[i] = Vector3.Zero; Uncovered++; Mapped--; }
                continue;
            }
            Move[i] = at - From(i); ToNormal[i] = nn;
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
            var p = Source.P[holes[h]]; if (!Reach.Ok(p)) return;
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

    /// <summary>Cloth: the sphere of skin whose moves are averaged reaches this far, plus this many times the cloth's distance, up
    /// to SpreadMost (looser cloth than that: at least its own distance and SpreadBase). 0.2.76: wider the farther out the cloth
    /// sits (it was plain distance), so cloth that bridges a hollow doesn't take the shape of the hollow's floor.</summary>
    public static float SpreadBase = 0.03f, SpreadPerDist = 4f, SpreadMost = 0.08f;
    /// <summary>0.2.76: per Source point, the skin it stands for. Bodies draw some spots with many tiny faces; counted by
    /// points, those few square centimetres outvoted everything around them.</summary>
    float[] _area = Array.Empty<float>();

    /// <summary>The largest move of any skin point (how different the two shapes are).</summary>
    public float MostMove => Move.Length == 0 ? 0 : Move.Max(m => m.Length());

    /// <summary>Where a point of a piece goes, and how its surface turns. On the skin (skin parts): exactly the move of the spot
    /// under it. Cloth: the moves of the skin around it, averaged over a sphere that grows with how far out the cloth is (1.5 cm
    /// plus its distance), so cloth spanning a gap (the cleavage, between the legs) takes both sides - a cloth point never
    /// follows one breast and its neighbour the other.</summary>
    public (Vector3 move, Quaternion turn) At(Vector3 p, bool skin)
    {
        if (!Reach.Ok(p)) return (Vector3.Zero, Quaternion.Identity);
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
        float r = MathF.Max(SpreadBase + d, MathF.Min(SpreadBase + SpreadPerDist * d, SpreadMost)), r2 = r * r, inv = 1f / (0.25f * r2);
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
                        float g = MathF.Exp(-d2 * inv) * _area[i];
                        sum += Move[i] * g; sn += Source.N[i] * g; st += ToNormal[i] * g; tot += g;
                    }
                }
        if (tot <= 1e-14f)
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
        var res = new Dictionary<int, (Vector3[] move, Quaternion[] turn)>(); var at = new Dictionary<int, Vector3[]>();
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            var pe = m.Element(mi, VUsage.Position);
            int n = m.Meshes[mi].VertexCount;
            if (pe == null || n == 0) continue;
            bool skin = BodySurface.IsSkin(m, mi);
            var pts = new Vector3[n];
            for (int v = 0; v < n; v++) pts[v] = V3(m.ReadVec(mi, pe, v));
            var mv = new Vector3[n]; var tq = new Quaternion[n];
            System.Threading.Tasks.Parallel.For(0, n, new System.Threading.Tasks.ParallelOptions { CancellationToken = ct }, v =>
            {
                var (a, b) = At(pts[v], skin);
                mv[v] = a; tq[v] = b;
            });
            if (!skin && (BodySurface.IsBodyMaterial(MatOf(m, mi)) || Jewels.Is(m, mi))) KeepOutside(pts, mv);       // the body's own bits (nails, jewellery)
            res[mi] = (mv, tq); at[mi] = pts;
        }
        var jewels = Enumerable.Range(0, m.LodCount).SelectMany(l => m.LodMeshes(l)).Where(mi => res.ContainsKey(mi) && Jewels.Is(m, mi)).ToHashSet();
        for (int l = 0; l < m.LodCount && jewels.Count > 0; l++) Seat(Jewels.Pieces(m, m.LodMeshes(l).Where(jewels.Contains)), res, ct);
        for (int l = 0; l < m.LodCount; l++) ClothOver(m, m.LodMeshes(l).Where(res.ContainsKey).ToList(), at, res, ct);
        foreach (var (mi, (mv, tq)) in res) if (!jewels.Contains(mi) && !BodySurface.IsSkin(m, mi)) TurnWithFaces(m, mi, at[mi], mv, tq);
        return res;
    }

    /// <summary>0.2.77: how much of the room it was made with the cloth gets back over the new body, at most; and the least.</summary>
    public static float RoomMost = 0.0025f, RoomLeast = 0.001f, RoomSoft = 0.025f, TooDeep = 0.008f;

    /// <summary>0.2.77: the cloth of one level of detail, all its parts together, lifted off the new body wherever skin would show
    /// through (Unclip: looked for on the skin, so a nipple through the middle of a cloth triangle counts). Cloth made well inside
    /// the body (the far side of a collar) stays there.</summary>
    void ClothOver(MdlFile m, List<int> meshes, Dictionary<int, Vector3[]> at, Dictionary<int, (Vector3[] move, Quaternion[] turn)> res, CancellationToken ct)
    {
        if (Target == null || Target.Empty || Source.Empty) return;
        var P0 = new List<Vector3>(); var P = new List<Vector3>(); var N = new List<Vector3>(); var tris = new List<(int, int, int)>(); var from = new List<(int mi, int off)>();
        var was = new BodySurface(); var now = new BodySurface();
        void Skin(BodySurface s, IReadOnlyList<Vector3> p, IReadOnlyList<Vector3> n, IEnumerable<(int a, int b, int c)> t)
        {
            int off = s.P.Count; s.P.AddRange(p); s.N.AddRange(n); foreach (var (a, b, c) in t) s.Tris.Add((off + a, off + b, off + c));
            while (s.W.Count < s.P.Count) s.W.Add(NoWeights);
        }
        Skin(was, Source.P, Source.N, Source.Tris); Skin(now, Target.P, Target.N, Target.Tris);
        foreach (int mi in meshes)
        {
            var (mv, tq) = res[mi]; var p = at[mi]; var ne = m.Element(mi, VUsage.Normal); var idx = m.ReadIndices(mi);
            var nn = new Vector3[p.Length]; for (int v = 0; v < p.Length; v++) nn[v] = ne != null ? Nrm(ne, m.ReadVec(mi, ne, v)) : Vector3.UnitY;
            var t = new List<(int a, int b, int c)>();
            for (int k = 0; k + 2 < idx.Length; k += 3)
                if (idx[k] < p.Length && idx[k + 1] < p.Length && idx[k + 2] < p.Length && idx[k] != idx[k + 1] && idx[k + 1] != idx[k + 2] && idx[k] != idx[k + 2]) t.Add((idx[k], idx[k + 1], idx[k + 2]));
            var moved = p.Select((x, v) => x + mv[v]).ToArray();
            var mat = MatOf(m, mi);
            if (BodySurface.IsSkin(m, mi)) { Skin(was, p, nn, t); Skin(now, moved, nn.Select((x, v) => Vector3.Transform(x, tq[v])).ToArray(), t); continue; }
            if (BodySurface.IsBodyMaterial(mat) || Jewels.Is(m, mi)) continue;
            int off = P.Count; from.Add((mi, off)); P0.AddRange(p); P.AddRange(moved); N.AddRange(nn.Select((x, v) => Vector3.Transform(x, tq[v])));
            tris.AddRange(t.Select(x => (off + x.a, off + x.b, off + x.c)));
        }
        if (tris.Count == 0) return;
        was.Build(); now.Build(); ct.ThrowIfCancellationRequested();
        float Room(int tri, Vector3 bar)
        {
            var (a, b, c) = tris[tri]; var q = P0[a] * bar.X + P0[b] * bar.Y + P0[c] * bar.Z;
            var (d, _, on, sn) = was.NearestDetail(q, 0.05f);
            if (d >= 0.049f) return RoomMost;
            float g = Vector3.Dot(q - on, sn);
            return g < -0.003f ? float.NaN : Math.Clamp(g, RoomLeast, RoomMost);        // made well inside the body (the far side of a collar): not looked at
        }
        var sw = Times != null ? System.Diagnostics.Stopwatch.StartNew() : null; void T(string w) { if (sw != null) { lock (Times!) Times.Add((w, sw.ElapsedMilliseconds)); sw.Restart(); } }
        // neighbouring cloth moves alike first (the skin under it doesn't always: a crease, a seam of its texture)
        var even = Even(P0, P, was, tris, EvenReach);
        for (int i = 0; i < P.Count; i++) P[i] += even[i];
        T($"even {P.Count}"); var un = new Unclip(now, P, N, tris); T($"look {now.P.Count}");
        var add = un.Solve(P, RoomMost, RoomSoft, Room, big: TooDeep); T("solve");
        // studs, buckles and the like keep their shape: they go where their points went, as one
        var end = new Vector3[P.Count]; for (int i = 0; i < end.Length; i++) end[i] = P[i] + add[i];
        if (Hard) HardBits.Settle(HardBits.Find(P0, tris), P0, end, tris); T("hard bits");
        foreach (var (mi, off) in from) { var mv = res[mi].move; for (int v = 0; v < mv.Length; v++) mv[v] = end[off + v] - P0[off + v]; }
    }
    /// <summary>For the tests: off = solid bits bend with the cloth.</summary>
    public static bool Hard = true;
    static readonly Dictionary<string, float> NoWeights = new();
    /// <summary>For the tests: what each step took (null: not kept).</summary>
    public static List<(string what, long ms)>? Times;

    /// <summary>0.2.77: how far round each cloth point the moves are evened out.</summary>
    public static float EvenReach = 0.02f;

    /// <summary>What to add to each cloth point so that cloth near it, on every layer, moved nearly the same way: a lace trim stays
    /// on the cup it's sewn to and an edge keeps its line. Each point counts for the cloth it stands for; cloth over skin facing
    /// another way (the other leg, the other cup) doesn't count. A slope is fitted, not a plain mean: a mean would pull a hem,
    /// which has cloth on one side only, toward that side.</summary>
    static Vector3[] Even(List<Vector3> was, List<Vector3> now, BodySurface skin, List<(int a, int b, int c)> tris, float reach)
    {
        int count = was.Count; var res = new Vector3[count]; if (reach < 0.001f) return res;
        var area = new float[count]; var n = new Vector3[count];
        foreach (var (a, b, c) in tris) { if (!Reach.Ok(was[a], was[b], was[c])) continue; float ar = Vector3.Cross(was[b] - was[a], was[c] - was[a]).Length() / 6; area[a] += ar; area[b] += ar; area[c] += ar; }
        System.Threading.Tasks.Parallel.For(0, count, i => { var (d, _, _, sn) = skin.NearestDetail(was[i], 0.15f); n[i] = d < 0.149f ? sn : Vector3.Zero; });
        float cell = reach / 2; var grid = new Dictionary<(int, int, int), List<int>>();
        (int, int, int) C(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));
        for (int i = 0; i < count; i++) { if (area[i] <= 0) continue; var k = C(was[i]); if (!grid.TryGetValue(k, out var l)) grid[k] = l = new(); l.Add(i); }
        System.Threading.Tasks.Parallel.For(0, count, i =>
        {
            var p = was[i]; var (x, y, z) = C(p); double tot = 0, xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0; Vector3 mp = Vector3.Zero, mm = Vector3.Zero;
            var near = new List<(Vector3 d, Vector3 m, float w)>();
            for (int a = -2; a <= 2; a++) for (int b = -2; b <= 2; b++) for (int c = -2; c <= 2; c++)
                if (grid.TryGetValue((x + a, y + b, z + c), out var l))
                    foreach (int j in l)
                    {
                        var d = was[j] - p; float d2 = d.LengthSquared() / (reach * reach); if (d2 >= 1) continue;
                        float f = Vector3.Dot(n[i], n[j]); f = n[i] == Vector3.Zero || n[j] == Vector3.Zero ? 1 : Math.Clamp((f + 0.2f) / 0.8f, 0, 1); if (f <= 0) continue;
                        float w = (1 - d2) * (1 - d2) * f * area[j]; near.Add((d, now[j] - was[j], w)); tot += w; mp += d * w; mm += (now[j] - was[j]) * w;
                    }
            if (tot < 1e-14) return;
            mp /= (float)tot; mm /= (float)tot;
            // the slope of the move across the cloth here (least squares, damped where the cloth is too narrow to tell)
            Vector3 sx = default, sy = default, sz = default;
            foreach (var (d, mv, w) in near)
            {
                var q = d - mp; var e = (mv - mm) * w; xx += w * q.X * q.X; xy += w * q.X * q.Y; xz += w * q.X * q.Z; yy += w * q.Y * q.Y; yz += w * q.Y * q.Z; zz += w * q.Z * q.Z;
                sx += e * q.X; sy += e * q.Y; sz += e * q.Z;
            }
            double damp = tot * reach * reach * 0.01; xx += damp; yy += damp; zz += damp;
            double c0 = yy * zz - yz * yz, c1 = xz * yz - xy * zz, c2 = xy * yz - xz * yy, det = xx * c0 + xy * c1 + xz * c2;
            var fit = mm;
            if (det > 1e-60)
            {
                double gx = -mp.X, gy = -mp.Y, gz = -mp.Z;        // from the middle of the cloth looked at to this point
                double a0 = (c0 * gx + c1 * gy + c2 * gz) / det, a1 = (c1 * gx + (xx * zz - xz * xz) * gy + (xy * xz - xx * yz) * gz) / det, a2 = (c2 * gx + (xy * xz - xx * yz) * gy + (xx * yy - xy * xy) * gz) / det;
                fit += sx * (float)a0 + sy * (float)a1 + sz * (float)a2;
            }
            res[i] = fit - (now[i] - p);
        });
        return res;
    }

    /// <summary>0.2.76: cloth's light follows its own new shape: each point turns as the faces round it did (the skin under it may
    /// bend where the cloth bridges over). Points at one spot that were lit alike stay lit alike, so seams don't show.</summary>
    static void TurnWithFaces(MdlFile m, int mi, Vector3[] pts, Vector3[] mv, Quaternion[] tq)
    {
        var ne = m.Element(mi, VUsage.Normal);
        if (ne == null) return;
        var group = new int[pts.Length]; var ids = new Dictionary<(int, int, int, int, int, int), int>();
        for (int v = 0; v < pts.Length; v++)
        {
            var n = Nrm(ne, m.ReadVec(mi, ne, v)); var p = pts[v];
            var k = ((int)MathF.Round(p.X * 20000), (int)MathF.Round(p.Y * 20000), (int)MathF.Round(p.Z * 20000), (int)MathF.Round(n.X * 8), (int)MathF.Round(n.Y * 8), (int)MathF.Round(n.Z * 8));
            if (!ids.TryGetValue(k, out int g)) ids[k] = g = ids.Count;
            group[v] = g;
        }
        var was = new Vector3[ids.Count]; var now = new Vector3[ids.Count];
        var idx = m.ReadIndices(mi);
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if (a >= pts.Length || b >= pts.Length || c >= pts.Length || a == b || b == c || a == c) continue;
            var n0 = Vector3.Cross(pts[b] - pts[a], pts[c] - pts[a]);
            var n1 = Vector3.Cross(pts[b] + mv[b] - pts[a] - mv[a], pts[c] + mv[c] - pts[a] - mv[a]);
            // 0.2.78: no stackalloc here: in a loop it's only given back at the end, and a part of 60,000 triangles used up the
            // stack, which closes the game
            was[group[a]] += n0; was[group[b]] += n0; was[group[c]] += n0;
            now[group[a]] += n1; now[group[b]] += n1; now[group[c]] += n1;
        }
        for (int v = 0; v < pts.Length; v++)
        {
            var a = was[group[v]]; var b = now[group[v]];
            float la = a.Length(), lb = b.Length();
            // no face uses it (a shape-key copy), or its faces cancel out: as the skin under it turned
            if (la < 1e-10f || lb < 1e-10f || Vector3.Dot(a, b) < 0.3f * la * lb) continue;
            tq[v] = Turn(a, b);
        }
    }

    /// <summary>How deep in the skin the deepest of a stud goes (as Neolithe's).</summary>
    const float Sunk = 0.0006f;

    /// <summary>0.2.78: each piece of jewellery moves and turns whole, and lies as deep in the new skin as it did in the old one (moved point by
    /// point it bent, and was pushed out to lie on the skin). 0.4.0: a piece is all its parts together, whatever they're made of, and a dangle goes
    /// where the piece it hangs from goes.</summary>
    void Seat(List<Jewels.Whole> pieces, Dictionary<int, (Vector3[] move, Quaternion[] turn)> res, CancellationToken ct)
    {
        if (Target == null || Target.Empty || Source.Empty || pieces.Count == 0) return;
        var hangs = Jewels.HangsFrom(pieces, Source); var how = new HardBits.Rigid[pieces.Count];
        System.Threading.Tasks.Parallel.For(0, pieces.Count, new System.Threading.Tasks.ParallelOptions { CancellationToken = ct }, i =>
        {
            if (hangs[i] >= 0) return;
            var w = pieces[i]; how[i] = HardBits.Fit(w.P, SeatOne(w, w.At.Select((a, k) => w.P[k] + res[a.mesh].move[a.v]).ToArray()));
        });
        for (int i = 0; i < pieces.Count; i++) if (hangs[i] >= 0) how[i] = Hang(pieces[i], pieces[hangs[i]], how[hangs[i]]);
        for (int i = 0; i < pieces.Count; i++)
            for (int k = 0; k < pieces[i].P.Count; k++)
            {
                var (mi, v) = pieces[i].At[k]; res[mi].move[v] = how[i].At(pieces[i].P[k]) - pieces[i].P[k]; res[mi].turn[v] = how[i].Turn;
            }
    }

    /// <summary>A dangle goes along with what it hangs from; where the new skin is in its way, it swings out round the spot it hangs on.</summary>
    HardBits.Rigid Hang(Jewels.Whole w, Jewels.Whole from, HardBits.Rigid t)
    {
        static float Deepest(BodySurface s, IEnumerable<Vector3> p) => p.Select(q => Jewels.Depth(s, q, out _, out _)).Where(d => !float.IsNaN(d)).DefaultIfEmpty(1).Min();
        float room = MathF.Min(0, Deepest(Source, w.P)) - 0.0003f; if (Deepest(Target!, w.P.Select(t.At)) >= room) return t;
        Jewels.Gap(w.P, from.P, 0.0025f, out var on); var hook = t.At(on); Jewels.Depth(Target!, hook, out _, out var way);
        var axis = Vector3.Cross(way, Vector3.UnitY); if (axis.LengthSquared() < 1e-6f) return t; axis = Vector3.Normalize(axis);
        for (int deg = 1; deg <= 45; deg++)
            foreach (int sign in new[] { 1, -1 })
            {
                var q = Quaternion.CreateFromAxisAngle(axis, sign * deg * MathF.PI / 180); var middle = t.To;
                var swung = new HardBits.Rigid(t.From, Quaternion.Normalize(q * t.Turn), hook + Vector3.Transform(middle - hook, q));
                if (Deepest(Target!, w.P.Select(swung.At)) >= room) return swung;
            }
        return t;
    }

    /// <summary>Where a piece's points go, as one: to is where the skin round them went.</summary>
    Vector3[] SeatOne(Jewels.Whole w, Vector3[] to)
    {
        var pts = w.P;
        static float Depth(BodySurface s, Vector3 p, out Vector3 at, out Vector3 n) => Jewels.Depth(s, p, out at, out n);
        static float Low(float[] d) { var s = (float[])d.Clone(); Array.Sort(s); return s[s.Length / 20]; }
        int beside = 0; var was = pts.ToArray(); var deep = new float[was.Length];
        for (int i = 0; i < was.Length; i++)
        {
            deep[i] = Depth(Source, was[i], out var on, out _);
            if ((was[i] - on).Length() > MathF.Abs(deep[i]) + 0.003f) beside++;        // past the skin's edge: how deep it is can't be told
            if (float.IsNaN(deep[i]) || float.IsNaN(Depth(Target!, to[i], out _, out _))) return HardBits.Whole(was, to);        // not on the body: as it moved, but whole
        }
        for (int i = 0; i < was.Length; i++) to[i] = was[i] + At(was[i], false).move;
        to = HardBits.Whole(was, to);
        // made floating over the skin, or over a bra with no skin under it: moved whole, then in or out until it's as deep as a stud goes
        // (a piece Tailor put on stays as far from the skin as it was put)
        if (deep.Min() > 0 && !w.Marked || beside * 4 > was.Length)
        {
            for (int it = 0; it < 6; it++)
            {
                var g = new float[to.Length]; var way = Vector3.Zero;
                for (int i = 0; i < to.Length; i++) { g[i] = Depth(Target!, to[i], out _, out var n); if (float.IsNaN(g[i])) return to; way += n; }
                float by = -Sunk - Low(g); if (way.LengthSquared() < 1e-6f || MathF.Abs(by) < 0.00005f) break;
                way = Vector3.Normalize(way) * by; for (int i = 0; i < to.Length; i++) to[i] += way;
            }
            return to;
        }
        // every point in or out along the skin to the depth it had, and whole again, until it lies as it did: from the turn the
        // skin's points give, and from the way the skin faces over the whole bit (a nipple's points alone can tip it) - the better one
        (Vector3[] at, float off) Lay(Vector3[] p)
        {
            float off = float.MaxValue; var at = p;
            for (int it = 0; it < 12; it++)
            {
                float most = 0, sum = 0; var want = new Vector3[p.Length];
                for (int i = 0; i < p.Length; i++)
                {
                    float g = Depth(Target!, p[i], out _, out var n); if (float.IsNaN(g)) return (at, off);
                    want[i] = p[i] + n * (deep[i] - g); sum += (deep[i] - g) * (deep[i] - g);
                }
                if (sum < off) { off = sum; at = p; }
                var next = HardBits.Whole(was, want);
                for (int i = 0; i < p.Length; i++) most = MathF.Max(most, (next[i] - p[i]).Length());
                if (most < 0.00005f) break;
                p = next;
            }
            return (at, off);
        }
        Vector3 c0 = Vector3.Zero, c1 = Vector3.Zero; for (int i = 0; i < was.Length; i++) { c0 += was[i]; c1 += to[i]; } c0 /= was.Length; c1 /= was.Length;
        Vector3 Faces(BodySurface s, Vector3[] p) { var f = Vector3.Zero; foreach (var q in p) { Depth(s, q, out _, out var n); f += n; } return f; }
        var faced = Turn(Faces(Source, was), Faces(Target!, to)); var level = new Vector3[was.Length]; for (int i = 0; i < was.Length; i++) level[i] = c1 + Vector3.Transform(was[i] - c0, faced);
        var one = Lay(to); var two = Lay(level); return one.off <= two.off ? one.at : two.at;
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
            surf.Add(shape, "shape", BodySurface.SkinOf(shape));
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
    readonly Dictionary<(int, int), (int first, int last)> _cells = new(); readonly List<(int tri, int next)> _inCell = new();      // a cell: its row of triangles, in their order
    const float Cell = 1f / 256f;
    public int Triangles => _ua.Count;
    readonly List<(int model, int slot, int tri)> _from = new();
    bool[] _tucked = Array.Empty<bool>(); int _known;
    (int model, int slot, int tri) _now = (-1, -1, -1);
    readonly List<string> _variant = new();      // per triangle: the version switches its part hangs on ("atr_dv_a"), "" for none
    string _nowVariant = "";

    /// <summary>The version switches (atr_dv_a and the like) of the part a mesh's triangle is in: two parts on different ones are
    /// versions of one another, never both shown (Neolithe's two calves), so neither is under the other.</summary>
    /// <param name="until">The first of the mesh's corners from which on it may be another.</param>
    static string VariantOf(MdlFile m, int mi, int firstIndex, out int until)
    {
        until = int.MaxValue;
        var me = m.Meshes[mi]; var names = new List<string>();
        for (int k = me.SubMeshIndex; k < me.SubMeshIndex + me.SubMeshCount && k < m.Submeshes.Count; k++)
        {
            var sm = m.Submeshes[k];
            uint at = me.StartIndex + (uint)firstIndex;
            foreach (uint end in new[] { sm.IndexOffset, sm.IndexOffset + sm.IndexCount }) if (end > at) until = (int)Math.Min(until, end - me.StartIndex);
            if (at < sm.IndexOffset || at >= sm.IndexOffset + sm.IndexCount) continue;
            for (int b = 0; b < 32 && b < m.AttributeNames.Count; b++)
                if ((sm.AttributeMask & (1u << b)) != 0 && Switch.IsMatch(m.AttributeNames[b])) names.Add(m.AttributeNames[b]);
        }
        return string.Join("+", names.OrderBy(x => x, StringComparer.Ordinal));
    }
    static readonly System.Text.RegularExpressions.Regex Switch = new("^atr_[a-z]{2}_[a-j]$");

    /// <summary>0.2.76: skin tucked in under other skin. A body can keep a second layer of the same patch of skin a few
    /// millimetres inside (Bibo+'s legs have a lip under the thigh, where the knee part joins): it wears the same spot of the
    /// texture, so a look-up finds both. (model in the order given, mesh number within LOD 0, triangle).</summary>
    public HashSet<(int model, int slot, int tri)> Tucked()
    {
        var res = new HashSet<(int, int, int)>();
        for (int t = 0; t < _known; t++) if (_tucked[t]) res.Add(_from[t]);
        return res;
    }

    /// <summary>How deep under the outer skin a tucked layer is looked for.</summary>
    public const float TuckDepth = 0.02f;

    void FindTucked(bool alone)
    {
        _known = _ua.Count; if (_tucked.Length < _known) _tucked = new bool[_known]; if (alone) { for (int t = 0; t < _known; t++) Look(t); return; }
        System.Threading.Tasks.Parallel.For(0, _known, Look);
        void Look(int t)
        {
            // its middle and a spot toward each corner: one at the layer's edge is only partly covered
            _tucked[t] = Covered(t, 1 / 3f, 1 / 3f, 1 / 3f) || Covered(t, 0.8f, 0.1f, 0.1f) || Covered(t, 0.1f, 0.8f, 0.1f) || Covered(t, 0.1f, 0.1f, 0.8f);
        }
    }

    /// <summary>Whether other skin wearing the same spot of the texture lies straight over this spot of triangle t.</summary>
    bool Covered(int t, float a, float b, float c)
    {
        var uv = _ua[t] * a + _ub[t] * b + _uc[t] * c;
        if (!_cells.TryGetValue(CellOf(uv), out var here)) return false;
        var p = _pa[t] * a + _pb[t] * b + _pc[t] * c; var n = Norm(_na[t] * a + _nb[t] * b + _nc[t] * c);
        for (int e = here.first; e >= 0; e = _inCell[e].next)
        {
            int o = _inCell[e].tri; if (o == t || !Bary(o, uv, out float w0, out float w1, out float w2) || w0 < 0 || w1 < 0 || w2 < 0) continue;
            var d = _pa[o] * w0 + _pb[o] * w1 + _pc[o] * w2 - p; float len = d.Length();
            if (len < 0.0005f || len > TuckDepth) continue;
            if (_variant[t].Length > 0 && _variant[o].Length > 0 && _variant[t] != _variant[o]) continue;
            // straight out from this skin, and facing the same way: the outer layer (a mirrored half faces the other way)
            if (Vector3.Dot(d, n) < 0.5f * len || Vector3.Dot(Norm(_na[o] * w0 + _nb[o] * w1 + _nc[o] * w2), n) < 0.5f) continue;
            return true;
        }
        return false;
    }

    static (int, int) CellOf(Vector2 u) => ((int)MathF.Floor(u.X / Cell), (int)MathF.Floor(u.Y / Cell));

    public static SkinMap Of(params MdlFile[] models) { var m = new SkinMap(); m.Fill(models, false); return m; }

    Vector3[] _P = Array.Empty<Vector3>(), _N = Array.Empty<Vector3>(); Vector2[] _U = Array.Empty<Vector2>();
    /// <summary>0.4.2: these models in place of what was in it: one map for one piece after another, with nothing new to make room for.</summary>
    /// <param name="alone">On this thread only.</param>
    public void Fill(MdlFile[] models, bool alone)
    {
        var m = this; _ua.Clear(); _ub.Clear(); _uc.Clear(); _pa.Clear(); _pb.Clear(); _pc.Clear(); _na.Clear(); _nb.Clear(); _nc.Clear(); _from.Clear(); _variant.Clear(); _cells.Clear(); _inCell.Clear(); _known = 0;
        for (int model = 0; model < models.Length; model++)
        {
            var mdl = models[model]; int slot = -1;
            foreach (int mi in mdl.LodMeshes(0))
            {
                slot++;
                var me = mdl.Meshes[mi];
                if (me.VertexCount == 0 || !BodySurface.IsSkin(mdl, mi)) continue;
                var pe = mdl.Element(mi, VUsage.Position); var ue = mdl.Element(mi, VUsage.UV); var ne = mdl.Element(mi, VUsage.Normal);
                if (pe == null || ue == null) continue;
                int count = me.VertexCount; if (_P.Length < count) { _P = new Vector3[count]; _U = new Vector2[count]; _N = new Vector3[count]; } var P = _P; var U = _U; var N = _N;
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
                var idx = mdl.IndicesOf(mi); int same = 0;
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                    if (t >= same || t == 0) m._nowVariant = VariantOf(mdl, mi, t, out same);
                    if (a >= count || b >= count || c >= count) continue;
                    m._now = (model, slot, t / 3);
                    m.Add(U[a], U[b], U[c], P[a], P[b], P[c], N[a], N[b], N[c]);
                }
            }
        }
        FindTucked(alone);
    }

    public void Add(Vector2 ua, Vector2 ub, Vector2 uc, Vector3 pa, Vector3 pb, Vector3 pc, Vector3 na, Vector3 nb, Vector3 nc)
    {
        float area = (ub.X - ua.X) * (uc.Y - ua.Y) - (uc.X - ua.X) * (ub.Y - ua.Y);
        if (!(ua.Length() < 1e6f && ub.Length() < 1e6f && uc.Length() < 1e6f)) return;      // 0.3.2: not a place on a texture
        if (MathF.Abs(area) < 1e-12f) return;       // no room on the texture: nothing can be looked up in it
        // a texture repeats: W25 keeps its skin one whole tile below TBSE's (v from -1 to 0, not 0 to 1) and shows the
        // very same picture. Every triangle is kept in the tile from 0 to 1, whole (by its middle - one that crosses the
        // tile's edge stays in one piece).
        var mid = (ua + ub + uc) / 3f;
        var shift = new Vector2(MathF.Floor(mid.X), MathF.Floor(mid.Y));
        ua -= shift; ub -= shift; uc -= shift;
        int id = _ua.Count;
        _from.Add(_now); _variant.Add(_nowVariant);
        _ua.Add(ua); _ub.Add(ub); _uc.Add(uc); _pa.Add(pa); _pb.Add(pb); _pc.Add(pc); _na.Add(na); _nb.Add(nb); _nc.Add(nc);
        var lo = Vector2.Min(ua, Vector2.Min(ub, uc)); var hi = Vector2.Max(ua, Vector2.Max(ub, uc));
        var (x0, y0) = CellOf(lo); var (x1, y1) = CellOf(hi);
        if ((long)x1 - x0 > 64 || (long)y1 - y0 > 64) { x1 = Math.Min(x1, x0 + 64); y1 = Math.Min(y1, y0 + 64); }
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                ref var l = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_cells, (x, y), out bool had);
                _inCell.Add((id, -1)); int e = _inCell.Count - 1; if (had) { _inCell[l.last] = (_inCell[l.last].tri, e); l.last = e; } else l = (e, e);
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
        float best = float.MaxValue; bool found = false, tucked = false;      // the outer skin before any layer under it
        bool Under(int t) => t < _known && _tucked[t];
        var (cx, cy) = CellOf(uv);
        if (_cells.TryGetValue((cx, cy), out var here))
            for (int e1 = here.first; e1 >= 0; e1 = _inCell[e1].next)
            {
                int t = _inCell[e1].tri; if (!Bary(t, uv, out float w0, out float w1, out float w2)) continue;
                const float e = -1e-4f;
                if (w0 < e || w1 < e || w2 < e) continue;
                var q = _pa[t] * w0 + _pb[t] * w1 + _pc[t] * w2;
                float d = (q - near).LengthSquared();
                bool u = Under(t);
                if (!found || (tucked && !u) || (tucked == u && d < best)) { best = d; pos = q; normal = Norm(_na[t] * w0 + _nb[t] * w1 + _nc[t] * w2); found = true; tucked = u; }
            }
        if (found && !tucked) return true;
        // only a layer under the skin wears this spot: the outer skin may begin a hair past it (a seam), that one's meant
        bool onlyUnder = found;
        // just past an edge: the nearest spot of the texture within a few texels, then nearest on the body among those
        float bestUv = Edge * Edge;
        for (int x = cx - 1; x <= cx + 1; x++)
            for (int y = cy - 1; y <= cy + 1; y++)
            {
                if (!_cells.TryGetValue((x, y), out var l)) continue;
                for (int e1 = l.first; e1 >= 0; e1 = _inCell[e1].next)
                {
                    int t = _inCell[e1].tri; if (onlyUnder && Under(t)) continue;
                    var (w0, w1, w2) = Closest(t, uv);
                    float du = (_ua[t] * w0 + _ub[t] * w1 + _uc[t] * w2 - uv).LengthSquared();
                    if (du > Edge * Edge) continue;
                    var q = _pa[t] * w0 + _pb[t] * w1 + _pc[t] * w2;
                    float d = (q - near).LengthSquared();
                    // nearer on the texture wins; of two equally near (the mirrored halves), nearer on the body
                    if (onlyUnder && d > WayOff * WayOff) continue;
                    bool u2 = Under(t), level = MathF.Abs(du - bestUv) <= 1e-9f;      // level: the outer skin, then the nearer
                    if (!found || du < bestUv - 1e-9f || (level && (tucked && !u2 || tucked == u2 && d < best)))
                    { bestUv = du; best = d; tucked = u2; pos = q; normal = Norm(_na[t] * w0 + _nb[t] * w1 + _nc[t] * w2); found = true; }
                }
            }
        return found;
    }

    /// <summary>How far past the skin's edge on the texture a spot may be and still take the edge (about 3 texels of a 1024 map).</summary>
    public const float Edge = 0.003f;
    /// <summary>Outer skin this far off isn't the skin over a tucked layer.</summary>
    const float WayOff = 0.04f;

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

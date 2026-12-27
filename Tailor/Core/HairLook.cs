// Tailor 0.3.0 - an added hair section that keeps its own texture, matched to the hair it's added to: how light its shading and how
// strong its highlights are, over the pixels its strands really use, moved to that hair's. The drawing on the texture stays; only
// copies made for the mashup are written. Hair's colour itself is the player's own pick (the game paints it), so there's nothing to match there.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Tailor.Core;

public static class HairLook
{
    const uint Normal = 0x0C5EC1F1, Mask = 0x8A4E82B6, Colour = 0x115306BE;
    /// <summary>One material to match: its mashup parts, and how far (0 to 1) for shading and highlights.</summary>
    public sealed record Ask(IReadOnlyList<int> Meshes, float Shade, float High);
    public sealed class Level { public readonly float[] Mean = new float[4], Spread = new float[4]; public double Weight; }

    /// <summary>Changes the merge's own copies of these sections' textures. Returns what to say for each ask (starting "Matched" when it
    /// was done). get: a game path's file for a mod, as the merge was given it.</summary>
    public static string[] Match(AccessoryMerge.Result r, string gamePath, string baseMod, IReadOnlyList<Ask> asks, Func<int, string> modOf, Func<string, string, (byte[]? bytes, bool fromMod)> get, CancellationToken ct = default)
    {
        var says = new string[asks.Count]; var m = MdlFile.Read(r.Model); string MatOf(int mi) => m.Meshes[mi].MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[m.Meshes[mi].MaterialIndex] : "";
        var added = r.NewMeshes.ToHashSet(); var own = m.LodMeshes(0).Where(mi => !added.Contains(mi)).ToList();
        string main = own.GroupBy(MatOf).OrderByDescending(g => g.Sum(mi => (long)m.Meshes[mi].IndexCount)).Select(g => g.Key).FirstOrDefault() ?? "";
        MtrlFile? bm = null; try { if (main.Length > 0 && AccessoryMerge.MaterialFile(new AccessoryMerge.From(m, gamePath, own[0], baseMod), main, get) is { } b) bm = MtrlFile.Read(b); } catch (InvalidDataException) { }
        if (bm == null) { Array.Fill(says, "Not matched: this hair's own material couldn't be read."); return says; }
        var baseUse = Samples(m, own.Where(mi => MatOf(mi) == main).ToList()); var read = new Dictionary<uint, TexPixels?>();
        TexPixels? Base(uint what) { if (read.TryGetValue(what, out var t)) return t; var p = bm.TextureOf(what); var b = p.Length > 0 ? get(baseMod, p).bytes : null; return read[what] = b == null ? null : TexPixels.Read(b, ct); }
        for (int i = 0; i < asks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try { says[i] = One(asks[i]); }
            catch (InvalidDataException e) { says[i] = "Not matched: " + e.Message + "."; }
        }
        return says;

        string One(Ask a)
        {
            if (a.Meshes.Count == 0) return ""; string mat = MatOf(a.Meshes[0]); if (mat == main) return "It already wears this hair's look.";
            var tail = Regex.Match(mat, @"^/mt_c\d{4}(.*_tlr\d+\.mtrl)$", RegexOptions.IgnoreCase); var at = tail.Success ? r.Files.Keys.Where(k => Regex.IsMatch(k, @"/mt_c\d{4}" + Regex.Escape(tail.Groups[1].Value) + "$", RegexOptions.IgnoreCase)).ToList() : new();
            if (at.Count == 0) return "Not matched: it doesn't have a material of its own here."; var am = MtrlFile.Read(r.Files[at[0]]);
            bool hair = am.Shader.Equals("hair.shpk", StringComparison.OrdinalIgnoreCase), baseHair = bm.Shader.Equals("hair.shpk", StringComparison.OrdinalIgnoreCase);
            if (!am.Shader.Equals(bm.Shader, StringComparison.OrdinalIgnoreCase))
                return hair != baseHair ? $"Not matched: {(hair ? "it takes the colour you pick and this hair is painted" : "it's painted its own colour and this hair takes the colour you pick")}. Untick Keep its own colour to match them." : "Not matched: the two use different kinds of material. Untick Keep its own colour to match them.";
            var use = Samples(m, a.Meshes); if (use.Count == 0) return "Not matched: there's nothing of it left."; string mod = modOf(a.Meshes[0]);
            byte[]? Bytes(string p) => p.Length == 0 ? null : r.Files.TryGetValue(p, out var f) ? f : get(mod, p).bytes;
            TexPixels? Mine(uint what) => Bytes(am.TextureOf(what)) is { } b ? TexPixels.Read(b, ct) : null;
            var hide = hair ? Mine(Normal) : null; var baseHide = hair ? Base(Normal) : null; var re = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var put = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase); var done = new List<string>(); long size = 0;
            void Do(uint what, bool[] ch, float much, Func<Level, Level, string> say)
            {
                if (much <= 0f || Mine(what) is not { } mine || Base(what) is not { } bas) return; ct.ThrowIfCancellationRequested();
                var from = Measure(mine, hide, use); var to = Measure(bas, baseHide, baseUse); if (from.Weight <= 0 || to.Weight <= 0) return;
                while (Math.Max(mine.W, mine.H) > TexPixels.Most) mine = mine.Half(); Move(mine, from, to, ch, much, ct); string old = am.TextureOf(what); var bytes = mine.Write(Bytes(old), ct); size += bytes.Length;
                string path = r.Files.ContainsKey(old) ? old : at[0][..at[0].IndexOf("/material/", StringComparison.OrdinalIgnoreCase)] + "/texture/" + Regex.Match(mat, @"tlr\d+").Value + "_" + Path.GetFileName(old); if (path != old) re[old] = path; put[path] = bytes; done.Add(say(from, to));
            }
            static string Pc(float v) => $"{v / 2.55f:0}%";
            if (hair)
            {
                Do(Mask, new[] { true, true, true, true }, a.Shade, (f, t) => $"shine {Pc(f.Mean[0])} to {Pc(f.Mean[0] + (t.Mean[0] - f.Mean[0]) * a.Shade)}, shading {Pc(f.Mean[3])} to {Pc(f.Mean[3] + (t.Mean[3] - f.Mean[3]) * a.Shade)}");
                Do(Normal, new[] { false, false, true, false }, a.High, (f, t) => $"highlights {Pc(f.Mean[2])} to {Pc(f.Mean[2] + (t.Mean[2] - f.Mean[2]) * a.High)}");
            }
            else Do(Colour, new[] { true, true, true, false }, a.Shade, (f, t) => "its painted colour");
            if (done.Count == 0) return a.Shade <= 0f && a.High <= 0f ? "" : "Not matched: its textures couldn't be found.";
            foreach (var (p, b) in put) r.Files[p] = b; if (re.Count > 0) { am.Retexture(re); var mb = am.Write(); foreach (var k in at) r.Files[k] = mb; }
            return $"Matched: {string.Join("; ", done)} (its textures are {size / 1048576f:0.#} MB).";
        }
    }

    /// <summary>Points spread over these parts by their size, as places on the texture.</summary>
    public static List<(Vector2 uv, float w)> Samples(MdlFile m, IReadOnlyList<int> meshes)
    {
        var res = new List<(Vector2, float)>(); long all = meshes.Sum(mi => (long)m.Meshes[mi].IndexCount / 3); int each = all > 60000 ? 1 : all > 15000 ? 4 : 10;
        var bary = each == 1 ? new[] { new Vector3(1 / 3f) } : each == 4 ? new[] { new Vector3(1 / 3f), new(.7f, .15f, .15f), new(.15f, .7f, .15f), new(.15f, .15f, .7f) }
            : (from i in Enumerable.Range(0, 4) from j in Enumerable.Range(0, 4 - i) select new Vector3((i + 1 / 3f) / 4f, (j + 1 / 3f) / 4f, 1f - (i + j + 2 / 3f) / 4f)).ToArray();
        foreach (int mi in meshes)
        {
            var pe = m.Element(mi, VUsage.Position); var ue = m.Element(mi, VUsage.UV); if (pe == null || ue == null) continue; var idx = m.ReadIndices(mi); int n = m.Meshes[mi].VertexCount;
            var p = new Vector3[n]; var u = new Vector2[n]; for (int v = 0; v < n; v++) { var a = m.ReadVec(mi, pe, v); p[v] = new(a.X, a.Y, a.Z); var b = m.ReadVec(mi, ue, v); u[v] = new(b.X, b.Y); }
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int a = idx[t], b = idx[t + 1], c = idx[t + 2]; if (a >= n || b >= n || c >= n) continue; float area = Vector3.Cross(p[b] - p[a], p[c] - p[a]).Length() / 2f; if (!(area > 0f) || !float.IsFinite(area)) continue;
                foreach (var k in bary) { var q = u[a] * k.X + u[b] * k.Y + u[c] * k.Z; if (float.IsFinite(q.X + q.Y)) res.Add((q, area / bary.Length)); }
            }
        }
        return res;
    }

    static int At(TexPixels t, Vector2 uv) { float x = uv.X - MathF.Floor(uv.X), y = uv.Y - MathF.Floor(uv.Y); return 4 * (Math.Min((int)(y * t.H), t.H - 1) * t.W + Math.Min((int)(x * t.W), t.W - 1)); }

    /// <summary>How light each channel is where the strands are, and how much it varies; hide: the texture whose alpha hides hair.</summary>
    public static Level Measure(TexPixels t, TexPixels? hide, IReadOnlyList<(Vector2 uv, float w)> use)
    {
        var l = new Level(); var s = new double[4]; var q = new double[4];
        foreach (var (uv, w0) in use) { double w = hide == null ? w0 : w0 * hide.P[At(hide, uv) + 3] / 255.0; if (w <= 0) continue; int p = At(t, uv); l.Weight += w; for (int k = 0; k < 4; k++) { double v = t.P[p + k]; s[k] += w * v; q[k] += w * v * v; } }
        if (l.Weight > 0) for (int k = 0; k < 4; k++) { double a = s[k] / l.Weight; l.Mean[k] = (float)a; l.Spread[k] = (float)Math.Sqrt(Math.Max(0, q[k] / l.Weight - a * a)); }
        return l;
    }

    /// <summary>Moves the picked channels from one level to the other, much of the way.</summary>
    public static void Move(TexPixels t, Level from, Level to, IReadOnlyList<bool> channels, float much, CancellationToken ct = default)
    {
        much = Math.Clamp(much, 0f, 1f); var map = new byte[4][];
        for (int k = 0; k < 4; k++)
        {
            float f = from.Spread[k] > 0.5f ? Math.Clamp(to.Spread[k] / from.Spread[k], 0f, 2f) : 1f; map[k] = new byte[256];
            for (int v = 0; v < 256; v++) { float x = (v - from.Mean[k]) * f + to.Mean[k]; map[k][v] = channels[k] ? (byte)Math.Clamp(MathF.Round(v + (x - v) * much), 0f, 255f) : (byte)v; }
        }
        Parallel.For(0, t.H, new ParallelOptions { CancellationToken = ct }, y => { for (int p = 4 * y * t.W, e = p + 4 * t.W; p < e; p += 4) for (int k = 0; k < 4; k++) t.P[p + k] = map[k][t.P[p + k]]; });
    }
}

/// <summary>How many materials a mashup comes to, before it's made, and what to merge when it's too many.</summary>
public static class MaterialCount
{
    /// <summary>The most a model can safely have: the game's own hair never has more.</summary>
    public const int Most = 4;
    /// <summary>A section: which material it brings (mod and name), whether that's its hair (which can wear this hair's look), and whether it does.</summary>
    public sealed record Section(string Name, string Mod, string Material, bool IsHair, bool OwnLook, bool New);
    public sealed record Merge(string Material, IReadOnlyList<string> Sections, bool CanWear);

    /// <summary>have: the hair's own materials. Returns the total and the materials that could go, the ones that only need a tick first.</summary>
    public static (int total, List<Merge> merge) Of(IEnumerable<string> have, IEnumerable<Section> sections)
    {
        var own = have.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var brought = sections.Where(s => !(s.IsHair && !s.OwnLook) && s.Material.Length > 0 && !Regex.IsMatch(s.Material, @"^/mt_c\d{4}b\d{4}_", RegexOptions.IgnoreCase)).GroupBy(s => (s.Mod, s.Material)).ToList();
        return (own + brought.Count, brought.Select(g => new Merge(g.Key.Material, g.Select(s => s.Name).Distinct().ToList(), g.All(s => s.IsHair))).OrderByDescending(x => x.CanWear).ToList());
    }

    /// <summary>What to say about it ("" when it's fine).</summary>
    public static string Says(int total, IReadOnlyList<Merge> merge)
    {
        if (total <= Most) return ""; int over = total - Most; var wear = merge.Where(x => x.CanWear).ToList(); string s = $"That makes {total} materials, and a hair is only sure to show with {Most}: some of it could go missing in the game. ";
        if (wear.Count > 0) s += "Untick Keep its own colour on " + string.Join(" or ", wear.Take(Math.Max(over, 2)).Select(w => string.Join(" and ", w.Sections))) + ". ";
        if (wear.Count < over) { var rest = merge.Where(x => !x.CanWear).ToList(); s += rest.Count > 0 ? "Or leave out " + string.Join(" or ", rest.Select(w => string.Join(" and ", w.Sections))) + "." : "This hair has that many itself, so nothing added can fix it."; }
        return s.TrimEnd();
    }
}

// Tailor 0.3.0 - the ear hole closed. Hair made for a head with ears at its sides leaves a scoop round them; on a character without
// ears there (cat ears, rabbit ears, a Hrothgar, or ears a mod hides) that's a patch of bare skin. The hair just above it (or
// behind it) is copied and turned down over it, round the head, so it keeps its curve: its edges go under the hair round the hole,
// its middle is drawn smoothly between them. It wears the same material and rides the same bones as the hair it's copied from, and
// no hair that's there already is moved.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace Tailor.Core;

public sealed class EarCoverSettings
{
    public bool On;
    public bool Left = true, Right = true;
    /// <summary>How far from the ear's spot a hole is looked for (metres).</summary>
    public float Size = 0.045f;
    /// <summary>How far the middle stands out (metres): 0 lies in line with the hair round it, more clears an ear under it.</summary>
    public float Lift;
    /// <summary>The ears' spot moved up (metres), when the hole is somewhere else.</summary>
    public float Up;
    public EarCoverSettings Clone() => (EarCoverSettings)MemberwiseClone();
    public string Key => $"{On}|{Left}|{Right}|{Size}|{Lift}|{Up}";
}

public static class EarCover
{
    public const float SizeMin = 0.02f, SizeMax = 0.07f, LiftMax = 0.02f, UpMax = 0.04f;

    /// <summary>One side's cover: a copy of the hair with those strands moved, and which of its triangles they are.</summary>
    public sealed class Patch
    {
        public MdlFile Model = null!; public int Mesh, Part, Side; public int[] Tris = Array.Empty<int>(); public string[] Attributes = Array.Empty<string>();
    }
    public sealed class Hole { public int Side; public float Area, Left; public string Says = ""; public bool Found, Closed; }
    public sealed class Result { public readonly List<Patch> Patches = new(); public readonly List<Hole> Holes = new(); public string Says => string.Join(" ", Holes.Where(h => h.Says.Length > 0).Select(h => h.Says)); }

    /// <summary>What to know about this race before covering ("" nothing).</summary>
    public static string RaceNote(string race) => race switch
    {
        "c1301" or "c1401" => "An Au Ra's horns come out right there: the cover lies round and under them, so look closely before you save.",
        "c0701" or "c0801" or "c1501" or "c1601" or "c1701" or "c1801" => "This character's ears are on top of the head, so a hole at the side shows skin.",
        "" => "",
        _ => "This character has ears there. Use the cover when a mod hides them; if they show, raise Stand out until they're under it.",
    };

    /// <summary>Where ears sit at the side of the head: the ear bones when they're there (Elezen, Lalafell; every other race's are up
    /// on top, for cat ears), else that same spot told from the head bone, else from the hair's top.</summary>
    public static Vector3 SpotOf(MdlFile hair, HairRig? rig)
    {
        if (rig is { KaoKnown: true, ToRig: null } && Good(rig.KaoRest.Translation + Vector3.UnitX * 0.07f))
        {
            var kao = rig.KaoRest.Translation; var l = rig.BodyRest.TryGetValue("j_mimi_l", out var b) ? b.Translation : rig.Bones.TryGetValue("j_mimi_l", out var bone) ? bone.Head : default;
            if (Good(l) && l.Y - kao.Y is > -0.03f and < 0.05f && MathF.Abs(l.Z - kao.Z) < 0.05f) return l;
            float size = rig.Bones.TryGetValue("j_kami_f_l", out var k) && MathF.Abs(k.Head.X) is var x and > 0.03f ? Math.Clamp(x / 0.071f, 0.8f, 1.6f) : 1f;
            return kao + new Vector3(0.06f - kao.X, 0.035f, -0.018f) * size;
        }
        var h = HairMashup.HeadOf(hair); return new Vector3(0.07f, h.Y - 0.03f, h.Z + 0.01f);
    }
    static bool Good(Vector3 p) => float.IsFinite(p.X + p.Y + p.Z) && MathF.Abs(p.X) is > 0.02f and < 0.3f;

    sealed class Sheet { public int Mesh, Part; public Vector3[] P = Array.Empty<Vector3>(); public ushort[] Idx = Array.Empty<ushort>(); public bool Hair; }

    const float Layer = 0.010f, TooFar = 0.025f, Under = 0.0015f, Bump = 10f;            // one layer's thickness; how far its edges go under; cells to full height
    const float Face = 0.022f;                                         // no further in front of the ear than this (metres)
    const int Edge = 6;                                                 // cells its edges reach under the hair round the hole

    public static Result Make(MdlFile hair, EarCoverSettings s, Vector3 ear, CancellationToken ct = default)
    {
        var res = new Result(); var sheets = new List<Sheet>(); int part = 0; string main = AccessoryMerge.MainMaterial(hair);
        foreach (int mi in hair.LodMeshes(0))
        {
            int no = part++; var pe = hair.Element(mi, VUsage.Position); var me = hair.Meshes[mi]; if (pe == null) continue;
            var attrs = AttributesOf(hair, mi); if (attrs.Contains("atr_top")) continue;       // cat ears: they aren't hair
            var p = new Vector3[me.VertexCount]; for (int v = 0; v < p.Length; v++) { var q = hair.ReadVec(mi, pe, v); p[v] = new Vector3(q.X, q.Y, q.Z); if (!float.IsFinite(q.X + q.Y + q.Z)) p[v] = new Vector3(0, -10, 0); }
            string mat = me.MaterialIndex < hair.MaterialNames.Count ? hair.MaterialNames[me.MaterialIndex] : "";
            sheets.Add(new Sheet { Mesh = mi, Part = no, P = p, Idx = hair.ReadIndices(mi), Hair = mat == main });
        }
        foreach (int side in new[] { 1, -1 })
        {
            if (side > 0 ? !s.Left : !s.Right) continue;
            ct.ThrowIfCancellationRequested();
            var hole = new Hole { Side = side }; res.Holes.Add(hole); One(hair, sheets, s, ear, side, hole, res, ct);
        }
        return res;
    }

    static string[] AttributesOf(MdlFile m, int mesh)
    {
        var me = m.Meshes[mesh]; return Enumerable.Range(me.SubMeshIndex, me.SubMeshCount).Where(i => i < m.Submeshes.Count).SelectMany(i => m.AttributesOf(m.Submeshes[i].AttributeMask)).Distinct().ToArray();
    }

    static void One(MdlFile hair, List<Sheet> sheets, EarCoverSettings s, Vector3 ear, int side, Hole hole, Result res, CancellationToken ct)
    {
        string where = side > 0 ? "Left" : "Right"; float rEar = MathF.Abs(ear.X);
        var g = new HeadGrid(new Vector3(0, ear.Y + s.Up, ear.Z), new Vector3(side, 0, 0)); int H = g.Half;
        // hair well off the head (a lock hanging in front of the ear) doesn't close the hole under it: it sways
        float from = rEar * 0.5f, to = rEar * 1.3f + 0.035f;
        foreach (var sh in sheets) Each(sh, (a, b, c, _) => g.Put(a, b, c, from, to));
        float scale = rEar + 0.01f, cm = scale * HeadGrid.Cell; int reach = Math.Min(H - Edge - 4, (int)(Math.Clamp(s.Size, SizeMin, SizeMax) / cm));
        // open, and closed in by hair on most sides: a hole. Hair that simply stops above the ear has nothing to close against.
        var isHole = new bool[g.Near.Length]; int open = 0, holes = 0; float far = reach * 1.1f; int face = -MathF.Sign(Vector3.Dot(g.Across, Vector3.UnitZ)), front = (int)(Face / cm);
        var rays = Enumerable.Range(0, 24).Select(i => (MathF.Cos(i * MathF.PI / 12f), MathF.Sin(i * MathF.PI / 12f))).ToArray();
        for (int y = -reach; y <= reach; y++)
            for (int x = -reach; x <= reach; x++)
            {
                if (x * x + y * y > reach * reach || -x * face > front || !g.Open(x, y)) continue;      // (further forward it's the face)
                open++; int hit = 0;
                foreach (var (dx, dy) in rays) for (float t = 1; t <= far; t += 1f) if (g.In((int)MathF.Round(x + dx * t), (int)MathF.Round(y + dy * t)) && !g.Open((int)MathF.Round(x + dx * t), (int)MathF.Round(y + dy * t))) { hit++; break; }
                if (hit >= 17) { isHole[g.At(x, y)] = true; holes++; }
            }
        float cell2 = cm * cm * 1e4f; hole.Area = holes * cell2;
        if (hole.Area < 0.25f)
        {
            hole.Says = open * cell2 < 0.25f ? $"{where}: no hole there." : $"{where}: the hair doesn't come round the ear there, so there's nothing to close it against. Hair that stops above the ears stays as it is.";
            return;
        }
        hole.Found = true;
        // where the cover goes: the hole, and a rim under the hair round it
        var goes = (bool[])isHole.Clone(); var deepIn = Distance(g, isHole);
        for (int k = 0; k < Edge; k++) { var n = (bool[])goes.Clone(); for (int y = -H + 1; y < H; y++) for (int x = -H + 1; x < H; x++) if (!goes[g.At(x, y)]) foreach (var (dx, dy) in HeadGrid.Four) if (goes[g.At(x + dx, y + dy)]) { n[g.At(x, y)] = true; break; } goes = n; }
        var cells = new List<(int x, int y)>(); for (int y = -H; y <= H; y++) for (int x = -H; x <= H; x++) if (goes[g.At(x, y)]) cells.Add((x, y));
        var skin = g.Skin(g.Near, 160, ct);

        // where to copy from: straight above first, then further back; the nearest places with hair all over, then the one of them that
        // leaves the least open once it's laid
        var from1 = new List<(float score, Sheet sh, int mx, int my, HeadGrid own)>(); int back = -MathF.Sign(Vector3.Dot(g.Across, Vector3.UnitZ));
        foreach (var sh in sheets.Where(x => x.Hair))
        {
            ct.ThrowIfCancellationRequested();
            var own = new HeadGrid(g.Mid, g.Out, H); Each(sh, (a, b, c, _) => own.Put(a, b, c, from, to));
            foreach (float deg in new[] { 0f, 20f, 40f, 65f, 90f })
                for (int d = 6; d <= 64; d += 2)
                {
                    int mx = back * (int)MathF.Round(MathF.Sin(deg * MathF.PI / 180f) * d), my = (int)MathF.Round(MathF.Cos(deg * MathF.PI / 180f) * d); int full = 0;
                    foreach (var (x, y) in cells) if (!own.Open(x + mx, y + my)) full++;
                    float part = full / (float)cells.Count; if (part >= 0.6f) from1.Add((part * 100f - d * 0.12f - deg * 0.05f, sh, mx, my, own));
                }
        }
        Laid? best = null; var unders = new Dictionary<HeadGrid, float[]>();
        foreach (var (score, sh, mx, my, own) in from1.OrderByDescending(x => x.score).Take(12))
        {
            ct.ThrowIfCancellationRequested();
            if (!unders.TryGetValue(own, out var under)) unders[own] = under = own.Skin(own.Near, 60, ct);
            var laid = Lay(g, sh, mx, my, under, skin, goes, deepIn, Math.Clamp(s.Lift, 0f, LiftMax)); if (laid.Tris.Count == 0) continue;
            var after = new HeadGrid(g.Mid, g.Out, H); foreach (int t in laid.Tris) after.Put(laid.P[sh.Idx[3 * t]].p, laid.P[sh.Idx[3 * t + 1]].p, laid.P[sh.Idx[3 * t + 2]].p, 0, 1f);
            foreach (var (x, y) in cells) if (isHole[g.At(x, y)] && after.Open(x, y)) laid.Left++;
            laid.Score = laid.Left - score * 0.02f * holes / 100f; if (best == null || laid.Score < best.Score) best = laid;
        }
        if (best == null || best.Left > holes * 0.5f) { hole.Says = $"{where}: a hole of {hole.Area:0.0} cm², but there isn't enough hair above or behind it to copy from."; return; }
        var from2 = best.From; var copy = MdlFile.Read(hair.Write()); var pe = copy.Element(from2.Mesh, VUsage.Position)!;
        var dirs = copy.Meshes[from2.Mesh].Elements.Where(e => e.Usage is (byte)VUsage.Normal or (byte)VUsage.Flow or (byte)VUsage.Binormal).ToList();
        foreach (var (v, (np, x, y, u, w)) in best.P)
        {
            var o = copy.ReadVec(from2.Mesh, pe, v); copy.WriteVec(from2.Mesh, pe, v, new Vector4(np, o.W));
            var (d0, a0, u0) = g.Frame(x, y); var (d1, a1, u1) = g.Frame(u, w);
            foreach (var e in dirs)
            {
                var q = copy.ReadVec(from2.Mesh, e, v); bool packed = e.Type == 8; var n = new Vector3(q.X, q.Y, q.Z); if (packed) n = n * 2f - Vector3.One; if (n.LengthSquared() < 1e-9f) continue;
                n = d1 * Vector3.Dot(n, d0) + a1 * Vector3.Dot(n, a0) + u1 * Vector3.Dot(n, u0); n = Vector3.Normalize(n); if (packed) n = (n + Vector3.One) / 2f;
                copy.WriteVec(from2.Mesh, e, v, new Vector4(n, q.W));
            }
        }
        hole.Left = best.Left * cell2; hole.Closed = hole.Left < 0.1f * hole.Area + 0.05f;
        hole.Says = hole.Closed ? $"{where}: a hole of {hole.Area:0.0} cm² closed." : $"{where}: a hole of {hole.Area:0.0} cm², {hole.Left:0.0} cm² of it still open.";
        res.Patches.Add(new Patch { Model = copy, Mesh = from2.Mesh, Part = from2.Part, Side = side, Tris = best.Tris.ToArray(), Attributes = AttributesOf(hair, from2.Mesh) });
    }

    sealed class Laid { public Sheet From = null!; public readonly SortedSet<int> Tris = new(); public readonly Dictionary<int, (Vector3 p, float x, float y, float u, float w)> P = new(); public int Left; public float Score; }

    /// <summary>The strands next to the head that land on the hole when the hair is turned that far, laid there: along the skin drawn
    /// between its edges (skin), keeping their own height over what they lay on (under), their edges beneath the hair round it.</summary>
    static Laid Lay(HeadGrid g, Sheet sh, int mx, int my, float[] under, float[] skin, bool[] goes, float[] deepIn, float lift)
    {
        var l = new Laid { From = sh };
        Each(sh, (a, b, c, t) =>
        {
            foreach (var p in new[] { a, b, c }) { var (x, y, r) = g.To(p); if (r - g.Read(under, x, y) > TooFar) return; }
            bool on = false; g.Cover(a, b, c, (x, y, _) => { int u = x - mx, v = y - my; if (g.In(u, v) && goes[g.At(u, v)]) on = true; });
            if (on) l.Tris.Add(t);
        });
        foreach (int v in l.Tris.SelectMany(t => new[] { (int)sh.Idx[3 * t], sh.Idx[3 * t + 1], sh.Idx[3 * t + 2] }).Distinct())
        {
            var (x, y, r) = g.To(sh.P[v]); float u = x - mx, w = y - my;
            float inside = Math.Clamp(g.Read(deepIn, u, w), 0f, Bump), rim = 1f - Math.Clamp(inside / 3f, 0f, 1f), t = inside / Bump;
            float relief = Math.Clamp(r - g.Read(under, x, y), 0f, Layer) * (1f - rim);
            l.P[v] = (g.From(u, w, g.Read(skin, u, w) + relief - rim * Under + lift * t * t * (3f - 2f * t)), x, y, u, w);
        }
        return l;
    }

    static void Each(Sheet s, Action<Vector3, Vector3, Vector3, int> f)
    {
        for (int t = 0; 3 * t + 2 < s.Idx.Length; t++)
        {
            int a = s.Idx[3 * t], b = s.Idx[3 * t + 1], c = s.Idx[3 * t + 2];
            if (a < s.P.Length && b < s.P.Length && c < s.P.Length && a != b && b != c && a != c) f(s.P[a], s.P[b], s.P[c], t);
        }
    }

    /// <summary>How many cells inside the hole each cell is (0: outside it).</summary>
    static float[] Distance(HeadGrid g, bool[] inside)
    {
        var d = new float[inside.Length]; var q = new Queue<int>(); var seen = new bool[inside.Length];
        for (int i = 0; i < inside.Length; i++) if (!inside[i]) { q.Enqueue(i); seen[i] = true; }
        while (q.Count > 0) { int i = q.Dequeue(); int x = i % g.Side, y = i / g.Side; foreach (var (dx, dy) in HeadGrid.Four) { int a = x + dx, b = y + dy; if (a < 0 || b < 0 || a >= g.Side || b >= g.Side) continue; int j = b * g.Side + a; if (seen[j]) continue; seen[j] = true; d[j] = d[i] + 1f; q.Enqueue(j); } }
        return d;
    }
}

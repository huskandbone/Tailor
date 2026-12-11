// Tailor 0.2.4 - your hair tucked under a hat, when growing the hat isn't enough (a full hairstyle under a hat made for flat
// hair: Cocoona needs a Bucket Hat 30% bigger). The hair that pokes through is drawn in towards the middle of the head until
// it sits just inside the hat; the hair around it follows a little, so nothing tears; hair hanging below the hat's edge
// stays as it is, and no hair goes into your scalp. The tucked hair is saved as an option of the hair's own mod ("Under
// hats (Tailor)"), so it's on only when you wear that hat.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Tailor.Core;

public static class HatTuck
{
    /// <param name="Model">The tucked hair.</param>
    /// <param name="Moved">Hair points drawn in (LOD 0).</param>
    /// <param name="PokingBefore">Hair points poking through the hat before (as HatFit counts them).</param>
    /// <param name="PokingAfter">...and after.</param>
    /// <param name="MostCm">How far the hair was drawn in at most.</param>
    /// <param name="Scalp">Points pressed right down onto the scalp (within 2 mm of it): the hat is snug over the head there.</param>
    public sealed record Result(byte[] Model, int Moved, int PokingBefore, int PokingAfter, float MostCm, int Scalp);

    const int Az = 72, El = 36;
    public const float Margin = 0.003f;          // how far inside the hat the hair ends up

    static (int a, int e) Cell(Vector3 d)
    {
        float az = MathF.Atan2(d.Z, d.X), el = MathF.Asin(Math.Clamp(d.Y, -1f, 1f));
        int a = (int)((az + MathF.PI) / (2 * MathF.PI) * Az); if (a >= Az) a = Az - 1; if (a < 0) a = 0;
        int e = (int)((el + MathF.PI / 2) / MathF.PI * El); if (e >= El) e = El - 1; if (e < 0) e = 0;
        return (a, e);
    }

    /// <summary>The hair tucked under the hat. hatTris: the hat as it sits now (HatFit.Triangles with its edit). head: your
    /// race's head (HairSwap.Probe) - the hair is pressed towards it, never into it; null: towards the middle of the head.
    /// In each direction from the middle of the head the hair between the scalp and its outermost point is pressed together
    /// until it fits under the hat (layers keep their order); the amount is evened out across directions, and fades out
    /// over `band` below the hat's edge, so the hair hanging out from under it stays as it is.</summary>
    public static Result Tuck(IReadOnlyList<Vector3> hatTris, byte[] hair, HairSwap.HeadProbe? head, float margin = Margin, float band = 0.03f)
    {
        var m = MdlFile.Read(hair);
        var lod0 = HatFit.HairPoints(m, skipHidden: false);
        var before = HatFit.Measure(hatTris, HatFit.HairPoints(m, skipHidden: true), margin);
        var c = before.Centre;
        var shell = new Shell(hatTris, c);
        // the scalp's distance from the middle in each direction (0 without a head)
        var scalp = new float[Az, El];
        if (head != null)
            for (int a = 0; a < Az; a++)
                for (int e = 0; e < El; e++)
                {
                    float az = (a + 0.5f) / Az * 2 * MathF.PI - MathF.PI, el = (e + 0.5f) / El * MathF.PI - MathF.PI / 2;
                    var d = new Vector3(MathF.Cos(el) * MathF.Cos(az), MathF.Sin(el), MathF.Cos(el) * MathF.Sin(az));
                    float lo = 0.005f, hi = 0.25f;
                    if (head.Gap(c + d * hi, out _, out _) < 0) { scalp[a, e] = 0; continue; }   // no scalp that way
                    if (head.Gap(c + d * lo, out _, out _) >= 0) { scalp[a, e] = 0; continue; }  // the middle isn't inside the head
                    for (int it = 0; it < 16; it++) { float mid = (lo + hi) / 2; if (head.Gap(c + d * mid, out _, out _) < 0) lo = mid; else hi = mid; }
                    scalp[a, e] = hi + 0.001f;
                }
        float Scalp(Vector3 d) => Sample(scalp, d);                      // blended between directions: no steps
        // 1. how much each direction's hair has to be pressed together: (hat - margin - scalp) / (hair - scalp)
        var need = new float[Az, El];
        for (int a = 0; a < Az; a++) for (int e = 0; e < El; e++) need[a, e] = 1f;
        foreach (var p in lod0)
        {
            var d = p - c; float r = d.Length();
            if (r < 1e-4f) continue;
            d /= r;
            float t = shell.Outer(d, p.Y);
            if (t <= 0 || r <= t - margin) continue;
            float s0 = Scalp(d);
            if (r <= s0) continue;
            float k = Math.Clamp((t - margin - s0) / (r - s0), 0.05f, 1f);
            var (ca, ce) = Cell(d);
            need[ca, ce] = MathF.Min(need[ca, ce], k);
        }
        // 2. smooth, never less pressing than needed: each direction takes the least of its neighbours within two cells,
        //    then is averaged twice with the cells next to it (a value only comes from within two cells, so it's enough)
        var low = new float[Az, El];
        for (int a = 0; a < Az; a++)
            for (int e = 0; e < El; e++)
            {
                float v = 1f;
                for (int da = -2; da <= 2; da++) for (int de = -2; de <= 2; de++)
                {
                    int ee = e + de; if (ee < 0 || ee >= El) continue;
                    v = MathF.Min(v, need[(a + da + Az) % Az, ee]);
                }
                low[a, e] = v;
            }
        var field = low;
        for (int pass = 0; pass < 2; pass++)
        {
            var next = new float[Az, El];
            for (int a = 0; a < Az; a++)
                for (int e = 0; e < El; e++)
                {
                    float sum = 0; int n = 0;
                    for (int da = -1; da <= 1; da++) for (int de = -1; de <= 1; de++)
                    {
                        int ee = e + de; if (ee < 0 || ee >= El) continue;
                        sum += field[(a + da + Az) % Az, ee]; n++;
                    }
                    next[a, e] = sum / n;
                }
            field = next;
        }
        // 3. every point (every level of detail) pressed towards the scalp by its direction's amount; less and less below
        //    the hat's edge, not at all `band` below it
        int moved = 0, atScalp = 0; float most = 0;
        for (int mi = 0; mi < m.Meshes.Count; mi++)
        {
            int lod = m.LodOf(mi);
            var pe = m.Element(mi, VUsage.Position);
            if (lod < 0 || pe == null) continue;
            int n = m.Meshes[mi].VertexCount;
            var was = new List<Vector3>(n); var now = new Vector3[n];
            bool any = false;
            for (int v = 0; v < n; v++)
            {
                var p4 = m.ReadVec(mi, pe, v);
                var p = new Vector3(p4.X, p4.Y, p4.Z);
                was.Add(p); now[v] = p;
                var d = p - c; float r = d.Length();
                if (r < 1e-4f) continue;
                d /= r;
                float k = Sample(field, d);
                float rim = shell.Rim(d);
                float w = Math.Clamp((p.Y - (rim - band)) / band, 0f, 1f);
                k = 1f - (1f - k) * w;
                if (k >= 0.9999f) continue;
                float s0 = Scalp(d);
                if (r <= s0) continue;                                     // under the scalp already (the face, the ears)
                float r2 = s0 + (r - s0) * k;
                var q = c + d * r2;
                // the scalp between sample directions can sit a touch higher: never inside it
                if (head != null && head.Gap(q, out _, out bool sure) < 0.001f && sure)
                {
                    float lo = r2, hi = r;
                    for (int it = 0; it < 10; it++) { float mid = (lo + hi) / 2; if (head.Gap(c + d * mid, out _, out _) < 0.001f) lo = mid; else hi = mid; }
                    r2 = hi; q = c + d * r2;
                }
                if (lod == 0 && r2 - s0 < 0.002f) atScalp++;
                now[v] = q; any = true;
                if (lod == 0) { moved++; most = MathF.Max(most, r - r2); }
                m.WriteVec(mi, pe, v, new Vector4(q, p4.W));
            }
            if (any) HairSwap.TurnDirections(m, mi, was, now);
        }
        var bytes = m.Write();
        var after = HatFit.Measure(hatTris, HatFit.HairPoints(MdlFile.Read(bytes), skipHidden: true), margin * 0.5f);
        return new Result(bytes, moved, before.Poking, after.Poking, most * 100f, atScalp);
    }

    static float Sample(float[,] field, Vector3 d)
    {
        // bilinear between cell middles (wrapping round the compass)
        float az = (MathF.Atan2(d.Z, d.X) + MathF.PI) / (2 * MathF.PI) * Az - 0.5f;
        float el = (MathF.Asin(Math.Clamp(d.Y, -1f, 1f)) + MathF.PI / 2) / MathF.PI * El - 0.5f;
        int a0 = (int)MathF.Floor(az), e0 = (int)MathF.Floor(el);
        float ta = az - a0, te = el - e0;
        float F(int a, int e) => field[((a % Az) + Az) % Az, Math.Clamp(e, 0, El - 1)];
        return (F(a0, e0) * (1 - ta) + F(a0 + 1, e0) * ta) * (1 - te) + (F(a0, e0 + 1) * (1 - ta) + F(a0 + 1, e0 + 1) * ta) * te;
    }

    /// <summary>The hat seen from the middle of the head: its triangles by direction, and the height of its edge all round.</summary>
    sealed class Shell
    {
        readonly IReadOnlyList<Vector3> _t;
        readonly Vector3 _c;
        readonly List<int>?[,] _grid = new List<int>?[Az, El];
        const int Sectors = 36;
        readonly float[] _rim = new float[Sectors];

        public Shell(IReadOnlyList<Vector3> tris, Vector3 c)
        {
            _t = tris; _c = c;
            Array.Fill(_rim, float.MaxValue);
            int nt = tris.Count / 3;
            for (int t = 0; t < nt; t++)
            {
                int a0 = Az, a1 = -1, e0 = El, e1 = -1;
                for (int k = 0; k < 3; k++)
                {
                    var p = tris[t * 3 + k];
                    var d = p - c; float len = d.Length();
                    if (len < 1e-6f) { a0 = 0; a1 = Az - 1; e0 = 0; e1 = El - 1; continue; }
                    var (a, e) = Cell(d / len);
                    a0 = Math.Min(a0, a); a1 = Math.Max(a1, a); e0 = Math.Min(e0, e); e1 = Math.Max(e1, e);
                    int s = Sector(d);
                    if (p.Y < _rim[s]) _rim[s] = p.Y;
                }
                bool wrap = a1 - a0 > Az / 2 || e0 == 0 || e1 == El - 1;
                for (int a = wrap ? 0 : a0; a <= (wrap ? Az - 1 : a1); a++)
                    for (int e = e0; e <= e1; e++)
                        (_grid[a, e] ??= new List<int>()).Add(t);
            }
            for (int s = 0; s < Sectors; s++)
                if (_rim[s] == float.MaxValue)
                    for (int k = 1; k < Sectors && _rim[s] == float.MaxValue; k++)
                    {
                        float l = _rim[(s - k + Sectors) % Sectors], r = _rim[(s + k) % Sectors];
                        if (l != float.MaxValue || r != float.MaxValue) _rim[s] = MathF.Min(l, r);
                    }
        }

        static int Sector(Vector3 d)
        {
            int s = (int)((MathF.Atan2(d.Z, d.X) + MathF.PI) / (2 * MathF.PI) * Sectors);
            return Math.Clamp(s, 0, Sectors - 1);
        }

        /// <summary>The height of the hat's edge in that direction (seen from above).</summary>
        public float Rim(Vector3 d)
        {
            float x = (MathF.Atan2(d.Z, d.X) + MathF.PI) / (2 * MathF.PI) * Sectors - 0.5f;
            int s0 = (int)MathF.Floor(x); float t = x - s0;
            return _rim[((s0 % Sectors) + Sectors) % Sectors] * (1 - t) + _rim[((s0 + 1) % Sectors + Sectors) % Sectors] * t;
        }

        /// <summary>How far out the hat's outermost layer is that way (d: unit, from the middle); -1 when there's no hat that
        /// way, or the point (at height y) hangs below the hat's edge.</summary>
        public float Outer(Vector3 d, float y)
        {
            if (y <= _rim[Sector(d)] + 0.002f) return -1;
            var (a, e) = Cell(d);
            var list = _grid[a, e];
            if (list == null) return -1;
            float tmax = -1;
            foreach (int t in list)
            {
                float hit = Ray(_c, d, _t[t * 3], _t[t * 3 + 1], _t[t * 3 + 2]);
                if (hit > tmax) tmax = hit;
            }
            return tmax;
        }

        static float Ray(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
        {
            var e1 = b - a; var e2 = c - a;
            var p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-12f) return -1;
            float inv = 1f / det;
            var s = o - a;
            float u = Vector3.Dot(s, p) * inv;
            if (u < -1e-5f || u > 1 + 1e-5f) return -1;
            var q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < -1e-5f || u + v > 1 + 1e-5f) return -1;
            float t = Vector3.Dot(e2, q) * inv;
            return t > 1e-6f ? t : -1;
        }
    }

    // ---------------------------------------------------------------- saving: an option of the hair's own mod

    public const string Group = "Under hats (Tailor)", NoHat = "No hat", Folder = "tailor_tuck";

    public sealed class Plan
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);    // path in the mod -> bytes
        public readonly Dictionary<string, string> Expect = new(StringComparer.OrdinalIgnoreCase);   // path in the mod -> its sha now
        public string Option = "";
    }

    /// <summary>The files that put the tucked hair (at each of its game paths) into the hair's mod as the option "Under
    /// {hat}" of the group "Under hats (Tailor)" - made if the mod hasn't got it, its first option "No hat", above the
    /// mod's other groups so its hair wins while it's on. Tucking again under the same hat replaces that option's hair.</summary>
    public static Plan MakePlan(string modRoot, IReadOnlyList<string> gamePaths, byte[] tucked, string hat, Func<byte[], string> sha)
    {
        var plan = new Plan();
        var opts = new ModOptions(modRoot);
        string name = "Under " + Clean(hat);
        var option = opts.TailorOption(Group, NoHat, name, "Tailor tucked your hair under this hat - turn it on when you wear it.");
        string slug = Slug(hat);
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var gp in gamePaths)
        {
            string rel = $"{Folder}/{slug}/{gp}";
            plan.Files[rel] = tucked;
            changed.Add(opts.SetFile(option, gp, rel));
        }
        foreach (var f in changed)
        {
            string path = Path.Combine(modRoot, f);
            if (File.Exists(path)) plan.Expect[f] = sha(File.ReadAllBytes(path));
            plan.Files[f] = opts.Bytes(f);
        }
        plan.Option = name;
        return plan;
    }

    static string Clean(string s) => s.Replace('\n', ' ').Replace('\r', ' ').Trim();
    static string Slug(string s)
    {
        var chars = Clean(s).ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray();
        var r = new string(chars).Trim('_');
        while (r.Contains("__")) r = r.Replace("__", "_");
        return r.Length == 0 ? "hat" : r.Length > 40 ? r.Substring(0, 40) : r;
    }
}

// Tailor - Neolithe's piercings on any piece (0.2.78). Every Neolithe body shape you have installed
// carries the devkit's piercings, already lying on that shape's skin: tops the collarbone, chest, nipple and belly ones, legs
// the hip ones and (GEN A / GEN B) the two lower ones. Tailor takes them from the shape a piece fits, so they sit where they
// should; for a piece made for another women's body they are refitted to that body first, the same way clothes are.
// Nothing of Neolithe's is in Tailor: the points come from your installed mod, and their colour is the one picked there.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Tailor.Core;

public static class Piercings
{
    public const string Body = "Neolithe";
    /// <summary>The material every Neolithe body draws them with (the game turns c0201 into your own race).</summary>
    public const string MaterialPath = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_neolithe_piercings.mtrl";

    /// <summary>One of Neolithe's piercings: its name here, and the attribute the body shapes mark it with.</summary>
    public sealed record Kind(string Key, string Name, string Attr, bool Legs);

    public static readonly Kind[] All =
    {
        new("collar", "Collarbones", "atr_tv_a", false), new("collarwide", "Collarbones, wider", "atr_tv_h", false), new("chest", "Chest", "atr_tv_b", false),
        new("nipples", "Nipples", "atr_tv_c", false), new("nipplehearts", "Nipple hearts", "atr_tv_d", false), new("belly", "Belly", "atr_tv_e", false),
        new("navel", "Belly button", "atr_tv_f", false), new("navelheart", "Belly button heart", "atr_tv_g", false),
        new("hips", "Hips", "atr_dv_e", true), new("christina", "Christina", "atr_dv_f", true), new("hood", "Vertical hood", "atr_dv_g", true),
    };

    static bool IsPiercing(string mat) => mat.Contains("neolithe_piercings", StringComparison.OrdinalIgnoreCase);
    static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
    static string MatOf(MdlFile m, int mi) => m.Meshes[mi].MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[m.Meshes[mi].MaterialIndex] : "";

    /// <summary>The piercings a body shape carries: the mesh each is in, and its triangles there.</summary>
    public static List<(Kind kind, int mesh, int[] tris)> In(MdlFile shape)
    {
        var res = new List<(Kind, int, int[])>();
        foreach (int mi in shape.LodMeshes(0))
        {
            if (!IsPiercing(MatOf(shape, mi))) continue;
            var me = shape.Meshes[mi];
            for (int si = me.SubMeshIndex; si < me.SubMeshIndex + me.SubMeshCount && si < shape.Submeshes.Count; si++)
            {
                var sm = shape.Submeshes[si];
                if (sm.IndexCount < 3) continue;
                var attrs = shape.AttributesOf(sm.AttributeMask).ToList();
                if (All.FirstOrDefault(k => attrs.Contains(k.Attr)) is not { } kind || res.Any(r => r.Item1 == kind)) continue;
                res.Add((kind, mi, Enumerable.Range((int)(sm.IndexOffset - me.StartIndex) / 3, (int)sm.IndexCount / 3).ToArray()));
            }
        }
        return res;
    }

    /// <summary>One piercing as it can go on the open piece.</summary>
    public sealed class Offer
    {
        public Kind Kind = All[0];
        public string File = "", GamePath = "";          // the model it's taken from (a body shape, or that shape refitted to another body)
        public MdlFile Src = null!;
        public int Mesh; public int[] Tris = Array.Empty<int>();
        public float Under;                              // how much of it lies under the piece's cloth, 0 - 1
        public bool Has;                                 // the piece has this one already
        public bool Hidden => Under > 0.85f;
        public bool Partly => Under is > 0.3f and <= 0.85f;
    }

    /// <summary>The piercings for a piece that fits a shape (slow: off the game's frame). Its own half's first, then the other
    /// half's that lie on skin the piece draws itself (hips on a long top, a belly on high-waisted legs).</summary>
    /// <param name="shapes">Every body shape for the piece's slot (BodyFinder.Shapes).</param>
    /// <param name="cacheDir">Where shapes refitted to another body are kept.</param>
    public static List<Offer> For(MdlFile piece, string modDir, string wornRoot, IReadOnlyList<SizeOption> shapes, SizeOption fits, string gamePath,
                                  IReadOnlyList<BodyFinder.Pack> packs, string cacheDir)
    {
        var res = new List<Offer>();
        var near = new Near(piece);
        bool top = gamePath.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase);
        string FileOf(SizeOption o) => o.Mod.Length == 0 ? Path.Combine(wornRoot, o.RelPath) : Path.Combine(modDir, o.Mod, o.RelPath);

        void Half(IReadOnlyList<SizeOption> all, SizeOption target, string gp, bool legs, bool own)
        {
            var neo = all.Where(o => o.Body == Body).ToList();
            if (neo.Count == 0) return;
            // another body's shape in underwear may have no skin under it: they're placed on its bare one
            if (target.Body != Body) target = BodyFinder.Nearest(all.Where(o => o.Body == target.Body), target, dressed: false).First();
            string targetFile = FileOf(target);
            var body = MdlFile.Read(System.IO.File.ReadAllBytes(targetFile));
            var skin = new BodySurface(); skin.Add(body, "shape"); skin.Build();
            var want = All.Where(k => k.Legs == legs).ToList();
            bool isNeo = target.Body == Body;
            // the shape itself, then the bare ones most like it (an SFW shape leaves some out)
            var order = BodyFinder.Nearest(neo, target, dressed: false);
            if (isNeo) order = order.Where(o => o.Key != target.Key).Prepend(target).ToList();
            int tries = 0;
            foreach (var o in order)
            {
                if (want.Count == 0 || ++tries > 8) break;
                string file = FileOf(o);
                var m = o.Key == target.Key ? body : MdlFile.Read(System.IO.File.ReadAllBytes(file));
                if (!In(m).Any(x => want.Contains(x.kind))) continue;
                if (o.Key != target.Key && (!isNeo || RefitField.Fit(body, m).score > SameShape))
                {
                    file = Refitted(file, targetFile, cacheDir);
                    m = MdlFile.Read(System.IO.File.ReadAllBytes(file));
                }
                foreach (var (kind, mesh, tris) in In(m))
                {
                    if (!want.Contains(kind)) continue;
                    var pts = PointsOf(m, mesh, tris);
                    if (!Sits(pts, skin)) continue;                  // not made for this shape (another one may have it better)
                    want.Remove(kind);
                    if (!own && !near.OnSkin(pts)) continue;
                    res.Add(new Offer { Kind = kind, File = file, GamePath = gp, Src = m, Mesh = mesh, Tris = tris, Has = near.Has(pts), Under = near.Under(pts, skin) });
                }
            }
        }

        Half(shapes, fits, gamePath, !top, true);
        string other = gamePath[..^8] + (top ? "_dwn.mdl" : "_top.mdl");
        if (BodyFinder.OtherHalf(modDir, wornRoot, fits, gamePath, packs) is { } otherFile)
        {
            var others = BodyFinder.Shapes(modDir, wornRoot, other, packs);
            string full = Path.GetFullPath(otherFile);
            if (others.FirstOrDefault(o => string.Equals(Path.GetFullPath(FileOf(o)), full, StringComparison.OrdinalIgnoreCase)) is { } half) Half(others, half, other, top, false);
        }
        return res.OrderBy(o => Array.IndexOf(All, o.Kind)).ToList();
    }

    /// <summary>A piercing is in the skin: the middle of its points within 5 mm of it (a shape made another way there has no place for it).</summary>
    static bool Sits(List<Vector3> pts, BodySurface skin)
    {
        var d = pts.Select(p => skin.NearestDetail(p, 0.05f).dist).OrderBy(x => x).ToList();
        return d[d.Count / 2] < 0.005f && d[^1] < 0.012f;
    }

    /// <summary>Two Neolithe shapes whose skin is this close (metres, on average) are one shape; else it's refitted between them.</summary>
    public const double SameShape = 0.00005;

    static readonly object _making = new();
    /// <summary>A body shape with its piercings refitted to another shape; kept, so it's made once.</summary>
    static string Refitted(string from, string to, string cacheDir)
    {
        static string Stamp(string f) { var i = new FileInfo(f); return $"{i.FullName.ToLowerInvariant()}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"; }
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"9|{Stamp(from)}|{Stamp(to)}")))[..20].ToLowerInvariant();
        string file = Path.Combine(cacheDir, $"piercings_{key}.mdl");
        lock (_making)
        {
            if (System.IO.File.Exists(file)) return file;
            var a = System.IO.File.ReadAllBytes(from);
            var field = RefitField.Build(MdlFile.Read(a), MdlFile.Read(System.IO.File.ReadAllBytes(to)), "piercings");
            var made = GearEditor.Apply(a, new EditSettings { RefitFrom = "a", RefitTo = "b" }, null, refit: field).Bytes;
            Directory.CreateDirectory(cacheDir);
            System.IO.File.WriteAllBytes(file + ".new", made);
            System.IO.File.Move(file + ".new", file, true);
        }
        return file;
    }

    public static List<Vector3> PointsOf(MdlFile m, int mesh, int[] tris)
    {
        var idx = m.ReadIndices(mesh); var pe = m.Element(mesh, VUsage.Position)!;
        return tris.SelectMany(t => new[] { idx[3 * t], idx[3 * t + 1], idx[3 * t + 2] }).Distinct().Select(v => V3(m.ReadVec(mesh, pe, v))).ToList();
    }

    /// <summary>The open piece, for what's near a piercing: its cloth, its skin, and bits it has already.</summary>
    sealed class Near
    {
        const float Cell = 0.02f;
        readonly List<(Vector3 a, Vector3 b, Vector3 c)> _cloth = new();
        readonly Dictionary<(int, int, int), List<Vector3>> _skin = new(), _bits = new();
        static (int, int, int) At(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));

        public Near(MdlFile m)
        {
            foreach (int mi in m.LodMeshes(0))
            {
                var pe = m.Element(mi, VUsage.Position);
                if (pe == null) continue;
                string mat = MatOf(m, mi);
                var p = new Vector3[m.Meshes[mi].VertexCount];
                for (int v = 0; v < p.Length; v++) p[v] = V3(m.ReadVec(mi, pe, v));
                var to = BodySurface.IsSkinMaterial(mat) ? _skin : _bits;
                foreach (var q in p) { var k = At(q); if (!to.TryGetValue(k, out var l)) to[k] = l = new(); l.Add(q); }
                if (BodySurface.IsBodyMaterial(mat)) continue;
                var idx = m.ReadIndices(mi);
                for (int i = 0; i + 2 < idx.Length; i += 3) _cloth.Add((p[idx[i]], p[idx[i + 1]], p[idx[i + 2]]));
            }
        }

        static bool Within(Dictionary<(int, int, int), List<Vector3>> grid, Vector3 p, float r)
        {
            var (x, y, z) = At(p);
            for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) for (int k = -1; k <= 1; k++)
                if (grid.TryGetValue((x + i, y + j, z + k), out var l)) foreach (var q in l) if ((q - p).LengthSquared() < r * r) return true;
            return false;
        }

        /// <summary>The piece draws the skin the piercing sits on.</summary>
        public bool OnSkin(List<Vector3> pts) => pts.Count(p => Within(_skin, p, 0.02f)) >= pts.Count * 0.9f;
        /// <summary>The same piercing is on the piece already (nearly every point of it, within 1.5 mm).</summary>
        public bool Has(List<Vector3> pts) => pts.Count(p => Within(_bits, p, 0.0015f)) >= pts.Count * 0.9f;

        /// <summary>How much of the piercing's outside has cloth over it: from each of its points straight out from the skin, up to 4 cm.</summary>
        public float Under(List<Vector3> pts, BodySurface skin)
        {
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            foreach (var p in pts) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            lo -= new Vector3(0.04f); hi += new Vector3(0.04f);
            var cloth = _cloth.Where(t => Touches(t, lo, hi)).ToList();
            if (cloth.Count == 0) return 0;
            int outer = 0, under = 0;
            foreach (var p in pts)
            {
                var (d, _, at, n) = skin.NearestDetail(p, 0.05f);
                if (d > 0.05f || n.LengthSquared() < 0.5f || Vector3.Dot(p - at, n) < 0.0003f) continue;         // the half sunk in the skin doesn't show anyway
                outer++;
                foreach (var t in cloth) if (Hits(p, n, t, 0.04f)) { under++; break; }
            }
            return outer == 0 ? 0 : (float)under / outer;
        }

        static bool Touches((Vector3 a, Vector3 b, Vector3 c) t, Vector3 lo, Vector3 hi)
        {
            var l = Vector3.Min(t.a, Vector3.Min(t.b, t.c)); var h = Vector3.Max(t.a, Vector3.Max(t.b, t.c));
            return l.X <= hi.X && h.X >= lo.X && l.Y <= hi.Y && h.Y >= lo.Y && l.Z <= hi.Z && h.Z >= lo.Z;
        }

        static bool Hits(Vector3 o, Vector3 d, (Vector3 a, Vector3 b, Vector3 c) t, float far)
        {
            var e1 = t.b - t.a; var e2 = t.c - t.a; var q = Vector3.Cross(d, e2); float det = Vector3.Dot(e1, q);
            if (MathF.Abs(det) < 1e-14f) return false;
            var s = o - t.a; float u = Vector3.Dot(s, q) / det;
            if (u < 0 || u > 1) return false;
            var r = Vector3.Cross(s, e1); float v = Vector3.Dot(d, r) / det;
            if (v < 0 || u + v > 1) return false;
            float at = Vector3.Dot(e2, r) / det;
            return at > 0 && at < far;
        }
    }

    /// <summary>Whether a mod brings the piercings' material.</summary>
    public static bool HasLook(ModOptions mod) => mod.FileFor(MaterialPath) != null;

    /// <summary>The piercings' material and textures out of a Neolithe mod (game path -> bytes), in the colour picked there: for
    /// a piece worn while that mod is off (another body), which has to bring them itself. choices: the mod's picked options.</summary>
    public static Dictionary<string, byte[]> Look(string modRoot, IReadOnlyDictionary<string, List<string>>? choices, out string colour)
    {
        var rel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        colour = "";
        foreach (var c in new ModOptions(modRoot).Containers())
        {
            if (c.Node["Files"] is not System.Text.Json.Nodes.JsonObject files) continue;
            bool on = choices != null && choices.Any(g => g.Value.Any(o => c.Name == g.Key + ": " + o));
            foreach (var (gp0, v) in files)
            {
                string gp = gp0.Replace('\\', '/');
                if (!gp.Contains("neolithe_piercings", StringComparison.OrdinalIgnoreCase) || v == null || (rel.ContainsKey(gp) && !(on && picked.Add(gp)))) continue;
                if (on) picked.Add(gp);
                rel[gp] = v.GetValue<string>();
                if (gp.EndsWith("_index.tex", StringComparison.OrdinalIgnoreCase)) colour = c.Name[(c.Name.LastIndexOf(": ", StringComparison.Ordinal) is var i and >= 0 ? i + 2 : 0)..];
            }
        }
        var res = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (gp, r) in rel)
        {
            var f = Path.Combine(modRoot, r.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
            if (System.IO.File.Exists(f)) res[gp] = System.IO.File.ReadAllBytes(f);
        }
        return res;
    }
}

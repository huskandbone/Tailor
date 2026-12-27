// Tailor 0.4.0 - your own piercings: a stud, ring or charm out of any mod (a belly ring made for the ring slot, an earring, one piece of an outfit),
// put on a top or legs like the body's own. Taken apart into whole pieces, set into the skin at a spot facing outward, and kept in a list by where it
// came from and how it sits in the skin: never the model itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tailor.Core;

public static class OwnJewels
{
    /// <summary>A piece to pick out of a model: every part of it, whatever material. Option: all that one of the mod's options shows.</summary>
    public sealed record Piece(string Name, IReadOnlyList<Piercings.Bits> Bits, int Triangles, Vector3 Lo, Vector3 Hi, bool Option)
    {
        public string Label => $"{Name}  ({(Hi - Lo).Length() * 100:0.#} cm, {Triangles:N0} triangles)";
    }

    /// <summary>Bigger than this (metres) isn't a piece of jewellery to set in the skin.</summary>
    public const float Biggest = 0.15f;
    const int Most = 150;

    /// <summary>The pieces of a model: what shows and hides together (named after the mod's own options), else what hangs together.</summary>
    public static List<Piece> In(MdlFile m, ModOptions? mod = null)
    {
        var bits = new List<(int mesh, LooseBits.Bit b, string tags, IReadOnlyList<Vector3> pts)>();
        foreach (int mi in m.LodMeshes(0))
        {
            var pe = m.Element(mi, VUsage.Position); if (pe == null || BodySurface.IsSkin(m, mi)) continue; var me = m.Meshes[mi];
            for (int s = me.SubMeshIndex; s < me.SubMeshIndex + me.SubMeshCount && s < m.Submeshes.Count; s++)
            {
                var sm = m.Submeshes[s]; string tags = string.Join("+", m.AttributesOf(sm.AttributeMask).OrderBy(a => a, StringComparer.Ordinal));
                foreach (var b in LooseBits.Of(m, mi, Enumerable.Range((int)(sm.IndexOffset - me.StartIndex) / 3, (int)sm.IndexCount / 3)))
                    if ((b.Hi - b.Lo).Length() <= Biggest) bits.Add((mi, b, tags, b.Points.Select(v => { var q = m.ReadVec(mi, pe, v); return new Vector3(q.X, q.Y, q.Z); }).ToList()));
            }
        }
        Piece Make(string name, IEnumerable<int> of, bool option)
        {
            var l = of.Select(i => bits[i]).ToList();
            return new Piece(name, l.GroupBy(x => x.mesh).Select(g => new Piercings.Bits(g.Key, g.SelectMany(x => x.b.Tris).OrderBy(t => t).ToArray())).ToList(), l.Sum(x => x.b.Tris.Length), l.Select(x => x.b.Lo).Aggregate(Vector3.Min), l.Select(x => x.b.Hi).Aggregate(Vector3.Max), option);
        }
        var res = new List<Piece>(); var names = mod == null ? new() : OptionNames(mod);
        // what an option shows as one
        foreach (var g in Enumerable.Range(0, bits.Count).Where(i => bits[i].tags.Length > 0).GroupBy(i => bits[i].tags))
        {
            var p = Make(g.Key.Split('+').Select(t => names.GetValueOrDefault(t, "")).FirstOrDefault(n => n.Length > 0) ?? g.Key, g, true); if ((p.Hi - p.Lo).Length() <= Biggest) res.Add(p);
        }
        // and each bit that hangs together
        var one = new List<Piece>();
        foreach (var g in Jewels.Joined(bits.Select(b => b.pts).ToList(), Jewels.Touches)) { var p = Make("", g, false); if ((p.Hi - p.Lo).Length() is <= Biggest and > 0.0015f) one.Add(p); }
        if (one.Count > 0)
        {
            var lo = one.Select(p => p.Lo).Aggregate(Vector3.Min); var hi = one.Select(p => p.Hi).Aggregate(Vector3.Max); int n = 0;
            foreach (var p in one.OrderByDescending(p => p.Triangles).Take(Most)) if (!res.Any(r => Same(r, p))) res.Add(p with { Name = $"Piece {++n}: {ClothMashup.Where(p.Lo, p.Hi, lo, hi)}" });
        }
        return res;
        static bool Same(Piece a, Piece b) => a.Triangles == b.Triangles && a.Bits.Select(x => x.Mesh).OrderBy(x => x).SequenceEqual(b.Bits.Select(x => x.Mesh).OrderBy(x => x)) && (a.Lo - b.Lo).Length() < 1e-5f;
    }

    /// <summary>What a mod calls its show and hide tags: the option that turns each on, or leaves only it on.</summary>
    static Dictionary<string, string> OptionNames(ModOptions mod)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in BodyLooks.Read(mod).Styles) foreach (var l in s.Looks) foreach (var t in l.Key.Split('+')) res.TryAdd(t, l.Name);
        foreach (var c in mod.Containers())
        {
            if (c.Node["Manipulations"] is not JsonArray ms) continue; int cut = c.Name.LastIndexOf(": ", StringComparison.Ordinal);
            var on = ms.OfType<JsonObject>().Select(x => x["Manipulation"] as JsonObject).Where(x => x?["Attribute"] is JsonValue && x["Entry"] is JsonValue e && e.TryGetValue<bool>(out var b) && b).Select(x => x!["Attribute"]!.ToString()).ToList();
            if (on.Count == 1 && cut >= 0) res.TryAdd(on[0], c.Name[(cut + 2)..]);
        }
        return res;
    }

    public static List<Vector3> PointsOf(MdlFile m, IEnumerable<Piercings.Bits> bits) => bits.SelectMany(b => Piercings.PointsOf(m, b.Mesh, b.Tris)).ToList();

    // ------------------------------------------------------------------ how it sits
    /// <summary>It lies on this skin where it is (it was made for this spot of a body).</summary>
    public static bool LiesOn(IReadOnlyList<Vector3> pts, BodySurface skin)
    {
        float near = float.MaxValue, deep = 0;
        foreach (var p in pts) { float d = Jewels.Depth(skin, p, out _, out _); if (float.IsNaN(d)) continue; near = MathF.Min(near, MathF.Abs(d)); deep = MathF.Min(deep, d); }
        return near < 0.003f && deep > -0.015f;
    }

    /// <summary>The way a spot faces: out of the skin (z), up along it (y), and across (x).</summary>
    public static Matrix4x4 Frame(Vector3 at, Vector3 way)
    {
        way = Vector3.Normalize(way); var up = MathF.Abs(way.Y) > 0.95f ? Vector3.UnitZ * -MathF.Sign(way.Y) : Vector3.UnitY; up = Vector3.Normalize(up - way * Vector3.Dot(up, way)); var x = Vector3.Cross(up, way);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, up.X, up.Y, up.Z, 0, way.X, way.Y, way.Z, 0, at.X, at.Y, at.Z, 1);
    }

    /// <summary>The way a piece faces in its own model: as the skin under it does, else away from the middle of the body it was made round (an
    /// earring sideways, a brooch forward).</summary>
    public static Vector3 Outward(IReadOnlyList<Vector3> pts, BodySurface? skin)
    {
        var mid = pts.Aggregate(Vector3.Add) / pts.Count;
        if (skin is { Empty: false } && skin.NearestDetail(mid, 0.03f) is var n && n.dist < 0.03f) return n.normal;
        return MathF.Abs(mid.X) > 0.05f ? new Vector3(MathF.Sign(mid.X), 0, 0) : new Vector3(0, 0, mid.Z < -0.02f ? -1 : 1);
    }

    /// <summary>How deep a piece is set in: as deep as a body's own studs.</summary>
    const float Deep = 0.0006f;

    /// <summary>The move that sets a piece in the skin at a spot: facing out of it, its lowest end a little way in.</summary>
    public static Matrix4x4 PlaceOn(IReadOnlyList<Vector3> pts, Vector3 outward, BodySurface skin, Vector3 spot)
    {
        var (_, _, at, way) = skin.NearestDetail(spot, 0.5f); outward = Vector3.Normalize(outward);
        float low = pts.Min(p => Vector3.Dot(p, outward)); var end = pts.Where(p => Vector3.Dot(p, outward) < low + 0.0015f).ToList(); var foot = (end.Aggregate(Vector3.Min) + end.Aggregate(Vector3.Max)) / 2;
        foot += outward * (low - Vector3.Dot(foot, outward)); Matrix4x4.Invert(Frame(foot, outward), out var from);
        var place = from * Matrix4x4.CreateTranslation(0, 0, -Deep) * Frame(at, way);
        // the skin bends under a wide piece: in or out until its deepest point is that far in
        for (int i = 0; i < 4; i++)
        {
            float d = pts.Select(p => Jewels.Depth(skin, Vector3.Transform(p, place), out _, out _)).Where(x => !float.IsNaN(x)).DefaultIfEmpty(-Deep).Min() + Deep; if (MathF.Abs(d) < 0.00005f) break;
            place *= Matrix4x4.CreateTranslation(-way * Math.Clamp(d, -0.01f, 0.01f));
        }
        return place;
    }

    /// <summary>The same on the other side of the body.</summary>
    public static Matrix4x4 OtherSide(Matrix4x4 place) => place * Matrix4x4.CreateScale(-1, 1, 1);

    // ------------------------------------------------------------------ kept, by the skin
    /// <summary>How a piece sits: the spot on the skin (by its place on the skin's texture, and in space), and the move from there.</summary>
    public sealed class Seat { public float U, V, X, Y, Z; public float[] Move = Array.Empty<float>(); }

    public static float[] ToList(Matrix4x4 m) => new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
    public static Matrix4x4? FromList(float[]? f) => f is { Length: 16 } ? new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]) : null;

    /// <summary>How a piece sits on this body.</summary>
    /// <param name="pts">Its points in its own model.</param>
    /// <param name="place">The move that puts it where it is.</param>
    public static Seat KeepSeat(IReadOnlyList<Vector3> pts, Matrix4x4 place, BodyMap body)
    {
        var at = Spot(pts.Select(p => Vector3.Transform(p, place)).ToList(), body.Skin); var (_, _, on, way) = body.Skin.NearestDetail(at, 0.5f); var uv = body.UvAt(on); Matrix4x4.Invert(Frame(on, way), out var back);
        return new Seat { U = uv.X, V = uv.Y, X = on.X, Y = on.Y, Z = on.Z, Move = ToList(place * back) };
    }
    /// <summary>...and where that is on this one.</summary>
    public static Matrix4x4 PutSeat(Seat s, BodyMap body)
    {
        var on = body.AtUv(new Vector2(s.U, s.V), new Vector3(s.X, s.Y, s.Z)); var (_, _, at, way) = body.Skin.NearestDetail(on, 0.5f);
        return (FromList(s.Move) ?? Matrix4x4.Identity) * Frame(at, way);
    }

    /// <summary>Where a piece goes into the skin: the middle of what's in it, or its nearest point.</summary>
    public static Vector3 Spot(IReadOnlyList<Vector3> pts, BodySurface skin)
    {
        var sum = Vector3.Zero; int n = 0; float best = float.MaxValue; var at = pts[0];
        foreach (var p in pts) { var (d, _, on, way) = skin.NearestDetail(p, 0.5f); if (Vector3.Dot(p - on, way) < 0) { sum += on; n++; } if (d < best) { best = d; at = on; } }
        return n > 0 ? sum / n : at;
    }

    /// <summary>A body's skin with its place on the texture, to find a spot of one body on another.</summary>
    public sealed class BodyMap
    {
        public readonly BodySurface Skin = new(); readonly List<(Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc)> _t = new();
        public BodyMap(params MdlFile?[] models) : this(false, models) { }
        /// <param name="shapeOnly">Without its bones: only for where things are.</param>
        public BodyMap(bool shapeOnly, params MdlFile?[] models)
        {
            Skin.ShapeOnly = shapeOnly;
            foreach (var m in models.OfType<MdlFile>())
            {
                Skin.Add(m, "body", BodySurface.SkinOf(m));
                foreach (int mi in m.LodMeshes(0))
                {
                    var pe = m.Element(mi, VUsage.Position); var ue = m.Element(mi, VUsage.UV); if (pe == null || ue == null || !BodySurface.IsSkin(m, mi)) continue; var idx = m.ReadIndices(mi);
                    Vector3 P(int v) { var q = m.ReadVec(mi, pe, v); return new(q.X, q.Y, q.Z); } Vector2 U(int v) { var q = m.ReadVec(mi, ue, v); return new(q.X, q.Y); }
                    for (int k = 0; k + 2 < idx.Length; k += 3) if (idx[k] != idx[k + 1] && idx[k + 1] != idx[k + 2] && idx[k] != idx[k + 2]) _t.Add((P(idx[k]), P(idx[k + 1]), P(idx[k + 2]), U(idx[k]), U(idx[k + 1]), U(idx[k + 2])));
                }
            }
            Skin.Build();
        }
        static bool Bary(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out Vector3 bar)
        {
            var v0 = b - a; var v1 = c - a; var v2 = p - a; float d = v0.X * v1.Y - v1.X * v0.Y; bar = default; if (MathF.Abs(d) < 1e-12f) return false;
            float v = (v2.X * v1.Y - v1.X * v2.Y) / d, w = (v0.X * v2.Y - v2.X * v0.Y) / d; bar = new(1 - v - w, v, w); return v >= -1e-3f && w >= -1e-3f && v + w <= 1.001f;
        }
        public Vector2 UvAt(Vector3 p)
        {
            float best = float.MaxValue; Vector2 uv = default;
            foreach (var t in _t) { if ((t.a - p).LengthSquared() > 0.01f) continue; var (q, bar) = BodySurface.ClosestOnTri(p, t.a, t.b, t.c); float d = (q - p).LengthSquared(); if (d < best) { best = d; uv = t.ua * bar.X + t.ub * bar.Y + t.uc * bar.Z; } }
            return uv;
        }
        /// <summary>The spot with this place on the texture, when it's near where it was (another body may have another texture layout); else the
        /// nearest skin to where it was.</summary>
        public Vector3 AtUv(Vector2 uv, Vector3 was)
        {
            float best = 0.06f * 0.06f; Vector3? at = null;
            foreach (var t in _t) if (Bary(uv, t.ua, t.ub, t.uc, out var b)) { var p = t.a * b.X + t.b * b.Y + t.c * b.Z; float d = (p - was).LengthSquared(); if (d < best) { best = d; at = p; } }
            return at ?? Skin.Nearest(was, 0.5f).at;
        }
    }

    /// <summary>One of your own piercings, kept: where it came from and how it sits.</summary>
    public sealed class Kept
    {
        public string Id = Guid.NewGuid().ToString("N")[..8], Name = "", ModDir = "", ModName = "", RelPath = "", GamePath = "", Piece = "";
        /// <summary>0.4.1: kept off an outfit it was saved on: the mark it has there ("" it's a piece of the mod's own).</summary>
        public string Mark = "";
        public List<ProjectBits> Bits = new(); public int Points; public Seat Seat = new();
    }

    /// <summary>A piece an outfit was saved with, by its mark, in the file as it is on disk (where several share a part).</summary>
    public static List<Piercings.Bits> Marked(MdlFile m, string mark)
    {
        var res = new List<Piercings.Bits>(); foreach (int mi in m.LodMeshes(0))
        {
            var me = m.Meshes[mi]; var tris = new List<int>(); for (int s = me.SubMeshIndex; s < me.SubMeshIndex + me.SubMeshCount && s < m.Submeshes.Count; s++) if (m.Submeshes[s] is var sm && m.AttributesOf(sm.AttributeMask).Contains(mark)) tris.AddRange(Enumerable.Range((int)(sm.IndexOffset - me.StartIndex) / 3, (int)sm.IndexCount / 3));
            if (tris.Count > 0) res.Add(new Piercings.Bits(mi, tris.ToArray()));
        }
        return res;
    }

    /// <summary>The piece in its mod as it is now, or why it can't be had.</summary>
    public static (MdlFile? model, List<Piercings.Bits> bits, string why) Find(Kept k, string modDir)
    {
        string root = Path.Combine(modDir, k.ModDir), file = Path.Combine(root, k.RelPath);
        if (!Directory.Exists(root)) return (null, new(), $"{k.ModName} isn't in your mods any more, so {k.Name} can't be made. Put that mod back to use it.");
        if (!File.Exists(file)) return (null, new(), $"{k.ModName} doesn't have the file {k.Name} came from any more ({k.RelPath}).");
        MdlFile m; try { m = MdlFile.Read(File.ReadAllBytes(file)); } catch (Exception e) { return (null, new(), $"{k.ModName}'s file couldn't be read: {e.Message}"); }
        if (k.Mark.Length > 0) return Marked(m, k.Mark) is { Count: > 0 } own ? (m, own, "") : (null, new(), $"{k.Name} was kept off {k.ModName}, and that doesn't have it on any more. Pick it from its own mod again.");
        var bits = k.Bits.Select(b => new Piercings.Bits(b.Mesh, b.Tris)).ToList(); var lod = m.LodMeshes(0).ToHashSet();
        if (bits.All(b => lod.Contains(b.Mesh) && b.Tris.All(t => t >= 0 && (t + 1) * 3 <= m.Meshes[b.Mesh].IndexCount)) && PointsOf(m, bits).Count == k.Points) return (m, bits, "");
        // the mod was updated: the piece by its name
        if (In(m, new ModOptions(root)).FirstOrDefault(p => p.Option && p.Name == k.Piece) is { } again) return (m, again.Bits.ToList(), "");
        return (null, new(), $"{k.ModName} was changed since {k.Name} was kept, and that piece isn't where it was. Pick it from the mod again.");
    }

    /// <summary>The list of your own piercings, in Tailor's folder.</summary>
    public sealed class Store
    {
        static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
        readonly string _file; public readonly List<Kept> All = new();
        public Store(string configDir) { _file = Path.Combine(configDir, "my_piercings.json"); try { if (File.Exists(_file)) All = JsonSerializer.Deserialize<List<Kept>>(File.ReadAllText(_file), Json) ?? new(); } catch { Unreadable = true; } }
        /// <summary>The file is there but couldn't be read: kept beside the new one, never written over.</summary>
        public bool Unreadable;
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!); if (Unreadable) { File.Move(_file, _file + ".unreadable", true); Unreadable = false; }
            File.WriteAllText(_file + ".new", JsonSerializer.Serialize(All, Json)); File.Move(_file + ".new", _file, true);
        }
    }
}

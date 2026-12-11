// Tailor - the game's racial deformer file (chara/xls/boneDeformer/human.pbd).
//
// A piece of gear made for one race (say c0201, Midlander F) worn by another
// (c1801, Miqo'te F) is bent into shape by per-bone matrices from this file.
// To compare a hat with a hairstyle (always made for its own race) the hat's
// points have to be bent the same way first. Layout as Penumbra reads it:
//   int count; count x { ushort raceCode; short treeIndex; int offset; float scale }
//   count x tree entry { short parent, firstChild, nextSibling, deformerIndex }
//   at offset: int boneCount; boneCount x ushort nameOffset (from the deformer's
//   start); a ushort pad if the count is odd; boneCount x 12 floats (3x4 matrix,
//   rows; the last column is the translation).
// A chain of deformers (skeleton race -> its parent -> ... -> model race) is
// combined the way Penumbra does: each step applied after the previous one.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Tailor.Core;

/// <summary>3x4 affine matrix, rows as in the file.</summary>
public readonly struct Affine
{
    public readonly Vector4 X, Y, Z;
    public Affine(Vector4 x, Vector4 y, Vector4 z) { X = x; Y = y; Z = z; }
    public static readonly Affine Identity = new(Vector4.UnitX, Vector4.UnitY, Vector4.UnitZ);

    public Vector3 Apply(Vector3 v)
    {
        var p = new Vector4(v, 1);
        return new Vector3(Vector4.Dot(X, p), Vector4.Dot(Y, p), Vector4.Dot(Z, p));
    }

    Vector3 Col(int i) => new(X[i], Y[i], Z[i]);

    /// <summary>The same transform as a System.Numerics matrix (row vectors: p x M).</summary>
    public Matrix4x4 ToMatrix() => new(X.X, Y.X, Z.X, 0, X.Y, Y.Y, Z.Y, 0, X.Z, Y.Z, Z.Z, 0, X.W, Y.W, Z.W, 1);

    /// <summary>this * rhs (rhs applied first).</summary>
    public Affine Mul(Affine rhs)
    {
        Vector4 x = X, y = Y, z = Z;
        Vector3 A(Vector4 v) => new(Vector4.Dot(x, v), Vector4.Dot(y, v), Vector4.Dot(z, v));
        var c0 = A(new Vector4(rhs.Col(0), 0));
        var c1 = A(new Vector4(rhs.Col(1), 0));
        var c2 = A(new Vector4(rhs.Col(2), 0));
        var t = A(new Vector4(rhs.Col(3), 1));
        return new Affine(new Vector4(c0.X, c1.X, c2.X, t.X), new Vector4(c0.Y, c1.Y, c2.Y, t.Y), new Vector4(c0.Z, c1.Z, c2.Z, t.Z));
    }
}

public sealed class PbdFile
{
    public sealed class Deformer
    {
        public ushort Race;
        public short TreeIndex;
        public float Scale;
        public Dictionary<string, Affine> Bones = new();
    }

    public readonly List<Deformer> Deformers = new();
    readonly (short parent, short first, short next, short deformer)[] _tree;

    public PbdFile(byte[] b)
    {
        int n = BitConverter.ToInt32(b, 0);
        if (n <= 0 || n > 1000) throw new FormatException("not a deformer file");
        var offs = new int[n];
        for (int i = 0; i < n; i++)
        {
            int o = 4 + i * 12;
            var d = new Deformer { Race = BitConverter.ToUInt16(b, o), TreeIndex = BitConverter.ToInt16(b, o + 2), Scale = BitConverter.ToSingle(b, o + 8) };
            offs[i] = BitConverter.ToInt32(b, o + 4);
            Deformers.Add(d);
        }
        _tree = new (short, short, short, short)[n];
        int t0 = 4 + n * 12;
        for (int i = 0; i < n; i++)
            _tree[i] = (BitConverter.ToInt16(b, t0 + i * 8), BitConverter.ToInt16(b, t0 + i * 8 + 2), BitConverter.ToInt16(b, t0 + i * 8 + 4), BitConverter.ToInt16(b, t0 + i * 8 + 6));
        for (int i = 0; i < n; i++)
        {
            int at = offs[i];
            if (at <= 0 || at + 4 > b.Length) continue;
            int bc = BitConverter.ToInt32(b, at);
            if (bc < 0 || bc > 4096) throw new FormatException("bad bone count");
            var names = new string[bc];
            for (int k = 0; k < bc; k++)
            {
                int so = at + BitConverter.ToUInt16(b, at + 4 + 2 * k);
                int e = Array.IndexOf(b, (byte)0, so);
                names[k] = Encoding.UTF8.GetString(b, so, e - so);
            }
            int m = at + 4 + 2 * bc + ((bc & 1) != 0 ? 2 : 0);
            for (int k = 0; k < bc; k++)
            {
                int q = m + k * 48;
                Vector4 R(int r) => new(BitConverter.ToSingle(b, q + r * 16), BitConverter.ToSingle(b, q + r * 16 + 4), BitConverter.ToSingle(b, q + r * 16 + 8), BitConverter.ToSingle(b, q + r * 16 + 12));
                Deformers[i].Bones[names[k]] = new Affine(R(0), R(1), R(2));
            }
        }
    }

    public Deformer? Get(ushort race) => Deformers.Find(d => d.Race == race);

    /// <summary>The race a deformer bends from (its parent in the file's tree); null at the top.</summary>
    public ushort? ParentRace(Deformer d) => Parent(d)?.Race;

    Deformer? Parent(Deformer d)
    {
        if (d.TreeIndex < 0 || d.TreeIndex >= _tree.Length) return null;
        var p = _tree[d.TreeIndex].parent;
        if (p < 0 || p >= _tree.Length) return null;
        int di = _tree[p].deformer;
        return di >= 0 && di < Deformers.Count ? Deformers[di] : null;
    }

    /// <summary>Per-bone matrices that bend a model made for modelRace onto a
    /// skeleton of skeletonRace; empty if they're the same race. Null if the
    /// file doesn't link the two.</summary>
    public Dictionary<string, Affine>? Chain(ushort skeletonRace, ushort modelRace)
    {
        var res = new Dictionary<string, Affine>();
        if (skeletonRace == modelRace) return res;
        var d = Get(skeletonRace);
        if (d == null) return null;
        foreach (var kv in d.Bones) res[kv.Key] = kv.Value;
        int guard = 0;
        for (var p = Parent(d); p != null && p.Race != modelRace; p = Parent(p))
        {
            foreach (var kv in p.Bones)
                if (res.TryGetValue(kv.Key, out var cur)) res[kv.Key] = kv.Value.Mul(cur);
            if (++guard > 32) return null;
        }
        // reached the model's race (or ran out of parents: not linked)
        var q = d;
        for (guard = 0; q != null && q.Race != modelRace && guard < 33; guard++) q = Parent(q);
        return q != null ? res : null;
    }

    /// <summary>The same matrix as a System.Numerics one, back to rows.</summary>
    public static Affine FromMatrix(Matrix4x4 m) => new(new Vector4(m.M11, m.M21, m.M31, m.M41), new Vector4(m.M12, m.M22, m.M32, m.M42), new Vector4(m.M13, m.M23, m.M33, m.M43));

    List<Deformer> Line(Deformer d)
    {
        var res = new List<Deformer>();
        for (var q = d; q != null && res.Count < 34; q = Parent(q)) res.Add(q);
        return res;
    }

    /// <summary>Per-bone matrices that bend a model made for one race into the shape of another, whichever way the two
    /// are related: up the file's tree from the first race to the nearest race both descend from (those steps undone),
    /// then down to the second. Empty for the same race; null when the file doesn't know one of them.</summary>
    public Dictionary<string, Affine>? Between(ushort from, ushort to)
    {
        var res = new Dictionary<string, Affine>();
        if (from == to) return res;
        var a = Get(from); var b = Get(to);
        if (a == null || b == null) return null;
        var la = Line(a); var lb = Line(b);
        var common = la.FirstOrDefault(x => lb.Contains(x));
        if (common == null) return null;
        var up = Chain(from, common.Race); var down = Chain(to, common.Race);
        if (up == null || down == null) return null;
        foreach (var name in up.Keys.Concat(down.Keys).Distinct().ToList())
        {
            var d = down.TryGetValue(name, out var dm) ? dm : Affine.Identity;
            if (up.TryGetValue(name, out var um))
            {
                if (!Matrix4x4.Invert(um.ToMatrix(), out var inv)) continue;
                d = d.Mul(FromMatrix(inv));
            }
            res[name] = d;
        }
        return res;
    }

    /// <summary>Bends a point by its bone weights ({bone: weight}). Bones the
    /// deformer doesn't list fall back to `fallback` (j_kao for headgear), else
    /// stay put.</summary>
    public static Vector3 Deform(Vector3 p, IEnumerable<(string bone, float w)> weights, Dictionary<string, Affine> chain, string? fallback = null)
    {
        if (chain.Count == 0) return p;
        Vector3 acc = Vector3.Zero;
        float tot = 0;
        foreach (var (bone, w) in weights)
        {
            if (w <= 0) continue;
            Affine m;
            if (!chain.TryGetValue(bone, out m))
                m = fallback != null && chain.TryGetValue(fallback, out var f) ? f : Affine.Identity;
            acc += m.Apply(p) * w;
            tot += w;
        }
        if (tot <= 0)
        {
            if (fallback != null && chain.TryGetValue(fallback, out var f)) return f.Apply(p);
            return p;
        }
        return acc / tot;
    }
}

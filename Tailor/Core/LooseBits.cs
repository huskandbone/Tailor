// Tailor 0.4.0 - one mesh taken apart into the pieces that hang together (a dermal's stone, a ball, a sheet of skin): what tells jewellery from
// skin, and one piercing from the next.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

public static class LooseBits
{
    /// <summary>A piece: its points and triangles by their numbers in the mesh, and its box.</summary>
    public sealed class Bit { public int[] Points = Array.Empty<int>(), Tris = Array.Empty<int>(); public Vector3 Lo, Hi; public Vector3 Mid => (Lo + Hi) / 2; }

    const float Weld = 0.0001f;

    /// <summary>The mesh's pieces: triangles joined by a corner, or by corners at one spot. tris: only these; count: only the pieces of this many triangles.</summary>
    public static List<Bit> Of(MdlFile m, int mesh, IEnumerable<int>? tris = null, int count = 0)
    {
        var res = new List<Bit>(); using var j = new Joined(m, mesh, tris); if (j.Count == 0) return res;
        // the pieces in the order of their first triangles, each one's triangles in theirs
        var n = Rent<int>(j.Points); var slot = Rent<int>(j.Points); var bits = new List<int[]>(); var fill = new List<int>();
        try
        {
            Array.Clear(n, 0, j.Points); for (int i = 0; i < j.Count; i++) n[j.Root(i)]++;
            Array.Fill(slot, -1, 0, j.Points);
            for (int i = 0; i < j.Count; i++)
            {
                int r = j.Root(i); if (count > 0 && n[r] != count) continue; if (slot[r] < 0) { slot[r] = bits.Count; bits.Add(new int[n[r]]); fill.Add(0); }
                int s = slot[r]; bits[s][fill[s]++] = j.Tris[i];
            }
            foreach (var ts in bits)
            {
                var c = Rent<int>(ts.Length * 3); int k = 0, same = 0; foreach (int t in ts) { c[k++] = j.Idx[3 * t]; c[k++] = j.Idx[3 * t + 1]; c[k++] = j.Idx[3 * t + 2]; }
                Array.Sort(c, 0, k); for (int i = 0; i < k; i++) if (i == 0 || c[i] != c[i - 1]) c[same++] = c[i];
                var ps = c.AsSpan(0, same).ToArray(); Back(c); var lo = j.P[ps[0]]; var hi = lo; foreach (int v in ps) { lo = Vector3.Min(lo, j.P[v]); hi = Vector3.Max(hi, j.P[v]); }
                res.Add(new Bit { Tris = ts, Points = ps, Lo = lo, Hi = hi });
            }
        }
        finally { Back(n); Back(slot); }
        return res;
    }

    /// <summary>Whether one of the pieces has just so many triangles.</summary>
    public static bool Any(MdlFile m, int mesh, IEnumerable<int> tris, int count)
    {
        using var j = new Joined(m, mesh, tris); if (j.Count == 0) return false; var n = Rent<int>(j.Points); Array.Clear(n, 0, j.Points); bool any = false; for (int i = 0; i < j.Count; i++) n[j.Root(i)]++; for (int i = 0; i < j.Points && !any; i++) any = n[i] == count; Back(n); return any;
    }
    /// <summary>Whether one of the pieces is bigger than this, corner to corner.</summary>
    public static bool Bigger(MdlFile m, int mesh, float size)
    {
        using var j = new Joined(m, mesh, null); if (j.Count == 0) return false; var lo = Rent<Vector3>(j.Points); var hi = Rent<Vector3>(j.Points); Array.Fill(lo, new Vector3(float.MaxValue), 0, j.Points); Array.Fill(hi, new Vector3(float.MinValue), 0, j.Points); bool any = false;
        for (int i = 0; i < j.Count; i++) { int r = j.Root(i); for (int k = 0; k < 3; k++) { var p = j.P[j.Idx[3 * j.Tris[i] + k]]; lo[r] = Vector3.Min(lo[r], p); hi[r] = Vector3.Max(hi[r], p); } }
        for (int i = 0; i < j.Points && !any; i++) any = hi[i].X >= lo[i].X && (hi[i] - lo[i]).Length() > size; Back(lo); Back(hi); return any;
    }

    static T[] Rent<T>(int n) => System.Buffers.ArrayPool<T>.Shared.Rent(Math.Max(n, 16));
    static void Back<T>(T[] a) => System.Buffers.ArrayPool<T>.Shared.Return(a);

    /// <summary>A mesh's triangles, joined. Everything it works with is borrowed: a look through thousands of models would keep the game cleaning up.</summary>
    ref struct Joined
    {
        public readonly ReadOnlySpan<ushort> Idx; public readonly Vector3[] P; public readonly int[] Tris; public readonly int Count, Points; readonly int[] _up;
        public int Root(int i) => Up(Idx[3 * Tris[i]]);
        int Up(int i) { while (_up[i] != i) i = _up[i] = _up[_up[i]]; return i; }
        public Joined(MdlFile m, int mesh, IEnumerable<int>? tris)
        {
            P = Array.Empty<Vector3>(); Tris = _up = Array.Empty<int>(); Idx = default; Count = Points = 0; var pe = m.Element(mesh, VUsage.Position); int n = m.Meshes[mesh].VertexCount; if (pe == null || n == 0) return;
            Idx = m.IndicesOf(mesh); Points = n; P = Rent<Vector3>(n); for (int v = 0; v < n; v++) { var q = m.ReadVec(mesh, pe, v); P[v] = new(q.X, q.Y, q.Z); }
            int all = Idx.Length / 3; Tris = Rent<int>(tris == null ? all : tris.TryGetNonEnumeratedCount(out int c) ? c : all); int count = 0;
            if (tris == null) for (int t = 0; t < all; t++) Take(t, ref count); else foreach (int t in tris) Take(t, ref count);
            Count = count; _up = Rent<int>(n); for (int i = 0; i < n; i++) _up[i] = i;
            // corners at one spot: told by a table of cells, the first corner in each
            int size = 64; while (size < 3 * Math.Min((long)n, 3L * count)) size *= 2; var cell = Rent<int>(size); Array.Fill(cell, -1, 0, size); var used = Rent<bool>(n); Array.Clear(used, 0, n); var at = Rent<(int, int, int)>(n);
            for (int i = 0; i < count; i++)
            {
                int t = Tris[i];
                for (int k = 0; k < 3; k++)
                {
                    int v = Idx[3 * t + k]; if (used[v]) continue; used[v] = true; at[v] = ((int)MathF.Round(P[v].X / Weld), (int)MathF.Round(P[v].Y / Weld), (int)MathF.Round(P[v].Z / Weld));
                    uint h = (uint)at[v].Item1 * 73856093u ^ (uint)at[v].Item2 * 19349663u ^ (uint)at[v].Item3 * 83492791u; h ^= h >> 15; int s = (int)(h & (uint)(size - 1)); while (cell[s] >= 0 && at[cell[s]] != at[v]) s = s + 1 & size - 1;
                    if (cell[s] >= 0) _up[Up(v)] = Up(cell[s]); else cell[s] = v;
                }
                _up[Up(Idx[3 * t])] = Up(Idx[3 * t + 1]); _up[Up(Idx[3 * t + 1])] = Up(Idx[3 * t + 2]);
            }
            Back(cell); Back(used); Back(at);
        }
        void Take(int t, ref int count)
        {
            if (3 * t + 2 >= Idx.Length) return; int a = Idx[3 * t], b = Idx[3 * t + 1], c = Idx[3 * t + 2]; if (a < Points && b < Points && c < Points && a != b && b != c && a != c) Tris[count++] = t;
        }
        public void Dispose() { if (P.Length > 0) Back(P); if (Tris.Length > 0) Back(Tris); if (_up.Length > 0) Back(_up); }
    }
}

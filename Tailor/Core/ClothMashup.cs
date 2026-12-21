// 0.2.43: clothing mashups. A piece of clothing cut into sections by the body area each bit of it follows: its triangles go
// to the area of the bone that carries most of their weight (sleeves on the upper arms, cuffs on the forearms, the collar on
// the neck, the chest on the breasts, the skirt on the skirt bones and thighs...). Bones say where a bit sits on any body
// type, so the same top gives the same sections on every body.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

public static class ClothMashup
{
    /// <summary>The body area a bone belongs to (left/right kept apart), or "" when it isn't a body bone.</summary>
    public static string AreaOf(string bone)
    {
        string b = bone.ToLowerInvariant();
        // YAS / IVCS bones carry the name of the body bone they hang off
        if (b.StartsWith("iv_") || b.StartsWith("ya_")) b = "j_" + b[3..];
        string side = b.EndsWith("_l") ? " left" : b.EndsWith("_r") ? " right" : "";
        if (b.StartsWith("j_kao") || b.StartsWith("j_ago") || b.StartsWith("j_f_") || b.StartsWith("j_mimi") || b.StartsWith("j_kami") || b.StartsWith("j_ex_")) return "head";
        if (b.StartsWith("j_kubi") || b.StartsWith("n_kubi")) return "collar";
        if (b.StartsWith("j_sako") || b.StartsWith("n_hkata") || b.StartsWith("j_ude_a")) return "sleeve" + side;
        if (b.StartsWith("j_ude_b") || b.StartsWith("n_hhiji") || b.StartsWith("n_hte")) return "cuff" + side;
        if (b.StartsWith("j_te") || b.StartsWith("j_hito") || b.StartsWith("j_naka") || b.StartsWith("j_kusu") || b.StartsWith("j_ko_") || b.StartsWith("j_oya")) return "hand" + side;
        if (b.StartsWith("j_mune") || b.StartsWith("j_c_mune") || b.Contains("mune")) return "chest";
        if (b.StartsWith("j_sebo_c") || b.StartsWith("j_sebo_b")) return "top";            // front or back: by where it sits
        if (b.StartsWith("j_sebo_a") || b.StartsWith("j_kosi") || b.StartsWith("n_hara") || b.Contains("hara")) return "waist";
        if (b.StartsWith("j_sk_")) return "skirt";
        if (b.StartsWith("j_asi_a") || b.Contains("buttock") || b.StartsWith("j_shiri")) return "upper leg" + side;
        if (b.StartsWith("j_asi_b") || b.StartsWith("j_asi_c") || b.StartsWith("n_hijisita")) return "lower leg" + side;
        if (b.StartsWith("j_asi_d") || b.StartsWith("j_asi_e")) return "foot" + side;
        if (b.StartsWith("j_")) return "other";
        return "";
    }

    /// <summary>0.2.94: which of your body's pieces a piece lies on, by the bones its points hang from - "Chest" (collar, chest, arms,
    /// waist), "Legs" (skirt, legs), or "" when it hardly touches the body (an earring, a ring). For accessories that are really
    /// clothes (a jacket on the necklace slot): they refit with that piece's body shapes.</summary>
    public static string BodyPartOf(MdlFile m)
    {
        int chest = 0, legs = 0, all = 0;
        foreach (int mi in m.LodMeshes(0))
        {
            var me = m.Meshes[mi];
            var table = me.BoneTableIndex < m.BoneTables.Count ? m.BoneTables[me.BoneTableIndex] : new List<ushort>();
            for (int v = 0; v < me.VertexCount; v++)
            {
                all++;
                string best = ""; int most = 0;
                foreach (var (slot, w) in m.ReadWeights(mi, v))
                    if (w > most && slot < table.Count && table[slot] < m.BoneNames.Count) { most = w; best = AreaOf(m.BoneNames[table[slot]]); }
                int sp = best.IndexOf(' ');
                switch (sp > 0 && !best.StartsWith("upper") && !best.StartsWith("lower") ? best[..sp] : best)
                {
                    case "collar" or "chest" or "top" or "waist" or "sleeve" or "cuff": chest++; break;
                    case "skirt" or "upper leg left" or "upper leg right" or "lower leg left" or "lower leg right": legs++; break;
                }
            }
        }
        int body = Math.Max(chest, legs);
        if (body < 150 || body < all / 5) return "";
        return chest >= legs ? "Chest" : "Legs";
    }

    static readonly string[] Order = { "head", "collar", "chest", "front", "back", "waist", "sleeve left", "sleeve right", "cuff left", "cuff right",
                                       "hand left", "hand right", "skirt", "upper leg left", "upper leg right", "lower leg left", "lower leg right",
                                       "foot left", "foot right", "other" };

    /// <summary>The piece cut into body-area sections, part by part ("Part 2: sleeve left").</summary>
    public static List<AccessoryMerge.Piece> Sections(MdlFile m)
    {
        var res = new List<AccessoryMerge.Piece>();
        var lod0 = m.LodMeshes(0).ToList();
        foreach (int mi in lod0)
        {
            var me = m.Meshes[mi];
            var idx = m.ReadIndices(mi);
            int tris = idx.Length / 3;
            if (tris == 0) continue;
            string mat = me.MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[me.MaterialIndex] : "";

            var table = me.BoneTableIndex < m.BoneTables.Count ? m.BoneTables[me.BoneTableIndex] : new List<ushort>();
            var pe = m.Element(mi, VUsage.Position);
            int vc = me.VertexCount;
            // each point's bone weights, by area
            var areaW = new Dictionary<string, float>[vc];
            var pos = new Vector3[vc];
            for (int v = 0; v < vc; v++)
            {
                var d = new Dictionary<string, float>();
                foreach (var (slot, w) in m.ReadWeights(mi, v))
                {
                    if (w <= 0 || slot >= table.Count || table[slot] >= m.BoneNames.Count) continue;
                    string a = AreaOf(m.BoneNames[table[slot]]);
                    if (a.Length == 0) continue;
                    d[a] = d.GetValueOrDefault(a) + w;
                }
                areaW[v] = d;
                if (pe != null) { var p = m.ReadVec(mi, pe, v); pos[v] = new Vector3(p.X, p.Y, p.Z); }
            }
            // each triangle's area (by the bone carrying most of its weight)
            var triArea = new string[tris];
            for (int t = 0; t < tris; t++)
            {
                var sum = new Dictionary<string, float>();
                var c = Vector3.Zero;
                for (int k = 0; k < 3; k++)
                {
                    int v = idx[3 * t + k];
                    if (v >= vc) continue;
                    foreach (var (a, w) in areaW[v]) sum[a] = sum.GetValueOrDefault(a) + w;
                    c += pos[v] / 3f;
                }
                string area = sum.Count == 0 ? "other" : sum.MaxBy(kv => kv.Value).Key;
                if (area == "top") area = c.Z >= 0 ? "front" : "back";             // z forward
                triArea[t] = area;
            }
            // 0.2.45: a small loose piece (a sock, a strap, a buckle: under a fifth of the part) stays whole, in the area most
            // of it is in - a big one (a jacket's body) is split by area. Same-spot points count as joined.
            var parent = Enumerable.Range(0, vc).ToArray();
            int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
            var spot = new Dictionary<(int, int, int), int>();
            for (int v = 0; v < vc; v++)
            {
                var key = ((int)MathF.Round(pos[v].X * 2e4f), (int)MathF.Round(pos[v].Y * 2e4f), (int)MathF.Round(pos[v].Z * 2e4f));
                if (spot.TryGetValue(key, out int o)) { int ra = Find(v), rb = Find(o); if (ra != rb) parent[ra] = rb; } else spot[key] = v;
            }
            for (int t = 0; t < tris; t++)
            {
                int a0 = idx[3 * t], b0 = idx[3 * t + 1], c0 = idx[3 * t + 2];
                if (a0 >= vc || b0 >= vc || c0 >= vc) continue;
                int ra = Find(a0), rb = Find(b0); if (ra != rb) parent[ra] = rb;
                ra = Find(b0); rb = Find(c0); if (ra != rb) parent[ra] = rb;
            }
            var pieceTris = new Dictionary<int, List<int>>();
            for (int t = 0; t < tris; t++)
            {
                int r = idx[3 * t] < vc ? Find(idx[3 * t]) : -1;
                if (!pieceTris.TryGetValue(r, out var l)) pieceTris[r] = l = new List<int>();
                l.Add(t);
            }
            foreach (var l in pieceTris.Values)
            {
                if (l.Count * 5 >= tris) continue;
                string most = l.GroupBy(t => triArea[t]).MaxBy(g => g.Count())!.Key;
                foreach (int t in l) triArea[t] = most;
            }
            // 0.2.45: the maker's own groups in a part (its submeshes: often the shoe and the sock, the top and its lining)
            // stay apart - "Part 2b: lower leg left"
            var group = new int[tris];
            var subs = Enumerable.Range(me.SubMeshIndex, me.SubMeshCount).Where(si => si < m.Submeshes.Count && m.Submeshes[si].IndexCount > 0).ToList();
            for (int g = 0; g < subs.Count; g++)
            {
                var sm = m.Submeshes[subs[g]];
                int first = (int)(sm.IndexOffset - me.StartIndex) / 3, n = (int)sm.IndexCount / 3;
                for (int t = Math.Max(0, first); t < Math.Min(tris, first + n); t++) group[t] = g;
            }
            var byKey = new Dictionary<(int g, string area), List<int>>();
            for (int t = 0; t < tris; t++)
            {
                var key = (group[t], triArea[t]);
                if (!byKey.TryGetValue(key, out var l)) byKey[key] = l = new List<int>();
                l.Add(t);
            }
            string partName = $"Part {lod0.IndexOf(mi) + 1}";
            foreach (var ((g, area), l) in byKey.OrderBy(kv => kv.Key.g).ThenBy(kv => Array.IndexOf(Order, kv.Key.area) is var i && i >= 0 ? i : 99))
            {
                string nm = subs.Count > 1 ? $"{partName}{(char)('a' + Math.Min(g, 25))}: {area}" : $"{partName}: {area}";
                var (lo, hi) = Bounds(pos, idx, l, vc);
                res.Add(new AccessoryMerge.Piece(mi, mat, l.Count, Array.Empty<string>()) { Tris = l.ToArray(), Name = nm, Lo = lo, Hi = hi });
            }
        }
        // 0.2.65: where an area's name says too little (glasses: every section "head"), say where it sits and how big it is
        // (areas that already say left or right - sleeves, feet - are left as they are)
        var dup = res.GroupBy(r => r.Name[(r.Name.IndexOf(':') + 1)..]).Where(gr => gr.Count() > 1 && !gr.Key.EndsWith(" left") && !gr.Key.EndsWith(" right"))
                     .SelectMany(gr => gr).ToHashSet();
        if (dup.Count > 0 && res.Count > 0)
        {
            var all = (res.Select(r => r.Lo).Aggregate(Vector3.Min), res.Select(r => r.Hi).Aggregate(Vector3.Max));
            for (int i = 0; i < res.Count; i++)
                if (dup.Contains(res[i])) res[i] = res[i] with { Name = res[i].Name + ", " + Where(res[i].Lo, res[i].Hi, all.Item1, all.Item2) };
        }
        return res;
    }

    static (Vector3 lo, Vector3 hi) Bounds(Vector3[] pos, ushort[] idx, List<int> tris, int vc)
    {
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        foreach (int t in tris)
            for (int k = 0; k < 3; k++) { int v = idx[3 * t + k]; if (v < vc) { lo = Vector3.Min(lo, pos[v]); hi = Vector3.Max(hi, pos[v]); } }
        return lo.X > hi.X ? (Vector3.Zero, Vector3.Zero) : (lo, hi);
    }

    /// <summary>0.2.65: where a section sits within the whole piece, and its size, in plain words
    /// ("across the front, 14 cm wide", "left side, lower, hangs 9 cm"). +X is the wearer's left, +Z forward.</summary>
    public static string Where(Vector3 lo, Vector3 hi, Vector3 allLo, Vector3 allHi)
    {
        var c = (lo + hi) / 2; var ac = (allLo + allHi) / 2;
        float w = (hi.X - lo.X) * 100, h = (hi.Y - lo.Y) * 100;
        var bits = new List<string>();
        bits.Add(lo.X < -0.01f && hi.X > 0.01f ? "across" : c.X > 0 ? "left side" : "right side");
        float depth = Math.Max(0.01f, (allHi.Z - allLo.Z) * 0.2f), tall = Math.Max(0.01f, (allHi.Y - allLo.Y) * 0.2f);
        if (c.Z > ac.Z + depth) bits.Add(bits[0] == "across" ? "the front" : "front");
        else if (c.Z < ac.Z - depth) bits.Add(bits[0] == "across" ? "the back" : "back");
        if (c.Y > ac.Y + tall) bits.Add("upper"); else if (c.Y < ac.Y - tall) bits.Add("lower");
        string size = h > w * 1.5f ? $"hangs {h:0} cm" : $"{Math.Max(1, w):0} cm wide";
        string where = bits[0] == "across" && bits.Count > 1 && bits[1].StartsWith("the ") ? $"across {bits[1]}" + string.Concat(bits.Skip(2).Select(b => ", " + b))
                     : string.Join(", ", bits);
        return $"{where}, {size}";
    }
}

// Tailor 0.2.29 - hair mashups: a hair cut into sections (bangs, crown, front and side locks, back, tails), so sections can be
// left out of the open hair and sections of other hairs added to it. A section = the loose pieces of one part that sit in
// the same place: points at the same spot are welded first (hair cards are often split there), then pieces are told apart
// by where they hang, seen from the head.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO;

namespace Tailor.Core;

public static class HairMashup
{
    /// <summary>The sections of a hair's first level of detail, part by part, in a steady order (part, then name).</summary>
    public static List<AccessoryMerge.Piece> Sections(MdlFile m)
    {
        var res = new List<AccessoryMerge.Piece>();
        var lod0 = m.LodMeshes(0).ToList();
        if (lod0.Count == 0) return res;
        // the head, roughly: 12 cm under the hair's top, at the middle of the crown's depth (as Tests/hair024 and HairAdvice)
        float top = float.MinValue;
        var pts = new Dictionary<int, Vector3[]>();
        foreach (int mi in lod0)
        {
            var pe = m.Element(mi, VUsage.Position);
            if (pe == null) continue;
            var a = new Vector3[m.Meshes[mi].VertexCount];
            for (int v = 0; v < a.Length; v++) { var p = m.ReadVec(mi, pe, v); a[v] = new Vector3(p.X, p.Y, p.Z); top = MathF.Max(top, p.Y); }
            pts[mi] = a;
        }
        var kao = HeadOf(pts.Values.SelectMany(a => a), top);
        foreach (int mi in lod0)
        {
            if (!pts.TryGetValue(mi, out var p)) continue;
            var me = m.Meshes[mi];
            string mat = me.MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[me.MaterialIndex] : "";
            var idx = m.ReadIndices(mi);
            int tris = idx.Length / 3;
            if (tris == 0) continue;
            // loose pieces: triangles joined through shared points, points at the same spot welded
            var parent = Enumerable.Range(0, p.Length).ToArray();
            int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
            void Join(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
            var spot = new Dictionary<(int, int, int), int>();
            for (int v = 0; v < p.Length; v++)
            {
                var key = ((int)MathF.Round(p[v].X * 2e4f), (int)MathF.Round(p[v].Y * 2e4f), (int)MathF.Round(p[v].Z * 2e4f));
                if (spot.TryGetValue(key, out int o)) Join(v, o); else spot[key] = v;
            }
            for (int t = 0; t < tris; t++)
            {
                int a = idx[3 * t], b = idx[3 * t + 1], c = idx[3 * t + 2];
                if (a >= p.Length || b >= p.Length || c >= p.Length) continue;
                Join(a, b); Join(b, c);
            }
            var pieces = new Dictionary<int, List<int>>();
            for (int t = 0; t < tris; t++)
            {
                int a = idx[3 * t];
                if (a >= p.Length || (idx[3 * t] == idx[3 * t + 1] && idx[3 * t + 1] == idx[3 * t + 2])) continue;   // left out already
                int r = Find(a);
                if (!pieces.TryGetValue(r, out var l)) pieces[r] = l = new List<int>();
                l.Add(t);
            }
            // each piece named by where it sits; pieces with the same name in one part make one section
            var sections = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (var l in pieces.Values)
            {
                var vs = l.SelectMany(t => new[] { idx[3 * t], idx[3 * t + 1], idx[3 * t + 2] }).Distinct().Select(v => p[v]).ToList();
                string name = NameOf(vs, kao);
                if (!sections.TryGetValue(name, out var s)) sections[name] = s = new List<int>();
                s.AddRange(l);
            }
            foreach (var (name, l) in sections)
            {
                l.Sort();
                res.Add(new AccessoryMerge.Piece(mi, mat, l.Count, Array.Empty<string>()) { Tris = l.ToArray(), Name = $"Part {lod0.IndexOf(mi) + 1}: {name}" });
            }
        }
        return res;
    }

    /// <summary>The head, roughly: 12 cm under the hair's top, at the middle of the crown's depth.</summary>
    public static Vector3 HeadOf(IEnumerable<Vector3> all, float top)
    {
        var crown = all.Where(p => p.Y > top - 0.04f).Select(p => p.Z).ToList();
        return new Vector3(0, top - 0.12f, crown.Count > 0 ? crown.Average() : 0f);
    }

    /// <summary>The head estimate of a whole hair model (level 0).</summary>
    public static Vector3 HeadOf(MdlFile m)
    {
        var all = new List<Vector3>();
        foreach (int mi in m.LodMeshes(0))
        {
            var pe = m.Element(mi, VUsage.Position);
            if (pe == null) continue;
            for (int v = 0; v < m.Meshes[mi].VertexCount; v++) { var p = m.ReadVec(mi, pe, v); all.Add(new Vector3(p.X, p.Y, p.Z)); }
        }
        return all.Count == 0 ? Vector3.Zero : HeadOf(all, all.Max(p => p.Y));
    }

    /// <summary>0.2.33, trims for a section added from another hair (bangs from one hair on another, 2026-12-16):
    /// front only = strands that run back behind the ear (to its own ponytail or bun) are cut off there, and
    /// strands beside the head or behind it go; strands that hang in front stay whole; short only = only pieces that end above the neck (no long strands hanging in front of the chest).
    /// Measured from that hair's own head. Returns the triangles kept.</summary>
    const float OnTop = 0.05f, PastEar = 0f, FrontLine = 0.03f;     // from the head's middle: above it's the top of the head; behind the ear; in front
    public static int[] Trim(MdlFile src, int mesh, int[] tris, bool frontOnly, bool shortOnly, Vector3? head = null, bool noScalp = false, bool templesOnly = false)
    {
        if (!frontOnly && !shortOnly && !noScalp && !templesOnly) return tris;
        var kao = head ?? HeadOf(src);
        var pe = src.Element(mesh, VUsage.Position);
        if (pe == null) return tris;
        var idx = src.ReadIndices(mesh);
        int n = src.Meshes[mesh].VertexCount;
        var p = new Vector3[n];
        for (int v = 0; v < n; v++) { var q = src.ReadVec(mesh, pe, v); p[v] = new Vector3(q.X, q.Y, q.Z); }
        bool Ok(int t) => 3 * t + 2 < idx.Length && idx[3 * t] < n && idx[3 * t + 1] < n && idx[3 * t + 2] < n;
        var keep = tris.Where(Ok).ToList();
        // the loose pieces that are left (welded as Sections does)
        var parent = Enumerable.Range(0, n).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        void Join(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
        var spot = new Dictionary<(int, int, int), int>();
        for (int v = 0; v < n; v++)
        {
            var key = ((int)MathF.Round(p[v].X * 2e4f), (int)MathF.Round(p[v].Y * 2e4f), (int)MathF.Round(p[v].Z * 2e4f));
            if (spot.TryGetValue(key, out int o)) Join(v, o); else spot[key] = v;
        }
        void JoinAll() { foreach (int t in keep) { Join(idx[3 * t], idx[3 * t + 1]); Join(idx[3 * t + 1], idx[3 * t + 2]); } }
        if (frontOnly)
        {
            // 0.2.90: only a strand that runs back past the ear is cut. One that hangs in front stays whole, with its root up on the
            // head: cut at the line it lost that, and locks out at the side went altogether
            var alone = (int[])parent.Clone(); JoinAll(); var off = new HashSet<int>();
            bool Ahead(int i) => p[idx[i]].Z >= kao.Z + FrontLine;
            foreach (var g in keep.GroupBy(t => Find(idx[3 * t])))
            {
                var vs = g.SelectMany(t => new[] { idx[3 * t], idx[3 * t + 1], idx[3 * t + 2] }).Distinct().Select(v => p[v] - kao).ToList();
                var under = vs.Where(v => v.Y < OnTop).ToList(); var by = under.Count > 0 ? under : vs;
                if (by.Count(v => v.Z >= FrontLine) * 2 < by.Count) { off.UnionWith(g); continue; }        // beside the head or behind it: not the front
                if (by.Min(v => v.Z) >= PastEar) continue;                              // hangs in front: whole
                var ahead = g.Where(t => Ahead(3 * t) && Ahead(3 * t + 1) && Ahead(3 * t + 2)).ToList();
                if (ahead.Count * 2 < g.Count()) off.UnionWith(g); else off.UnionWith(g.Except(ahead));      // no scraps
            }
            Array.Copy(alone, parent, n);
            if (off.Count < keep.Count) keep = keep.Where(t => !off.Contains(t)).ToList();     // nothing of it in front: left as it is, not gone
        }
        JoinAll();
        float lowest = kao.Y - 0.21f;     // about the base of the neck
        var drop = new HashSet<int>();
        foreach (var g in keep.GroupBy(t => Find(idx[3 * t])))
        {
            var vs = g.SelectMany(t => new[] { idx[3 * t], idx[3 * t + 1], idx[3 * t + 2] }).Distinct().Select(v => p[v]).ToList();
            if (shortOnly && vs.Min(v => v.Y) < lowest) drop.Add(g.Key);
            // 0.2.35: its scalp - pieces lying over the top of the head, running from behind the hairline forward (the fringe
            // itself hangs in front of the forehead, only a few cm deep)
            if (noScalp && vs.Min(v => v.Z) < kao.Z + 0.08f && vs.Max(v => v.Z) - vs.Min(v => v.Z) > 0.05f) drop.Add(g.Key);
            // 0.2.35: only the strands that start on the scalp and run down over a temple (to fill the gap between bangs and side hair)
            if (templesOnly && !SideFromTop(vs, kao)) drop.Add(g.Key);
        }
        return keep.Where(t => !drop.Contains(Find(idx[3 * t]))).ToArray();
    }

    /// <summary>0.2.35: a long side strand from the top - starts high on the scalp, runs down over the temple (between the bangs
    /// and the side hair) and on past the chin, in front of the ear: covers the side like one piece of hair.</summary>
    public static bool SideFromTop(IReadOnlyList<Vector3> vs, Vector3 kao)
    {
        if (vs.Count < 8) return false;
        float top = float.MinValue, low = float.MaxValue; int temple = 0, behind = 0;
        foreach (var v in vs)
        {
            var q = v - kao;
            top = MathF.Max(top, q.Y); low = MathF.Min(low, q.Y);
            if (MathF.Abs(q.X) is > 0.04f and < 0.09f && q.Y is > 0f and < 0.08f && q.Z is > 0.01f and < 0.10f) temple++;
            if (q.Z < -0.03f) behind++;
        }
        var mid = vs.Aggregate(Vector3.Zero, (t, v) => t + v) / vs.Count - kao;
        // at the side (not bangs over the face), and not a cap over the back of the head
        return top >= 0.07f && low <= -0.10f && temple >= 4 && behind <= vs.Count * 0.1f && MathF.Abs(mid.X) >= 0.04f && mid.Z >= -0.01f;
    }

    /// <summary>0.2.35: a loose piece lying over a temple - most of it beside the forehead, starting up on the scalp, running down.</summary>
    public static bool Temple(IReadOnlyList<Vector3> vs, Vector3 kao, int tris)
    {
        if (vs.Count < 8 || tris > 4000) return false;
        int inBand = 0; float top = float.MinValue, low = float.MaxValue;
        foreach (var v in vs)
        {
            var q = v - kao;
            if (MathF.Abs(q.X) is > 0.03f and < 0.09f && q.Y is > -0.05f and < 0.12f && q.Z is > -0.01f and < 0.11f) inBand++;
            top = MathF.Max(top, q.Y); low = MathF.Min(low, q.Y);
        }
        return inBand >= vs.Count * 0.7f && top >= 0.04f && top - low >= 0.03f;
    }

    /// <summary>A loose piece's name by where it sits, seen from the head: does it hang below the chin, is it in front, at a
    /// side or behind, and on which side (the character's left is +x).</summary>
    public static string NameOf(IReadOnlyList<Vector3> vs, Vector3 kao)
    {
        var c = new Vector3(vs.Average(v => v.X), vs.Average(v => v.Y), vs.Average(v => v.Z));
        float low = vs.Min(v => v.Y);
        bool hangs = low < kao.Y - 0.10f;                       // below the chin
        string side = c.X > 0.03f ? "left" : c.X < -0.03f ? "right" : "";
        float z = c.Z - kao.Z;
        if (!hangs) return z > 0.05f ? "bangs" : "crown";
        if (z > 0.04f) return side.Length > 0 ? $"front lock {side}" : "front";
        if (z > -0.04f) return side.Length > 0 ? $"side lock {side}" : "back";
        // behind: away from the middle it's a tail (twin tails, side pony); in the middle, the back
        return MathF.Abs(c.X) > 0.07f ? $"tail {side}" : "back";
    }

    /// <summary>Leaves sections out of a model: their triangles fold to a point (nothing drawn, every count stays as it was,
    /// so the rest of the model is untouched). Returns how many triangles were left out.</summary>
    /// <summary>0.2.37: a cut made in the body view: everything within Radius of At, or (Piece) the whole loose piece under At.</summary>
    public sealed record CutMark(Vector3 At, float Radius, bool Piece)
    {
        public CutMark Mirrored() => this with { At = new Vector3(-At.X, At.Y, At.Z) };
    }

    /// <summary>0.2.38, Select: the triangles of the loose piece (strand) that point v belongs to, or (radius > 0) the
    /// triangles with a corner within radius of point v. Points at the same spot count as joined.</summary>
    public static HashSet<int> PieceAt(MdlFile m, int mesh, int v, float radius = 0f)
    {
        var res = new HashSet<int>();
        var idx = m.ReadIndices(mesh);
        var pe = m.Element(mesh, VUsage.Position);
        int nv = m.Meshes[mesh].VertexCount;
        if (pe == null || v < 0 || v >= nv) return res;
        var P = new Vector3[nv];
        for (int i = 0; i < nv; i++) { var q = m.ReadVec(mesh, pe, i); P[i] = new Vector3(q.X, q.Y, q.Z); }
        if (radius > 0f)
        {
            float r2 = radius * radius; var c = P[v];
            for (int t = 0; 3 * t + 2 < idx.Length; t++)
                if (idx[3 * t] != idx[3 * t + 1] && (Vector3.DistanceSquared(P[idx[3 * t]], c) <= r2 || Vector3.DistanceSquared(P[idx[3 * t + 1]], c) <= r2
                    || Vector3.DistanceSquared(P[idx[3 * t + 2]], c) <= r2)) res.Add(t);
            return res;
        }
        var root = new int[nv]; for (int i = 0; i < nv; i++) root[i] = i;
        int Find(int a) { while (root[a] != a) a = root[a] = root[root[a]]; return a; }
        var at = new Dictionary<(int, int, int), int>();
        for (int i = 0; i < nv; i++)
        {
            var k = ((int)MathF.Round(P[i].X * 2e4f), (int)MathF.Round(P[i].Y * 2e4f), (int)MathF.Round(P[i].Z * 2e4f));
            if (at.TryGetValue(k, out int o)) root[Find(i)] = Find(o); else at[k] = i;
        }
        for (int t = 0; 3 * t + 2 < idx.Length; t++)
        {
            if (idx[3 * t] == idx[3 * t + 1]) continue;               // folded away (left out)
            int a = Find(idx[3 * t]); root[Find(idx[3 * t + 1])] = a; root[Find(idx[3 * t + 2])] = a;
        }
        int rv = Find(v);
        for (int t = 0; 3 * t + 2 < idx.Length; t++) if (idx[3 * t] != idx[3 * t + 1] && Find(idx[3 * t]) == rv) res.Add(t);
        return res;
    }

    /// <summary>0.2.37: the triangles of a mesh (among tris; null = all) that the cuts take away.</summary>
    public static HashSet<int> CutTris(MdlFile m, int mesh, int[]? tris, IReadOnlyList<CutMark> marks)
    {
        var hit = new HashSet<int>();
        if (marks.Count == 0) return hit;
        var idx = m.ReadIndices(mesh);
        var pe = m.Element(mesh, VUsage.Position);
        if (pe == null) return hit;
        int nv = m.Meshes[mesh].VertexCount;
        var P = new Vector3[nv];
        for (int v = 0; v < nv; v++) { var q = m.ReadVec(mesh, pe, v); P[v] = new Vector3(q.X, q.Y, q.Z); }
        var list = tris ?? Enumerable.Range(0, idx.Length / 3).ToArray();
        // loose pieces (points at the same spot count as joined), built only if a mark needs them
        int[]? root = null;
        int Find(int a) { while (root![a] != a) a = root[a] = root[root[a]]; return a; }
        void Build()
        {
            root = new int[nv]; for (int v = 0; v < nv; v++) root[v] = v;
            var at = new Dictionary<(int, int, int), int>();
            for (int v = 0; v < nv; v++)
            {
                var k = ((int)MathF.Round(P[v].X * 2e4f), (int)MathF.Round(P[v].Y * 2e4f), (int)MathF.Round(P[v].Z * 2e4f));
                if (at.TryGetValue(k, out int o)) root[Find(v)] = Find(o); else at[k] = v;
            }
            foreach (int t in list)
            {
                if (3 * t + 2 >= idx.Length) continue;
                int a = Find(idx[3 * t]); root[Find(idx[3 * t + 1])] = a; root[Find(idx[3 * t + 2])] = a;
            }
        }
        foreach (var mk in marks)
        {
            float r2 = mk.Radius * mk.Radius;
            if (!mk.Piece)
            {
                foreach (int t in list)
                    if (3 * t + 2 < idx.Length && (Vector3.DistanceSquared(P[idx[3 * t]], mk.At) <= r2 || Vector3.DistanceSquared(P[idx[3 * t + 1]], mk.At) <= r2
                                                   || Vector3.DistanceSquared(P[idx[3 * t + 2]], mk.At) <= r2)) hit.Add(t);
                continue;
            }
            // the loose piece with a point nearest the mark (within the brush, at least 1 cm)
            int best = -1; float bd = MathF.Max(r2, 1e-4f);
            foreach (int t in list)
                for (int c = 0; c < 3 && 3 * t + c < idx.Length; c++)
                {
                    float d = Vector3.DistanceSquared(P[idx[3 * t + c]], mk.At);
                    if (d < bd) { bd = d; best = idx[3 * t + c]; }
                }
            if (best < 0) continue;
            if (root == null) Build();
            int rb = Find(best);
            foreach (int t in list) if (3 * t < idx.Length && Find(idx[3 * t]) == rb) hit.Add(t);
        }
        return hit;
    }

    public static int LeaveOut(MdlFile m, IEnumerable<AccessoryMerge.Piece> sections)
    {
        int n = 0;
        foreach (var g in sections.Where(s => s.Tris != null).GroupBy(s => s.Mesh))
        {
            var idx = m.ReadIndices(g.Key);
            foreach (int t in g.SelectMany(s => s.Tris!))
            {
                if (3 * t + 2 >= idx.Length) continue;
                idx[3 * t + 1] = idx[3 * t + 2] = idx[3 * t];
                n++;
            }
            m.WriteIndices(g.Key, idx);
        }
        return n;
    }

    /// <summary>A mashup saved as a mod of its own (decided 2026-12-11): everything the base hair's mod brings for this hairstyle
    /// (its model, materials, textures, skeleton and physics, and its EST edit), the mashup's model in place of the base's, and
    /// the added sections' files. Paths inside the new mod stay as the base mod has them. The base mod isn't touched.
    /// Returns path inside the new mod -> bytes, meta.json included.</summary>
    public static Dictionary<string, byte[]> PlanMod(string baseRoot, string modelRel, IReadOnlyList<string> modelGamePaths, int hairSet, byte[] model,
                                                     IReadOnlyDictionary<string, byte[]> extra, string name, string description, out List<string> notes,
                                                     int version = 1)
    {
        notes = new List<string>();
        var opts = new ModOptions(baseRoot);
        var conts = new List<ModOptions.Container>();
        if (opts.Default(false) is { } d) conts.Add(d);                         // always on with the mod
        foreach (var c in opts.AllProviding(modelRel)) if (!conts.Any(x => ReferenceEquals(x.Node, c.Node))) conts.Add(c);
        string hs = $"h{hairSet:D4}";
        // 0.2.43: clothing (hairSet 0) - the new mod takes everything the base mod's containers give, and all their edits
        // (EQP, EQDP, IMC...), so it can go on in place of the base mod without losing the outfit's other pieces
        bool Ours(string gp) { if (hairSet <= 0) return true; gp = gp.Replace('\\', '/').ToLowerInvariant(); return gp.Contains($"/obj/hair/{hs}/") || gp.Contains($"/skeleton/hair/{hs}/"); }
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);     // game path -> path in the base mod
        var est = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);       // race+gender -> the EST edit
        foreach (var c in conts)
        {
            if (c.Node["Files"] is JsonObject fo)
                foreach (var kv in fo)
                    if (Ours(kv.Key) && kv.Value is JsonValue v && v.TryGetValue<string>(out var rel)) files[kv.Key.Replace('\\', '/')] = rel;
            if (c.Node["Manipulations"] is JsonArray ma)
                foreach (var x in ma)
                {
                    var mm = x?["Manipulation"];
                    if (hairSet <= 0) { if (x != null) est[x.ToJsonString()] = x.DeepClone(); continue; }
                    if ((string?)x?["Type"] != "Est" || mm == null || (string?)mm["Slot"] != "Hair" || (int?)mm["SetId"] != hairSet) continue;
                    est[$"{mm["Race"]}|{mm["Gender"]}"] = x!.DeepClone();
                }
        }
        // textures its materials point at outside the hair's folder, when this mod brings them
        foreach (var mt in files.Where(f => f.Key.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)).Select(f => BackupStore.Inside(baseRoot, f.Value)).OfType<string>().Where(File.Exists)
                                .Select(File.ReadAllBytes).Concat(extra.Where(f => f.Key.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value)).ToList())
        {
            try
            {
                foreach (var t in MtrlFile.Read(mt).Textures)
                {
                    string gp = t.TrimStart('/').Replace('\\', '/');
                    if (!files.ContainsKey(gp) && !extra.ContainsKey(gp) && opts.FileFor(gp) is { } rel) files[gp] = rel;
                }
            }
            catch (Exception e) { notes.Add("A material couldn't be read: " + e.Message); }
        }
        var res = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var map = new JsonObject();
        foreach (var (gp, rel) in files.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
        {
            string rp = rel.Replace('\\', '/');
            var full = BackupStore.Inside(baseRoot, rp);
            if (full == null || !File.Exists(full)) { notes.Add($"{rp} is listed by the mod but isn't in its folder - left out."); continue; }
            if (!res.ContainsKey(rp)) res[rp] = File.ReadAllBytes(full);
            map[gp] = rp.Replace('/', '\\');
        }
        string mrel = modelRel.Replace('\\', '/');
        res[mrel] = model;
        foreach (var gp in modelGamePaths) map[gp.Replace('\\', '/')] = mrel.Replace('/', '\\');
        foreach (var (gp, b) in extra)
        {
            string rel = $"{AccessoryMerge.Folder}/{gp}";
            res[rel] = b;
            map[gp] = rel.Replace('/', '\\');
        }
        var meta = new JsonObject
        {
            ["FileVersion"] = 4, ["Identifier"] = Guid.NewGuid().ToString(), ["LastWrite"] = DateTime.UtcNow.ToString("o"),
            ["Name"] = name, ["Author"] = "Tailor", ["Description"] = description, ["Version"] = $"{Math.Max(1, version)}.0", ["Website"] = "",
            ["ModTags"] = new JsonArray(),
            ["DefaultData"] = new JsonObject { ["Files"] = map, ["FileSwaps"] = new JsonObject(), ["Manipulations"] = new JsonArray(est.Values.ToArray()) },
        };
        res[ModOptions.MetaFile] = System.Text.Encoding.UTF8.GetBytes(meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return res;
    }

    static readonly System.Text.RegularExpressions.Regex VersionTail = new(@"(\s+v\d+|\s+\(\d+\))+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    /// <summary>A name without a version on its end ("Hair mashup v3" -> "Hair mashup").</summary>
    public static string BaseName(string name) => VersionTail.Replace(name.Trim(), "").Trim();

    /// <summary>0.2.40: the next version of a mashup: each save is a new mod (nothing is overwritten), "name v2", "name v3"...
    /// The first save is plain "name". Versions already in the mod folder (any "name", "name vN" or "name (N)") count.
    /// Returns the folder, the name Penumbra shows, and the version number.</summary>
    public static (string folder, string name, int version) NextVersion(string modDirectory, string name)
    {
        string b = BaseName(name);
        if (b.Length == 0) b = "Tailor mashup";
        var bad = Path.GetInvalidFileNameChars();
        string safe = new string(b.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim().TrimEnd('.');
        if (safe.Length == 0) safe = "Tailor mashup";
        int top = 0;
        try
        {
            if (Directory.Exists(modDirectory))
                foreach (var d in Directory.EnumerateDirectories(modDirectory))
                {
                    string f = Path.GetFileName(d);
                    if (!string.Equals(BaseName(f), safe, StringComparison.OrdinalIgnoreCase)) continue;
                    var m = System.Text.RegularExpressions.Regex.Match(f, @"(?:v|\()(\d+)\)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    top = Math.Max(top, m.Success && f.Length > safe.Length ? int.Parse(m.Groups[1].Value) : 1);
                }
        }
        catch { }
        int v = top + 1;
        string folder = v == 1 ? safe : $"{safe} v{v}";
        while (Directory.Exists(Path.Combine(modDirectory, folder))) folder = $"{safe} v{++v}";
        return (folder, v == 1 ? b : $"{b} v{v}", v);
    }

    /// <summary>The folders of every version of a mashup (to turn the older ones off when a new one goes on).</summary>
    public static List<string> Versions(string modDirectory, string name)
    {
        var res = new List<string>();
        string b = BaseName(name);
        try
        {
            foreach (var d in Directory.EnumerateDirectories(modDirectory))
                if (string.Equals(BaseName(Path.GetFileName(d)), b, StringComparison.OrdinalIgnoreCase)) res.Add(Path.GetFileName(d));
        }
        catch { }
        return res;
    }

    /// <summary>A folder name for a new mod: the name without the characters Windows refuses, made unique in the mod folder.</summary>
    public static string FreeFolder(string modDirectory, string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        string b = new string(name.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim().TrimEnd('.');
        if (b.Length == 0) b = "Tailor mashup";
        string f = b; int n = 2;
        while (Directory.Exists(Path.Combine(modDirectory, f))) f = $"{b} ({n++})";
        return f;
    }
}

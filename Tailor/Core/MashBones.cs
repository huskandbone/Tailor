// Tailor - 0.2.90: the bones added hair brings into a mashup, taken from the skeleton its mod really loads.
//
// Before, the bones were looked up by the number in their names, in the game's own hairstyle of that number. Hair that had been
// given bones rides a skeleton of its own: Tailor's locks, a joined skeleton, physics with changes. Those bones weren't found (or
// were found in their plain form), or clashed with the same names on the hair being mashed, and the hair ended up on whichever
// bone was nearest. Now every added hair's bones go in under names of their own (m1_, m2_...) with their own physics, so nothing
// clashes, whatever bones the hair under it has or gets later (Held, Auto, a game skeleton).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public sealed class MashBones
{
    /// <summary>A bone an added hair brought: j_ex_h0150_m2_ke_f is h0150's ke_f, brought by the second one.</summary>
    public static readonly Regex Brought = new(@"^j_ex_h\d{4}_m\d+_", RegexOptions.Compiled);

    /// <summary>A hair skeleton and its physics, as the added hair's mod (or the game) has them.</summary>
    public sealed class Kit
    {
        public int Skel; public byte[] Sklb = Array.Empty<byte>(), Phyb = Array.Empty<byte>();
        public bool Same(Kit o) => Skel == o.Skel && Sklb.AsSpan().SequenceEqual(o.Sklb) && Phyb.AsSpan().SequenceEqual(o.Phyb);
    }

    sealed class Bring { public Kit Kit = null!; public int No; public HashSet<string> Need = new(StringComparer.Ordinal); public Dictionary<string, string> Names = new(StringComparer.Ordinal); }
    readonly List<Bring> _all = new();
    int _first = 1;
    public bool Any => _all.Count > 0;
    public int Bones => _all.Sum(b => b.Names.Count);
    public string Says => "with the bones its added sections came with (" + string.Join(", ", _all.Select(b => $"h{b.Kit.Skel:D4}").Distinct()) + ")";

    /// <summary>taken: the bone names the hair being mashed has already (numbers used in an earlier mashup aren't used again).</summary>
    public MashBones(IEnumerable<string> taken) { foreach (var n in taken) if (Regex.Match(n, @"^j_ex_h\d{4}_m(\d+)_") is { Success: true } x) _first = Math.Max(_first, int.Parse(x.Groups[1].Value) + 1); }

    static List<SkelBone> BonesOf(byte[] sklb) => HkSkeleton.Bones(HkTagFile.Read(SklbFile.Read(sklb).Havok));
    static bool IsEx(string n) => HairRig.ExParts(n) != null;

    /// <summary>Takes the bones a hair rides from its skeleton (kits: the one it loads first, then others its names point at).
    /// Returns old name -> new name; a hair bone that's in none of them isn't in it (that weight goes on the hair under it).</summary>
    public Dictionary<string, string> Add(IEnumerable<string> rides, IReadOnlyList<Kit> kits)
    {
        var left = rides.Where(IsEx).ToHashSet(StringComparer.Ordinal); var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kit in kits)
        {
            if (left.Count == 0) break;
            var bones = BonesOf(kit.Sklb); var have = bones.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
            var take = left.Where(have.Contains).ToHashSet(StringComparer.Ordinal); if (take.Count == 0) continue;
            var b0 = _all.FirstOrDefault(x => x.Kit.Same(kit)); bool fresh = b0 == null; b0 ??= new Bring { Kit = kit, No = _first + _all.Count };
            b0.Need.UnionWith(take); Grow(b0, bones); if (fresh) _all.Add(b0);
            foreach (var n in b0.Need) if (!b0.Names.ContainsKey(n)) b0.Names[n] = NameOf(b0, n);
            foreach (var n in take) res[n] = b0.Names[n];
            left.ExceptWith(take);
        }
        return res;
    }

    /// <summary>0.3.0: the same bones so far, to try adding more on (this one stays as it is).</summary>
    public MashBones Copy()
    {
        var c = new MashBones(Array.Empty<string>()) { _first = _first };
        foreach (var b in _all) c._all.Add(new Bring { Kit = b.Kit, No = b.No, Need = new(b.Need, StringComparer.Ordinal), Names = new(b.Names, StringComparer.Ordinal) });
        return c;
    }

    /// <summary>The names of every brought bone (hair on them stays on them).</summary>
    public HashSet<string> Names() => _all.SelectMany(b => b.Names.Values).ToHashSet(StringComparer.Ordinal);

    /// <summary>The bones part of a mesh rides (tris: those triangles; null: all of it).</summary>
    public static HashSet<string> Rides(MdlFile m, int mesh, IReadOnlyList<int>? tris)
    {
        var res = new HashSet<string>(StringComparer.Ordinal); var me = m.Meshes[mesh]; if (me.BoneTableIndex >= m.BoneTables.Count) return res;
        var t = m.BoneTables[me.BoneTableIndex]; var idx = m.ReadIndices(mesh);
        var pts = tris == null ? Enumerable.Range(0, me.VertexCount) : tris.Where(x => x >= 0 && 3 * x + 2 < idx.Length).SelectMany(x => new[] { (int)idx[3 * x], (int)idx[3 * x + 1], (int)idx[3 * x + 2] }).Distinct();
        foreach (int v in pts) if (v < me.VertexCount) foreach (var (sl, w) in m.ReadWeights(mesh, v)) if (w > 0 && sl < t.Count && t[sl] < m.BoneNames.Count) res.Add(m.BoneNames[t[sl]]);
        return res;
    }

    /// <summary>The skeletons a mod's hair may ride, the one it loads first: by the option that brings the model (modelRel, inside the
    /// mod), its EST edit and its own files, then the game's table, then by the numbers in its bones' names.</summary>
    public static List<Kit> KitsOf(ModOptions mod, string modDir, string modelRel, string gamePath, string rigRace, IEnumerable<string> rides, Func<string, byte[]?> game)
    {
        int set = Est.HairSetOf(new[] { gamePath }); var res = new List<Kit>(); var seen = new HashSet<string>();
        var races = new[] { rigRace, Regex.Match(gamePath, @"c\d{4}").Value }.Where(r => r.Length > 0 && Est.Names(r) != null).Distinct().ToList();
        var by = modelRel.Length > 0 ? mod.AllProviding(modelRel) : new List<ModOptions.Container>();
        string? In(string p) { foreach (var c in by) if (c.Node["Files"] is System.Text.Json.Nodes.JsonObject fs) foreach (var kv in fs) if (string.Equals(kv.Key.Replace('\\', '/').TrimStart('/'), p, StringComparison.OrdinalIgnoreCase) && kv.Value is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var r) && r.Length > 0) return r.Replace('\\', '/').TrimStart('/'); return null; }
        byte[]? Get(string p) => (In(p) ?? mod.FileFor(p)) is { } rel && File.Exists(Path.Combine(modDir, rel)) ? File.ReadAllBytes(Path.Combine(modDir, rel)) : game(p);
        int? EstOf(string race) { foreach (var c in by) if (c.Node["Manipulations"] is System.Text.Json.Nodes.JsonArray a) foreach (var n in a) if (Est.IsHairEst(n, race, set) && n!["Manipulation"]!["Entry"] is System.Text.Json.Nodes.JsonValue e && e.TryGetValue<int>(out int k)) return k; return mod.HairEst(race, set); }
        void Take(string race, int n)
        {
            if (n <= 0 || !seen.Add($"{race}|{n}") || Get(Est.SkeletonPath(race, n)) is not { } sk) return;
            var kit = new Kit { Skel = n, Sklb = sk, Phyb = Get(Est.PhysicsPath(race, n)) ?? new PhybDoc { Version = 0 }.Write() };
            if (!res.Any(kit.Same)) res.Add(kit);
        }
        foreach (var r in races) if (EstOf(r) is { } n) Take(r, n);
        var table = game(Est.HairPath) is { } eb ? Est.Read(eb) : new Dictionary<(int, int), int>();
        foreach (var r in races) if (table.TryGetValue((set, int.Parse(r[1..])), out int n)) Take(r, n);
        foreach (int n in rides.Select(HairRig.ExParts).Where(x => x != null).Select(x => int.Parse(x!.Value.num)).Distinct().OrderBy(x => x)) foreach (var r in races) Take(r, n);
        return res;
    }

    static string NameOf(Bring b, string n)
    {
        var (num, rest) = HairRig.ExParts(n)!.Value; string to = $"j_ex_h{num}_m{b.No}_{rest}";
        return to.Length <= 31 ? to : $"j_ex_h{num}_m{b.No}_x{b.Names.Count}";
    }

    /// <summary>What those bones need besides: the ones they hang on, the rest of their locks' physics, and what its shapes sit on.</summary>
    static void Grow(Bring b, List<SkelBone> bones)
    {
        var at = new Dictionary<string, SkelBone>(StringComparer.Ordinal); foreach (var x in bones) at.TryAdd(x.Name, x);
        var doc = PhybDoc.Read(b.Kit.Phyb); int was;
        do
        {
            was = b.Need.Count;
            foreach (var n in b.Need.ToList()) for (var x = at.GetValueOrDefault(n); x != null && x.Parent >= 0; x = bones[x.Parent]) if (IsEx(bones[x.Parent].Name)) b.Need.Add(bones[x.Parent].Name);
            foreach (var s in SimsOf(doc, b.Need))
            {
                foreach (var n in s.Chains.SelectMany(c => c.Nodes).Select(n => n.Bone).Concat(s.Attracts.Select(a => PhybDoc.Str(a, 0))).Concat(s.Pins.Select(a => PhybDoc.Str(a, 0)))) if (IsEx(n) && at.ContainsKey(n)) b.Need.Add(n);
                var uses = ShapesOf(s); foreach (var (list, ends) in Shapes(doc)) foreach (var sh in list) if (uses.Contains(PhybDoc.Str(sh, 0))) foreach (int e in ends) if (PhybDoc.Str(sh, e) is var n && IsEx(n) && at.ContainsKey(n)) b.Need.Add(n);
            }
        } while (b.Need.Count > was);
    }
    static List<PhybSimDoc> SimsOf(PhybDoc d, HashSet<string> need) => d.Sims.Where(s => s.Chains.Any(c => c.Nodes.Any(n => need.Contains(n.Bone)))).ToList();
    static HashSet<string> ShapesOf(PhybSimDoc s) => s.Collisions.Concat(s.CollisionConnectors).Concat(s.Chains.SelectMany(c => c.Collisions)).Select(c => c.Name).Concat(s.PostAlignments.Select(p => PhybDoc.Str(p, 0))).Where(n => n.Length > 0).ToHashSet(StringComparer.Ordinal);
    static (List<byte[]> list, int[] ends)[] Shapes(PhybDoc d) => new[] { (d.Capsules, new[] { 32, 64 }), (d.Ellipsoids, new[] { 32 }), (d.NormalPlanes, new[] { 32 }), (d.ThreePointPlanes, new[] { 32, 64, 96 }), (d.Spheres, new[] { 32 }) };
    static void Rename(byte[] b, int p, string to) { Array.Clear(b, p, 32); PhybDoc.Name(b, p, to); }

    /// <summary>A skeleton and physics with the brought bones added. Neither of the ones given is changed.</summary>
    public (byte[] sklb, byte[] phyb) Onto(byte[] sklb, byte[] phyb)
    {
        var sk = SklbFile.Read(sklb); var hk = HkTagFile.Read(sk.Havok); var bones = HkSkeleton.Bones(hk); var doc = PhybDoc.Read(phyb);
        if (doc.Version == 0) { var v = _all.Select(b => PhybDoc.Read(b.Kit.Phyb)).FirstOrDefault(x => x.Version != 0); if (v != null) { doc.Version = v.Version; doc.DataType = v.DataType; } }
        var index = new Dictionary<string, int>(StringComparer.Ordinal); for (int i = 0; i < bones.Count; i++) index.TryAdd(bones[i].Name, i);
        foreach (var b in _all)
        {
            var theirs = BonesOf(b.Kit.Sklb);
            for (int i = 0; i < theirs.Count; i++)
            {
                var x = theirs[i]; if (!b.Names.TryGetValue(x.Name, out var nm) || index.ContainsKey(nm)) continue;
                // where it hangs: the bone above it, or the nearest one further up that's here too
                var local = x.Local; int up = x.Parent; int pi = -1;
                while (up >= 0) { if (index.TryGetValue(b.Names.GetValueOrDefault(theirs[up].Name, theirs[up].Name), out pi)) break; local *= theirs[up].Local; up = theirs[up].Parent; pi = -1; }
                if (pi < 0) throw new InvalidDataException($"{x.Name} (hair skeleton h{b.Kit.Skel:D4}) has nothing to hang on");
                var add = new SkelBone { Name = nm, Parent = pi, T = x.T, R = x.R, S = x.S };
                if (up != x.Parent && Matrix4x4.Decompose(local, out var s, out var r, out var t)) { add.T = t; add.R = r; add.S = s; }
                index[nm] = bones.Count; bones.Add(add);
            }
            Physics(doc, PhybDoc.Read(b.Kit.Phyb), b);
        }
        sk.Havok = HkSkeleton.Rewrite(hk, bones);
        return (sk.Write(), doc.Write());
    }

    static void Physics(PhybDoc to, PhybDoc from, Bring b)
    {
        string N(string n) => b.Names.GetValueOrDefault(n, n);
        var sims = SimsOf(from, b.Need); var uses = sims.SelectMany(ShapesOf).ToHashSet(StringComparer.Ordinal); var have = to.ShapeNames().ToHashSet(StringComparer.Ordinal);
        var named = new Dictionary<string, string>(StringComparer.Ordinal); var mine = Shapes(from); var dest = Shapes(to);
        for (int k = 0; k < mine.Length; k++)
            foreach (var shape in mine[k].list)
            {
                string n = PhybDoc.Str(shape, 0); if (!uses.Contains(n) || named.ContainsKey(n)) continue;
                var put = (byte[])shape.Clone(); foreach (int e in mine[k].ends) if (PhybDoc.Str(put, e) is var on && N(on) != on) Rename(put, e, N(on));
                bool tailors = n.StartsWith("tlr_", StringComparison.Ordinal);      // new bones made on the hair later take those out
                if (!tailors && dest[k].list.Any(x => x.AsSpan().SequenceEqual(put))) { named[n] = n; continue; }        // the very same shape is there already
                string nn = n; if (tailors || have.Contains(nn)) { nn = $"m{b.No}_{n}"; if (nn.Length > 31) nn = nn[..31]; for (int i = 0; have.Contains(nn); i++) nn = $"m{b.No}_shape{i}"; Rename(put, 0, nn); }
                named[n] = nn; have.Add(nn); dest[k].list.Add(put);
            }
        foreach (var s in sims)
        {
            foreach (var c in s.Collisions.Concat(s.CollisionConnectors).Concat(s.Chains.SelectMany(x => x.Collisions))) if (named.TryGetValue(c.Name, out var nn)) c.Name = nn;
            foreach (var n in s.Chains.SelectMany(c => c.Nodes)) n.Bone = N(n.Bone);
            foreach (var l in new[] { s.Attracts, s.Pins }) foreach (var a in l) if (PhybDoc.Str(a, 0) is var n && N(n) != n) Rename(a, 0, N(n));
            foreach (var p in s.PostAlignments) if (PhybDoc.Str(p, 0) is var n && named.TryGetValue(n, out var nn) && nn != n) Rename(p, 0, nn);
            to.Sims.Add(s);
        }
    }

    /// <summary>The finished files: f (what the hair under it has or gets; null: its own skeleton) with the brought bones, as one
    /// skeleton of the hairstyle's own. read: a skeleton's files by number (0: the hair's own).</summary>
    public HairBoneFiles Finish(HairBoneFiles? f, string race, int hairSet, Func<int, (byte[]? sklb, byte[]? phyb)> read)
    {
        var (sk, ph) = f == null || f.PhybOnly ? read(0) : f.EstOnly ? read(f.Skel) : (f.Sklb, f.Phyb);
        if (f is { PhybOnly: true }) ph = f.Phyb;
        if (sk == null || sk.Length == 0)
        {
            // the hair under it has no skeleton: the added hair's, with nothing on it but the head
            var k = _all[0].Kit; var s = SklbFile.Read(k.Sklb); var hk = HkTagFile.Read(s.Havok); var keep = new List<SkelBone>(); var all = HkSkeleton.Bones(hk); var at = new Dictionary<int, int>();
            for (int i = 0; i < all.Count; i++) if (!IsEx(all[i].Name)) { at[i] = keep.Count; keep.Add(new SkelBone { Name = all[i].Name, Parent = all[i].Parent >= 0 && at.TryGetValue(all[i].Parent, out int p) ? p : -1, T = all[i].T, R = all[i].R, S = all[i].S }); }
            s.Havok = HkSkeleton.Rewrite(hk, keep); sk = s.Write(); ph = null;
        }
        var (sklb, phyb) = Onto(sk, ph is { Length: > 0 } ? ph : new PhybDoc { Version = 0 }.Write());
        string made = f == null ? Says : $"{f.BoneNoteShort}, {Says}";
        var res = f?.Copy() ?? new HairBoneFiles(); res.Race = race; res.HairSet = hairSet; res.Skel = hairSet; res.Sklb = sklb; res.Phyb = phyb;
        res.EstOnly = res.PhybOnly = res.Added = false; res.HeldFor = null; res.Made = made; res.HeldShort = made; res.Bones = (f?.Bones ?? 0) + Bones;
        return res;
    }

    /// <summary>The same model with its bones under their new names (its weights go along).</summary>
    public static MdlFile Renamed(MdlFile m, IReadOnlyDictionary<string, string> names)
    {
        var c = MdlFile.Read(m.Write()); for (int i = 0; i < c.BoneNames.Count; i++) if (names.TryGetValue(c.BoneNames[i], out var n)) c.BoneNames[i] = n;
        return c;
    }
}

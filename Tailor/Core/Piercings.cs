// Tailor - Neolithe's piercings on any piece (0.2.78). Every Neolithe body shape you have installed
// carries the devkit's piercings, already lying on that shape's skin: tops the collarbone, chest, nipple and belly ones, legs
// the hip ones and (GEN A / GEN B) the two lower ones. Tailor takes them from the shape a piece fits, so they sit where they
// should; for a piece made for another women's body they are refitted to that body first, the same way clothes are.
// Nothing of Neolithe's is in Tailor: the points come from your installed mod, and their colour is the one picked there.
// 0.4.0: every single piece on its own (left and right, each dermal, the dangle), in any look the installed body has: which looks there are, what
// they're called and what goes with what is read from that mod's own options (BodyLooks), which pieces there are from the shapes themselves.
// 0.4.4: picked and switched in groups, as the body itself switches them (top collarbones, bottom collarbones...); on legs all hips are one and all of
// the back is one. The single pieces stay known inside their group: each is fitted to the skin by itself, and an outfit saved with single ones opens.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class Piercings
{
    public const string Body = "Neolithe";
    /// <summary>The material every Neolithe body draws them with (the game turns c0201 into your own race).</summary>
    public const string MaterialPath = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_neolithe_piercings.mtrl";

    /// <summary>One of a body's piercings: its name here, and the attribute the body shapes mark it with.</summary>
    public sealed record Kind(string Key, string Name, string Attr, bool Legs)
    {
        /// <summary>Where it is on the body: the heading it's listed under.</summary>
        public string Place { get; init; } = "";
        /// <summary>One of its pieces ("Hip": "Hip, left upper").</summary>
        public string One { get; init; } = "";
        /// <summary>All of it is one piece, however many bits it has (a dangle's charms).</summary>
        public bool Single { get; init; }
    }

    public const string Collarbones = "Collarbones", Chest = "Chest", Belly = "Belly", Navel = "Belly button", Hips = "Hips", Back = "Back", Other = "Other";
    public static readonly string[] Places = { Collarbones, Chest, Belly, Navel, Hips, Back, Other };

    public static readonly Kind[] All =
    {
        new("collar", "Collarbones, top", "atr_tv_a", false) { Place = Collarbones, One = "Collarbone top" }, new("collarwide", "Collarbones, bottom", "atr_tv_h", false) { Place = Collarbones, One = "Collarbone bottom" },
        new("chest", "Chest", "atr_tv_b", false) { Place = Chest, One = "Chest" }, new("nipples", "Nipples", "atr_tv_c", false) { Place = Chest, One = "Nipple" }, new("nipplehearts", "Nipple hearts", "atr_tv_d", false) { Place = Chest, One = "Nipple heart" },
        new("belly", "Belly, above the navel", "atr_tv_e", false) { Place = Belly, One = "Above the navel" }, new("navel", "Belly button", "atr_tv_f", false) { Place = Navel, One = "Belly button", Single = true },
        new("navelheart", "Belly button dangle", "atr_tv_g", false) { Place = Navel, One = "Belly button dangle", Single = true },
        new("hips", "Hips", "atr_dv_e", true) { Place = Hips, One = "Hip" }, new("christina", "Christina", "atr_dv_f", true) { Place = Hips, One = "Christina", Single = true }, new("hood", "Vertical hood", "atr_dv_g", true) { Place = Hips, One = "Vertical hood", Single = true },
    };

    /// <summary>A kind this list doesn't have, as the body names it ("PIERCINGS: Back dimples").</summary>
    static Kind Unknown(string attr, string says)
    {
        string plain = Regex.Replace(Regex.Replace(says, @"^[^:]*:\s*", ""), @"\s*\([^)]*\)", "").Trim(), w = says.ToLowerInvariant(); bool legs = attr.StartsWith("atr_dv", StringComparison.OrdinalIgnoreCase);
        bool below = w.Contains("below") && (w.Contains("belly") || w.Contains("navel"));
        string place = w.Contains("collar") ? Collarbones : w.Contains("button") || w.Contains("navel") && !below ? Navel : w.Contains("belly") ? Belly : w.Contains("chest") || w.Contains("nipple") ? Chest : w.Contains("hip") ? Hips : w.Contains("back") || w.Contains("dimple") ? Back : Other;
        string one = below ? "Below the navel" : plain.Length == 0 ? "Piercing " + attr[^1..] : plain.EndsWith('s') && !plain.EndsWith("ss") ? plain[..^1] : plain;
        return new Kind(attr.ToLowerInvariant(), below ? "Below the navel" : plain.Length == 0 ? one : plain, attr, legs) { Place = place, One = one };
    }

    static bool IsPiercing(string material) => material.Contains("neolithe_piercings", StringComparison.OrdinalIgnoreCase);
    static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
    static string MatOf(MdlFile m, int mi) => m.Meshes[mi].MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[m.Meshes[mi].MaterialIndex] : "";
    static readonly Regex KindTag = new(@"^atr_[td]v_[a-j]$", RegexOptions.IgnoreCase);

    /// <summary>Which group a kind belongs to: its own switch, except that on legs all hips are one and all of the back is one (whatever number of
    /// switches the body has for them). A kind that's one piece is by itself.</summary>
    public static string GroupOf(Kind k) => !k.Single && k.Legs && k.Place == Hips ? "hips" : !k.Single && k.Legs && k.Place == Back ? "back" : k.Key;

    /// <summary>Triangles of one mesh.</summary>
    public sealed record Bits(int Mesh, int[] Tris)
    {
        /// <summary>0.4.4: which single piece of a group they are, when that one was put somewhere else than the body has it (Place).</summary>
        public string Side { get; init; } = "";
        public Matrix4x4? Place { get; init; }
    }

    /// <summary>One look of a kind as a body shape has it: every part of it, whatever material (parts without triangles are left out).</summary>
    public sealed record Found(Kind Kind, BodyLooks.Look Look, IReadOnlyList<BodyLooks.Need> Needs, IReadOnlyList<Bits> Bits);

    /// <summary>The piercings a body shape carries, look by look.</summary>
    public static List<Found> In(MdlFile shape, BodyLooks? looks = null)
    {
        looks ??= new BodyLooks(); var res = new List<(Kind kind, BodyLooks.Look look, IReadOnlyList<BodyLooks.Need> needs, List<Bits> bits)>();
        foreach (int mi in shape.LodMeshes(0))
        {
            if (!IsPiercing(MatOf(shape, mi)) && !BodySurface.IsJewellery(shape, mi)) continue;
            var me = shape.Meshes[mi];
            for (int si = me.SubMeshIndex; si < me.SubMeshIndex + me.SubMeshCount && si < shape.Submeshes.Count; si++)
            {
                var sm = shape.Submeshes[si]; if (sm.IndexCount < 3) continue;
                var attrs = shape.AttributesOf(sm.AttributeMask).ToList(); if (attrs.FirstOrDefault(KindTag.IsMatch) is not { } tag) continue;
                var kind = All.FirstOrDefault(k => k.Attr.Equals(tag, StringComparison.OrdinalIgnoreCase)) ?? Unknown(tag, looks.Names.GetValueOrDefault(tag, ""));
                var (of, needs) = looks.Of(attrs); var tris = Enumerable.Range((int)(sm.IndexOffset - me.StartIndex) / 3, (int)sm.IndexCount / 3).ToArray();
                foreach (var look in of)
                {
                    int i = res.FindIndex(r => r.kind.Key == kind.Key && r.look.Style == look.Style && r.look.Key == look.Key); if (i < 0) { i = res.Count; res.Add((kind, look, needs, new())); }
                    int j = res[i].bits.FindIndex(b => b.Mesh == mi); if (j < 0) res[i].bits.Add(new Bits(mi, tris)); else res[i].bits[j] = new Bits(mi, res[i].bits[j].Tris.Concat(tris).ToArray());
                }
            }
        }
        // the same parts whatever the look: it has none of its own, it just goes with some of that style's (a dermal no ring hangs over)
        static bool Same(List<Bits> x, List<Bits> y) => x.Count == y.Count && x.Zip(y).All(b => b.First.Mesh == b.Second.Mesh && b.First.Tris.SequenceEqual(b.Second.Tris));
        foreach (var g in res.Where(r => r.look.Style.Length > 0).GroupBy(r => (r.kind.Key, r.look.Style)).Select(g => g.ToList()).Where(g => g.Count > 1 && g.All(r => Same(r.bits, g[0].bits))).ToList())
        {
            res[res.IndexOf(g[0])] = (g[0].kind, BodyLooks.Look.Plain, g[0].needs.Append(new BodyLooks.Need(g[0].look.Style, g.Select(r => r.look.Key).ToList())).ToList(), g[0].bits); foreach (var r in g.Skip(1)) res.Remove(r);
        }
        // the looks in the mod's order
        return res.OrderBy(r => looks.Styles.FirstOrDefault(s => s.Name == r.look.Style)?.Looks.ToList().FindIndex(l => l.Key == r.look.Key) ?? 0).Select(r => new Found(r.kind, r.look, r.needs, r.bits)).ToList();
    }

    /// <summary>One piece in one look, as it can go on the open piece.</summary>
    public sealed class Offer
    {
        public Spot Spot = null!; public BodyLooks.Look Look = BodyLooks.Look.Plain; public IReadOnlyList<BodyLooks.Need> Needs = Array.Empty<BodyLooks.Need>();
        public Kind Kind => Spot.Kind;
        public string File = "", GamePath = "", Mod = "";          // the model it's taken from (a body shape, or that shape refitted to another body), and its mod
        public MdlFile Src = null!;
        public IReadOnlyList<Bits> Bits = Array.Empty<Bits>();
        public float Under;                              // how much of it lies under the piece's cloth, 0 - 1
        public bool Has;                                 // the piece has this one already
        public bool Hidden => Under > 0.85f;
        public bool Partly => Under is > 0.3f and <= 0.85f;
        public List<Vector3> Points() => Bits.SelectMany(b => PointsOf(Src, b.Mesh, b.Tris)).ToList();
        /// <summary>0.4.4: a group's: each of its single pieces in this look (as the group's Sides). None: it's one piece.</summary>
        public IReadOnlyList<Offer> Parts = Array.Empty<Offer>();
        /// <summary>The single pieces, each somewhere of its own (by the piece's key; not there or null: where the body has it).</summary>
        public IReadOnlyList<Bits> BitsAt(IReadOnlyDictionary<string, Matrix4x4?> places) => Parts.Count == 0 || places.Values.All(p => p == null) ? Bits : Parts.SelectMany(p => p.Bits.Select(b => b with { Side = p.Spot.Key, Place = places.GetValueOrDefault(p.Spot.Key) })).ToList();
        /// <summary>The materials it's drawn with.</summary>
        public IEnumerable<string> Materials => MaterialsOf(Src, Bits.Select(b => b.Mesh));
    }

    /// <summary>What one tick puts on (a group, or a piece that is one by itself) and the looks there are for it.</summary>
    public sealed class Spot
    {
        public string Key = "", Name = ""; public Kind Kind = All[0]; public bool Own = true;      // Own: on the piece's own half (a belly on a top)
        public readonly List<Offer> Looks = new(); public string Default = "";
        public Offer At(string look) => Looks.FirstOrDefault(o => o.Look.Key == look) ?? Looks.FirstOrDefault(o => o.Look.Key == Default) ?? Looks[0];
        public Offer? Has => Looks.FirstOrDefault(o => o.Has);
        /// <summary>It hangs from the belly button's piece: each of those has its own.</summary>
        public bool Hangs => Kind.Key == Dangle;
        /// <summary>0.4.4: the single pieces of a group. None: it's one piece.</summary>
        public IReadOnlyList<Spot> Sides = Array.Empty<Spot>();
        /// <summary>A single piece's place in its group ("left upper").</summary>
        public string Side => Name.IndexOf(", ", StringComparison.Ordinal) is var i and >= 0 ? Name[(i + 2)..] : Name;
    }
    /// <summary>The single pieces of all these.</summary>
    public static IEnumerable<Spot> Singles(IEnumerable<Spot> spots) => spots.SelectMany(s => s.Sides.Count > 0 ? s.Sides : new[] { s });
    /// <summary>The group or the single piece with this key.</summary>
    public static Spot? Find(IEnumerable<Spot> spots, string key) => spots.FirstOrDefault(s => s.Key == key) ?? Singles(spots).FirstOrDefault(s => s.Key == key);

    /// <summary>Whether a row is, or has in it, what one of the body's own switches turns on.</summary>
    public static bool OfKind(Spot s, string kind) => s.Kind.Key == kind || s.Sides.Any(x => x.Kind.Key == kind);

    /// <summary>Single pieces put in their groups, in the order they come.</summary>
    static List<Spot> Grouped(IEnumerable<Spot> singles)
    {
        var res = new List<Spot>();
        foreach (var g in singles.GroupBy(s => (GroupOf(s.Kind), s.Own)))
        {
            var sides = g.ToList(); var k = sides[0].Kind; if (k.Single) { res.AddRange(sides); continue; }
            if (g.Key.Item1 != k.Key) k = All.FirstOrDefault(a => a.Key == g.Key.Item1) ?? new Kind(g.Key.Item1, k.Place, k.Attr, k.Legs) { Place = k.Place, One = k.One };
            var spot = new Spot { Key = k.Key, Name = k.Name, Kind = k, Own = g.Key.Own, Sides = sides };
            // a look all of them have (pieces of two switches: the same look by its name; one without looks goes with any)
            static Offer? Like(Spot s, Offer o) => s.Looks.FirstOrDefault(l => l.Look.Key == o.Look.Key) ?? s.Looks.FirstOrDefault(l => l.Look.Name.Length > 0 && l.Look.Name == o.Look.Name) ?? (s.Looks.Count == 1 && s.Looks[0].Look.Style.Length == 0 ? s.Looks[0] : null);
            var lead = sides.MaxBy(s => s.Looks.Count)!; var looks = lead.Looks.Select(l => (l.Look, parts: sides.Select(s => Like(s, l)).OfType<Offer>().ToList())).Where(x => x.parts.Count == sides.Count).ToList();
            if (looks.Count == 0) looks.Add((lead.At(lead.Default).Look, sides.Select(s => s.At(s.Default)).ToList()));
            foreach (var (look, parts) in looks)
            {
                int all = parts.Sum(p => p.Bits.Sum(b => b.Tris.Length)); var a = parts[0];
                spot.Looks.Add(new Offer
                {
                    Spot = spot, Look = look, Needs = parts.SelectMany(p => p.Needs).Distinct().ToList(), File = a.File, GamePath = a.GamePath, Mod = a.Mod, Src = a.Src, Parts = parts, Has = parts.Any(p => p.Has), Under = parts.Sum(p => p.Under * p.Bits.Sum(b => b.Tris.Length)) / Math.Max(1, all),
                    Bits = parts.SelectMany(p => p.Bits).GroupBy(b => b.Mesh).Select(b => new Bits(b.Key, b.SelectMany(x => x.Tris).Distinct().OrderBy(t => t).ToArray())).ToList(),
                });
            }
            spot.Default = spot.Looks.Any(l => l.Look.Key == lead.Default) ? lead.Default : spot.Looks[0].Look.Key; res.Add(spot);
        }
        return res;
    }
    public const string NavelKey = "navel", Dangle = "navelheart";

    /// <summary>The kinds of a body shape taken apart into single pieces: what's on one spot, the same spot in every look.</summary>
    static List<(Kind kind, string key, string name, List<(Found look, List<Bits> bits)> looks)> Spots(MdlFile m, IEnumerable<Found> found)
    {
        var res = new List<(Kind, string, string, List<(Found, List<Bits>)>)>();
        foreach (var kind in found.GroupBy(f => f.Kind.Key))
        {
            var k = kind.First().Kind; var parts = new List<(Found f, List<(int mesh, LooseBits.Bit bit)> bits, List<Vector3> pts, Vector3 lo, Vector3 hi)>();
            foreach (var f in kind)
            {
                var bits = f.Bits.SelectMany(b => LooseBits.Of(m, b.Mesh, b.Tris).Select(x => (b.Mesh, x))).ToList(); if (bits.Count == 0) continue;
                var pts = bits.Select(b => { var pe = m.Element(b.Mesh, VUsage.Position)!; return (IReadOnlyList<Vector3>)b.x.Points.Select(v => V3(m.ReadVec(b.Mesh, pe, v))).ToList(); }).ToList();
                foreach (var g in k.Single ? new List<int[]> { Enumerable.Range(0, bits.Count).ToArray() } : Jewels.Joined(pts, SamePiece))
                {
                    var all = g.SelectMany(i => pts[i]).ToList(); parts.Add((f, g.Select(i => bits[i]).ToList(), all, all.Aggregate(Vector3.Min), all.Aggregate(Vector3.Max)));
                }
            }
            // the same spot in another look: over the same place
            var up = Enumerable.Range(0, parts.Count).ToArray(); int Root(int i) { while (up[i] != i) i = up[i]; return i; }
            for (int i = 0; i < parts.Count; i++) for (int j = 0; j < i; j++)
                if (k.Single || ((parts[i].lo + parts[i].hi) / 2 - (parts[j].lo + parts[j].hi) / 2).Length() < SameSpot) up[Root(i)] = Root(j);
            var spots = Enumerable.Range(0, parts.Count).GroupBy(Root).Select(g => (at: g.Select(i => (parts[i].lo + parts[i].hi) / 2).Aggregate(Vector3.Add) / g.Count(), looks: g.Select(i => parts[i]).ToList())).ToList();
            // left and right are the character's own: the model looks along +z, so its left is +x
            foreach (var side in spots.GroupBy(s => k.Single || MathF.Abs(s.at.X) < 0.003f ? 0 : MathF.Sign(s.at.X)))
            {
                float dx = side.Max(s => MathF.Abs(s.at.X)) - side.Min(s => MathF.Abs(s.at.X)), dy = side.Max(s => s.at.Y) - side.Min(s => s.at.Y); bool across = dx > dy; int n = side.Count(), at = 0;
                foreach (var s in across ? side.OrderBy(s => MathF.Abs(s.at.X)) : side.OrderByDescending(s => s.at.Y))
                {
                    string[] words = across ? new[] { "inner", "outer" } : new[] { "upper", "lower" };
                    string word = n == 1 ? "" : n == 2 ? words[at] : n == 3 ? at == 1 ? "middle" : words[at / 2] : $"{at + 1}", say = string.Join(" ", new[] { side.Key > 0 ? "left" : side.Key < 0 ? "right" : "", word }.Where(x => x.Length > 0));
                    string key = k.Single ? k.Key : $"{k.Key}.{(side.Key > 0 ? "l" : side.Key < 0 ? "r" : "c")}{at}"; at++;
                    var looks = s.looks.GroupBy(x => x.f).Select(g => (g.Key, g.SelectMany(x => x.bits).GroupBy(b => b.mesh).Select(b => new Bits(b.Key, b.SelectMany(x => x.bit.Tris).OrderBy(t => t).ToArray())).ToList())).ToList();
                    res.Add((k, key, say.Length > 0 ? $"{k.One}, {say}" : k.One, looks));
                }
            }
        }
        return res;
    }
    /// <summary>Bits nearer than this are one piece (a stone in its setting); two looks nearer than that are on one spot (dermals are 1 cm apart).</summary>
    internal const float SamePiece = 0.003f; const float SameSpot = 0.005f;

    /// <summary>The piercings for a piece of clothing that fits a shape, in their groups (slow: off the game's frame). Its own half's first, then the other
    /// half's that lie on skin the piece draws itself (hips on a long top, a belly on high-waisted legs).</summary>
    /// <param name="shapes">Every body shape for the piece's slot (BodyFinder.Shapes).</param>
    /// <param name="cacheDir">Where shapes refitted to another body are kept.</param>
    /// <param name="choices">The options picked in a mod, by its folder (for the look to start on).</param>
    public static List<Spot> For(MdlFile piece, string modDir, string wornRoot, IReadOnlyList<SizeOption> shapes, SizeOption fits, string gamePath,
                                 IReadOnlyList<BodyFinder.Pack> packs, string cacheDir, IReadOnlyDictionary<string, IReadOnlyDictionary<string, List<string>>>? choices = null)
    {
        var res = new List<Spot>();
        var near = new Near(piece);
        bool top = gamePath.EndsWith("_top.mdl", StringComparison.OrdinalIgnoreCase);
        string RootOf(SizeOption o) => o.Mod.Length == 0 ? wornRoot : Path.Combine(modDir, o.Mod);
        string FileOf(SizeOption o) => Path.Combine(RootOf(o), o.RelPath);
        var read = new Dictionary<string, BodyLooks>(StringComparer.OrdinalIgnoreCase);
        BodyLooks LooksOf(string root)
        {
            if (read.TryGetValue(root, out var l)) return l;
            try { return read[root] = BodyLooks.Read(new ModOptions(root), choices?.GetValueOrDefault(Path.GetFileName(root.TrimEnd('\\', '/')))); } catch { return read[root] = new(); }
        }

        void Half(IReadOnlyList<SizeOption> all, SizeOption target, string gp, bool legs, bool own)
        {
            var neo = all.Where(o => o.Body == Body).ToList();
            if (neo.Count == 0) return;
            // another body's shape in underwear may have no skin under it: they're placed on its bare one
            if (target.Body != Body) target = BodyFinder.Nearest(all.Where(o => o.Body == target.Body), target, dressed: false).First();
            string targetFile = FileOf(target);
            var body = MdlFile.Read(System.IO.File.ReadAllBytes(targetFile));
            var skin = new BodySurface(); skin.Add(body, "shape"); skin.Build();
            var want = All.Where(k => k.Legs == legs).Select(k => k.Key).ToHashSet(); var done = new HashSet<string>();
            bool isNeo = target.Body == Body;
            // the kinds the body has a switch for, in the groups made of several: a shape that lacks some of them (an SFW one) isn't the one to take those from
            Dictionary<string, HashSet<string>> Several(BodyLooks looks) => looks.Names.Where(n => n.Key.StartsWith(legs ? "atr_dv" : "atr_tv", StringComparison.OrdinalIgnoreCase)).Select(n => All.FirstOrDefault(k => k.Attr.Equals(n.Key, StringComparison.OrdinalIgnoreCase)) ?? Unknown(n.Key, n.Value)).GroupBy(GroupOf).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Select(k => k.Key).ToHashSet());
            // a Neolithe that has looks to pick from before one that doesn't; then the shape itself, then the bare ones most like it (an SFW shape leaves some out)
            foreach (var pack in neo.GroupBy(RootOf).OrderByDescending(g => LooksOf(g.Key).Styles.Count > 0).ThenByDescending(g => g.Key == RootOf(target)).ThenByDescending(g => g.Key == wornRoot).ToList())
            {
                var looks = LooksOf(pack.Key); var order = BodyFinder.Nearest(pack, target, dressed: false);
                if (isNeo && pack.Key == RootOf(target)) order = order.Where(o => o.Key != target.Key).Prepend(target).ToList();
                var several = Several(looks); bool some = false;
                foreach (var (o, any) in order.Take(6).Select(o => (o, false)).Concat(order.Take(6).Select(o => (o, true))))
                {
                    if (want.Count == 0 || any && !some) break;
                    string file = FileOf(o);
                    var m = o.Key == target.Key ? body : MdlFile.Read(System.IO.File.ReadAllBytes(file));
                    bool Wanted(Found x) => x.Kind.Legs == legs && !done.Contains(GroupOf(x.Kind));
                    if (!In(m, looks).Any(Wanted)) continue;
                    if (o.Key != target.Key && (!isNeo || RefitField.Fit(body, m).score > SameShape))
                    {
                        file = Refitted(file, targetFile, cacheDir);
                        m = MdlFile.Read(System.IO.File.ReadAllBytes(file));
                    }
                    var spots = Spots(m, In(m, looks).Where(Wanted));
                    foreach (var group in spots.GroupBy(s => GroupOf(s.kind)))
                    {
                        // not made for this shape (another one may have it better)
                        if (!group.All(s => s.looks.All(l => Sits(l.bits.SelectMany(b => PointsOf(m, b.Mesh, b.Tris)).ToList(), skin, s.kind.Key == Dangle)))) continue;
                        var has = group.Select(s => s.kind.Key).ToHashSet(); if (!any && several.TryGetValue(group.Key, out var need) && !need.IsSubsetOf(has)) { some = true; continue; }
                        done.Add(group.Key); want.ExceptWith(has); var singles = new List<Spot>();
                        foreach (var (k, key, name, looksOn) in group)
                        {
                            var spot = new Spot { Key = key, Name = name, Kind = k, Own = own };
                            foreach (var (f, bits) in looksOn)
                            {
                                var pts = bits.SelectMany(b => PointsOf(m, b.Mesh, b.Tris)).ToList(); if (!own && !near.OnSkin(pts)) continue;
                                spot.Looks.Add(new Offer { Spot = spot, Look = f.Look, Needs = f.Needs, File = file, GamePath = gp, Mod = Path.GetFileName(pack.Key.TrimEnd('\\', '/')), Src = m, Bits = bits, Has = near.Has(pts), Under = near.Under(pts, skin) });
                            }
                            if (spot.Looks.Count == 0) continue;
                            spot.Default = looks.PickedIn(spot.Looks[0].Look.Style); if (!spot.Looks.Any(l => l.Look.Key == spot.Default)) spot.Default = spot.Looks[0].Look.Key;
                            singles.Add(spot);
                        }
                        // (on the other half's skin a group goes on whole or not at all: hips on a top that covers only the upper ones would be half a set)
                        if (singles.Count == group.Count()) res.AddRange(Grouped(singles));
                    }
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
        int At(Spot s) { int i = Array.FindIndex(All, k => k.Key == s.Kind.Key); return Array.IndexOf(Places, s.Kind.Place) * 100 + (i < 0 ? 99 : i); }
        return res.OrderByDescending(s => s.Own).ThenBy(At).ToList();
    }

    /// <summary>0.4.1: every piercing a body shape carries on its own half, in its groups, in every look, where it is on that shape.</summary>
    public static List<Spot> SpotsIn(MdlFile shape, BodyLooks looks, bool legs, string file, string gamePath, string mod)
    {
        var res = new List<Spot>();
        foreach (var (k, key, name, looksOn) in Spots(shape, In(shape, looks).Where(f => f.Kind.Legs == legs)))
        {
            var spot = new Spot { Key = key, Name = name, Kind = k };
            foreach (var (f, bits) in looksOn) spot.Looks.Add(new Offer { Spot = spot, Look = f.Look, Needs = f.Needs, File = file, GamePath = gamePath, Mod = mod, Src = shape, Bits = bits });
            if (spot.Looks.Count == 0) continue;
            spot.Default = looks.PickedIn(spot.Looks[0].Look.Style); if (!spot.Looks.Any(l => l.Look.Key == spot.Default)) spot.Default = spot.Looks[0].Look.Key;
            res.Add(spot);
        }
        return Grouped(res);
    }

    /// <summary>What a piece already on a model is.</summary>
    /// <param name="spot">The group (or the piece that is one by itself), by its key.</param>
    /// <param name="place">How it was moved from where the body has it (null: it wasn't, or it's a group: places).</param>
    /// <param name="side">0.4.0 to 0.4.3 gave each single piece a mark: which one of the group it is ("" the whole group).</param>
    /// <param name="places">A group that was moved, or lies on a skin of its own: how each single piece was.</param>
    public sealed record Hit(string spot, string look, Matrix4x4? place, string side = "", IReadOnlyDictionary<string, Matrix4x4?>? places = null);

    /// <summary>Points by material (a save may have put a piece's parts in another order).</summary>
    static List<Vector3> InOrder(IEnumerable<(string mat, List<Vector3> p)> bits) => bits.OrderBy(b => b.mat, StringComparer.Ordinal).ThenBy(b => b.p.Count).SelectMany(b => b.p).ToList();
    static List<Vector3> InOrder(MdlFile m, IEnumerable<Bits> bits) => InOrder(bits.Select(b => (MatOf(m, b.Mesh), PointsOf(m, b.Mesh, b.Tris))));
    static Matrix4x4 MoveOf(HardBits.Rigid t) => Matrix4x4.CreateTranslation(-t.From) * Matrix4x4.CreateFromQuaternion(t.Turn) * Matrix4x4.CreateTranslation(t.To);
    static Vector3 Middle(List<Vector3> p) => p.Aggregate(Vector3.Add) / p.Count;
    /// <summary>How one cloud of points lies over another of as many: the move, how far it's off then (another shape), and how far they are apart.</summary>
    static (HardBits.Rigid t, float off, float far) Over(List<Vector3> p, List<Vector3> on)
    {
        var t = HardBits.Fit(p, on); float off = 0, far = 0; for (int i = 0; i < p.Count; i++) { off = MathF.Max(off, (t.At(p[i]) - on[i]).Length()); far = MathF.Max(far, (p[i] - on[i]).Length()); }
        return (t, off, far);
    }
    /// <summary>Another shape from here on; another spot, unless it's called after this one; moved.</summary>
    const float OtherShape = 0.0003f, OtherSpot = 0.004f, WasMoved = 0.0008f;

    /// <summary>Which piercing a piece already on the model is, and in which look: lying where that look lies, or of its size and called after its spot
    /// (it was moved: place is how). Null: none of these.</summary>
    /// <param name="group">It's marked as a whole group (Jewels.IsGroup); else as one single piece.</param>
    public static Hit? Known(IReadOnlyList<Spot> spots, MdlFile m, IReadOnlyList<int> parts, string name, bool group = false)
    {
        var lod = m.LodMeshes(0).ToList(); var mine = parts.Select(k => new Bits(lod[k], Enumerable.Range(0, (int)m.Meshes[lod[k]].IndexCount / 3).ToArray())).ToList();
        if (group) return KnownGroup(spots, m, mine, name);
        var pts = InOrder(m, mine); if (pts.Count == 0) return null; (Offer o, float score, HardBits.Rigid t)? best = null;
        foreach (var o in Singles(spots).SelectMany(s => s.Looks))
        {
            if (o.Bits.Count != parts.Count) continue; var p = InOrder(o.Src, o.Bits); if (p.Count != pts.Count) continue; var (t, off, far) = Over(p, pts);
            bool named = name.EndsWith(o.Spot.Name, StringComparison.OrdinalIgnoreCase); if (off > OtherShape || far > OtherSpot && !named) continue;
            float score = far + (named ? 0 : 1); if (best is { } b && b.score <= score) continue; best = (o, score, t);
        }
        if (best is not { } x) return null; var of = spots.FirstOrDefault(s => s.Sides.Contains(x.o.Spot));
        return new(of?.Key ?? x.o.Spot.Key, x.o.Look.Key, x.score % 1 > WasMoved ? MoveOf(x.t) : null, of != null ? x.o.Spot.Key : "");
    }

    /// <summary>A whole group: its single pieces apart, each over one of the body's (they were fitted to the skin one by one).</summary>
    static Hit? KnownGroup(IReadOnlyList<Spot> spots, MdlFile m, List<Bits> mine, string name)
    {
        var bits = mine.SelectMany(b => LooseBits.Of(m, b.Mesh, b.Tris).Select(x => (b.Mesh, x.Tris))).ToList(); if (bits.Count == 0) return null;
        var have = Jewels.Joined(bits.Select(b => (IReadOnlyList<Vector3>)PointsOf(m, b.Mesh, b.Tris)).ToList(), SamePiece).Select(g => InOrder(m, g.Select(i => bits[i]).GroupBy(b => b.Mesh).Select(b => new Bits(b.Key, b.SelectMany(x => x.Tris).OrderBy(t => t).ToArray())))).ToList();
        var mid = Middle(have.Select(Middle).ToList()); Hit? best = null; float least = float.MaxValue;
        foreach (var s in spots.Where(s => s.Sides.Count == have.Count))
        {
            bool named = name.EndsWith(s.Name, StringComparison.OrdinalIgnoreCase);
            foreach (var o in s.Looks)
            {
                var want = o.Parts.Select(p => (key: p.Spot.Key, p: InOrder(p.Src, p.Bits))).ToList(); if (want.Sum(w => w.p.Count) != have.Sum(h => h.Count)) continue; var by = Middle(want.Select(w => Middle(w.p)).ToList()) - mid;
                var places = new Dictionary<string, Matrix4x4?>(); float most = 0;
                foreach (var h in have)
                {
                    var at = Middle(h) + by; bool found = false;
                    foreach (var w in want.Where(w => !places.ContainsKey(w.key) && w.p.Count == h.Count).OrderBy(w => (Middle(w.p) - at).LengthSquared())) if (Over(w.p, h) is var (t, off, far) && off <= OtherShape) { places[w.key] = far > WasMoved ? MoveOf(t) : null; most = MathF.Max(most, far); found = true; break; }
                    if (!found) break;
                }
                if (places.Count < have.Count || most > OtherSpot && !named) continue; float score = most + (named ? 0 : 1); if (score >= least) continue; least = score;
                best = new(s.Key, o.Look.Key, null, "", places.Values.Any(p => p != null) ? places : null);
            }
        }
        return best;
    }

    /// <summary>A group that has single pieces on, as 0.4.0 to 0.4.3 put them: what's on, in plain words.</summary>
    /// <param name="on">The single pieces that are on, each with its look.</param>
    public static string SaysSingle(Spot group, IReadOnlyList<(Spot side, string look)> on)
    {
        static string List(IEnumerable<string> l) { var a = l.ToList(); return a.Count < 2 ? string.Concat(a) : string.Join(", ", a.Take(a.Count - 1)) + " and " + a[^1]; }
        string Look((Spot side, string look) x) => x.side.Looks.FirstOrDefault(l => l.Look.Key == x.look)?.Look.Name ?? ""; var of = on.OrderBy(x => group.Sides.ToList().IndexOf(x.side)).ToList(); bool some = of.Select(x => x.side.Key).Distinct().Count() < group.Sides.Count, mixed = of.Select(x => x.look).Distinct().Count() > 1;
        return mixed ? $"{(some ? "Only some are on, in different looks" : "They have different looks")}: {List(of.Select(x => $"{x.side.Side} {Look(x)}"))}." : some ? $"Only {List(of.Select(x => x.side.Side))} {(of.Count == 1 ? "is" : "are")} on." : $"All {of.Count} are on, each with a tick of its own.";
    }

    // ------------------------------------------------------------------ what goes with what
    /// <summary>What's on after a change (spot -> look), by the body's own rules: a dangle is the one that goes with the belly button's look, and
    /// comes and goes with it; a piece something would hang over stays off. notes: what else changed, and why.</summary>
    /// <param name="was">What was on before the change.</param>
    /// <param name="want">...with the change made: the spot changed is there with its new look, or not there.</param>
    /// <param name="there">Pieces that are part of the outfit itself (spot -> look): they count, and can't be changed here.</param>
    public static (Dictionary<string, string> on, List<string> notes) Settle(IReadOnlyList<Spot> spots, IReadOnlyDictionary<string, string> was, IReadOnlyDictionary<string, string> want, string changed, IReadOnlyDictionary<string, string>? there = null)
    {
        there ??= new Dictionary<string, string>(); var on = want.ToDictionary(k => k.Key, k => k.Value); var notes = new List<string>(); var by = spots.ToDictionary(s => s.Key);
        var navel = by.GetValueOrDefault(NavelKey); var dangle = by.GetValueOrDefault(Dangle);
        // (only where the body gives each look a dangle of its own: a heart charm without looks can be worn alone)
        if (navel != null && dangle != null && on.ContainsKey(Dangle) && dangle.Looks.Any(l => l.Look.Style.Length > 0 && navel.Looks.Any(n => n.Look.Style == l.Look.Style)))
        {
            string? look = there.TryGetValue(NavelKey, out var t) ? t : on.GetValueOrDefault(NavelKey);
            if (look == null && changed == Dangle) { look = navel.At(on[Dangle]).Look.Key; on[NavelKey] = look; notes.Add($"The belly button went on with it ({navel.At(look).Look.Name}): the dangle hangs from it."); }
            if (look == null) { on.Remove(Dangle); notes.Add("The dangle came off: it hangs from the belly button."); }
            else if (dangle.Looks.FirstOrDefault(l => l.Look.Key == look) is { } own)
            {
                if (on[Dangle] != look && was.ContainsKey(Dangle)) notes.Add($"The dangle is now the one that goes with {own.Look.Name}.");
                on[Dangle] = look;
            }
            else { on.Remove(Dangle); notes.Add($"No dangle goes with {navel.At(look).Look.Name}" + (was.ContainsKey(Dangle) ? ", so it came off." : ".")); }
        }
        // a piece that needs another style's look: off while something else is worn there
        foreach (var (key, look) in on.ToList())
        {
            if (!by.TryGetValue(key, out var s)) continue;
            foreach (var need in s.At(look).Needs)
            {
                var clash = on.Where(k => k.Key != key).Concat(there).Select(k => by.TryGetValue(k.Key, out var o) ? o.Looks.FirstOrDefault(l => l.Look.Key == k.Value) : null).FirstOrDefault(o => o != null && o.Look.Style == need.Style && !need.Keys.Contains(o.Look.Key));
                if (clash == null) continue;
                on.Remove(key); notes.Add($"{s.Name} {(was.ContainsKey(key) ? "came off" : "stays off")}: {clash.Look.Name} hangs over that spot."); break;
            }
        }
        return (on, notes);
    }

    /// <summary>A piercing is in the skin: the middle of its points within 5 mm of it (a shape made another way there has no place for it).</summary>
    static bool Sits(List<Vector3> pts, BodySurface skin, bool hangs)
    {
        var d = pts.Select(p => skin.NearestDetail(p, 0.05f).dist).OrderBy(x => x).ToList();
        return hangs ? d[0] < 0.005f && d[d.Count / 2] < 0.03f : d[d.Count / 2] < 0.005f && d[^1] < 0.015f;
    }

    /// <summary>Two Neolithe shapes whose skin is this close (metres, on average) are one shape; else it's refitted between them.</summary>
    public const double SameShape = 0.00005;

    static readonly object _making = new();
    /// <summary>A body shape with its piercings refitted to another shape; kept, so it's made once.</summary>
    static string Refitted(string from, string to, string cacheDir)
    {
        static string Stamp(string f) { var i = new FileInfo(f); return $"{i.FullName.ToLowerInvariant()}|{i.Length}|{i.LastWriteTimeUtc.Ticks}"; }
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"10|{Stamp(from)}|{Stamp(to)}")))[..20].ToLowerInvariant();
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
        var idx = m.IndicesOf(mesh); var pe = m.Element(mesh, VUsage.Position)!; var had = new HashSet<int>(); var res = new List<Vector3>();
        foreach (int t in tris) for (int k = 0; k < 3; k++) if (had.Add(idx[3 * t + k])) res.Add(V3(m.ReadVec(mesh, pe, idx[3 * t + k])));
        return res;
    }

    /// <summary>The open piece, for what's near a piercing: its cloth, its skin, and bits it has already.</summary>
    internal sealed class Near
    {
        const float Cell = 0.02f;
        readonly List<(Vector3 a, Vector3 b, Vector3 c)> _cloth = new();
        readonly Dictionary<(int, int, int), List<Vector3>> _skin = new(), _bits = new();
        static (int, int, int) At(Vector3 p) => ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell), (int)MathF.Floor(p.Z / Cell));

        /// <param name="but">Triangles (mesh, which) that aren't cloth whatever they wear: a piercing in the outfit's own material.</param>
        public Near(MdlFile m, IReadOnlySet<(int mesh, int tri)>? but = null) => Fill(m, but, true);
        /// <summary>An empty one, to be filled with one piece after another (its cloth alone).</summary>
        public Near() { }
        public void ClothOf(MdlFile m, IReadOnlySet<(int mesh, int tri)> but) { _cloth.Clear(); Fill(m, but, false); }
        Vector3[] _p = Array.Empty<Vector3>();
        void Fill(MdlFile m, IReadOnlySet<(int mesh, int tri)>? but, bool grids)
        {
            foreach (int mi in m.LodMeshes(0))
            {
                var pe = m.Element(mi, VUsage.Position);
                if (pe == null) continue;
                string mat = MatOf(m, mi);
                bool body = BodySurface.IsBodyMaterial(mat); if (body && !grids) continue;
                int n = m.Meshes[mi].VertexCount; if (_p.Length < n) _p = new Vector3[Math.Max(n, 2 * _p.Length)]; var p = _p;
                for (int v = 0; v < n; v++) p[v] = V3(m.ReadVec(mi, pe, v));
                if (grids) { var to = BodySurface.IsSkin(m, mi) ? _skin : _bits; for (int v = 0; v < n; v++) { var k = At(p[v]); if (!to.TryGetValue(k, out var l)) to[k] = l = new(); l.Add(p[v]); } }
                if (body) continue;
                var idx = m.IndicesOf(mi);
                for (int i = 0; i + 2 < idx.Length; i += 3) if (but == null || !but.Contains((mi, i / 3))) _cloth.Add((p[idx[i]], p[idx[i + 1]], p[idx[i + 2]]));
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

    static readonly Regex BodyMat = new(@"^/mt_(c\d{4})(b\d{4})_.*\.mtrl$", RegexOptions.IgnoreCase);
    /// <summary>Where the game has a body's material by its short name ("" when it isn't one).</summary>
    public static string BodyMaterialPath(string name) => BodyMat.Match(name) is { Success: true } x ? $"chara/human/{x.Groups[1].Value}/obj/body/{x.Groups[2].Value}/material/v0001{name}".ToLowerInvariant() : "";

    /// <summary>The materials these pieces are drawn with and those materials' textures, out of the body mod they come from (game path -> bytes, as
    /// they are in it), with the options picked there: for a piece worn while that mod is off, which has to bring them itself.</summary>
    /// <param name="given">Game paths another mod that's on brings already: those aren't needed (each by itself: another version of the body may
    /// bring the metal but not the stones).</param>
    /// <param name="colour">The metal's colour, as picked.</param>
    public static Dictionary<string, byte[]> Look(string modRoot, IReadOnlyDictionary<string, List<string>>? choices, IEnumerable<string> materials, Func<string, bool>? given, out string colour)
    {
        var mod = new ModOptions(modRoot); var chosen = ModFiles.Chosen(modRoot, choices); var res = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase); colour = "";
        byte[]? Take(string gp, bool bring, out string rel)
        {
            gp = gp.TrimStart('/').ToLowerInvariant(); rel = chosen.TryGetValue(gp, out var r) ? r : mod.FileFor(gp) ?? ""; if (rel.Length == 0) return null;
            var f = Path.Combine(modRoot, rel.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)); if (!System.IO.File.Exists(f)) return null;
            var b = System.IO.File.ReadAllBytes(f); if (bring && given?.Invoke(gp) != true) res[gp] = b;
            return b;
        }
        foreach (var name in materials.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (BodyMaterialPath(name) is not { Length: > 0 } gp || Take(gp, true, out _) is not { } mtrl) continue;
            foreach (var t in MtrlFile.Read(mtrl).Textures)
                if (Take(t, true, out var rel) != null && t.EndsWith("_piercings_index.tex", StringComparison.OrdinalIgnoreCase))
                    colour = mod.Containers().FirstOrDefault(c => c.Node["Files"] is System.Text.Json.Nodes.JsonObject f && f.Any(x => x.Key.Replace('\\', '/').EndsWith("_piercings_index.tex", StringComparison.OrdinalIgnoreCase) && x.Value?.ToString().Replace('\\', '/').TrimStart('/') .Equals(rel.Replace('\\', '/').TrimStart('/'), StringComparison.OrdinalIgnoreCase) == true)) is { } from
                        ? from.Name[(from.Name.LastIndexOf(": ", StringComparison.Ordinal) is var i and >= 0 ? i + 2 : 0)..] : "";
        }
        return res;
    }
    /// <summary>The materials an offer is drawn with.</summary>
    public static IEnumerable<string> MaterialsOf(MdlFile src, IEnumerable<int> meshes) => meshes.Select(mi => MatOf(src, mi)).Distinct();
}

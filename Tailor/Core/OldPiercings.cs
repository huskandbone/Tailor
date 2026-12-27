// Tailor 0.4.1 - Neolithe's piercings on an outfit, known again whoever made it and whatever the parts are called. First by the material's name,
// then by their shape, then by the spot of the skin they sit on. The spots are places on the skin's texture, so every size and every race of an
// outfit tells the same ones. A tag like atr_tv_e says nothing: makers use the same ones for cloth. What isn't one of these for certain stays unknown,
// and unknown is never touched.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class OldPiercings
{
    /// <summary>One loose bit of the normal Neolithe's piercings: how many triangles, how big (mm), and where on the skin's texture (near: about
    /// where that is on the body, to tell the two halves of a mirrored texture apart).</summary>
    internal sealed record Place(string Kind, int Spot, int Tris, float Size, Vector2 Uv, Vector3 Near);

    internal static readonly Place[] Top =
    {
        new("collar", 0, 132, 5.3f, new(0.64224f, 0.06603f), new(0.0434f, 1.3745f, 0.0254f)), new("collar", 1, 132, 5.3f, new(0.65275f, 0.06831f), new(0.0529f, 1.3767f, 0.0172f)),
        new("collar", 2, 132, 5.3f, new(0.35776f, 0.06603f), new(-0.0434f, 1.3745f, 0.0254f)), new("collar", 3, 132, 5.3f, new(0.34725f, 0.06831f), new(-0.0529f, 1.3767f, 0.0172f)),
        new("collarwide", 0, 132, 5.3f, new(0.63664f, 0.07739f), new(0.0493f, 1.3666f, 0.0339f)), new("collarwide", 1, 132, 5.2f, new(0.64764f, 0.07963f), new(0.0604f, 1.3697f, 0.0256f)),
        new("collarwide", 2, 132, 5.3f, new(0.36336f, 0.07739f), new(-0.0493f, 1.3666f, 0.0339f)), new("collarwide", 3, 132, 5.2f, new(0.35236f, 0.07963f), new(-0.0604f, 1.3697f, 0.0256f)),
        new("chest", 0, 132, 5.3f, new(0.44059f, 0.12315f), new(0, 1.2922f, 0.0852f)), new("chest", 1, 132, 5.3f, new(0.44375f, 0.12976f), new(0, 1.2819f, 0.0900f)), new("chest", 2, 132, 5.3f, new(0.44658f, 0.13673f), new(0, 1.2718f, 0.0943f)),
        new("belly", 0, 132, 5.3f, new(0.47279f, 0.29906f), new(0, 1.1035f, 0.0983f)), new("belly", 1, 132, 5.3f, new(0.47383f, 0.30926f), new(0, 1.0921f, 0.0987f)), new("belly", 2, 132, 5.3f, new(0.47499f, 0.31859f), new(0, 1.0810f, 0.0988f)),
        new("navel", 0, 132, 4.7f, new(0.47788f, 0.33821f), new(0, 1.0614f, 0.1003f)), new("navel", 1, 160, 8.5f, new(0.52174f, 0.34064f), new(0, 1.0579f, 0.0980f)), new("navel", 2, 132, 6.0f, new(0.47745f, 0.34464f), new(0, 1.0533f, 0.0981f)),
        new("navelheart", 0, 668, 7.3f, new(0.47992f, 0.35157f), new(0, 1.0476f, 0.0988f)), new("navelheart", 0, 836, 7.4f, new(0.47992f, 0.35157f), new(0, 1.0476f, 0.0988f)),
        new("navelheart", 1, 168, 2.1f, new(0.47755f, 0.34702f), new(0, 1.0515f, 0.0981f)), new("navelheart", 2, 168, 2.1f, new(0.47899f, 0.34828f), new(0, 1.0507f, 0.0983f)), new("navelheart", 3, 168, 2.1f, new(0.47958f, 0.34923f), new(0, 1.0498f, 0.0984f)),
        new("nipples", 0, 268, 21, new(0.59212f, 0.17909f), new(0.0803f, 1.2471f, 0.1473f)), new("nipples", 1, 268, 21, new(0.40788f, 0.17909f), new(-0.0803f, 1.2471f, 0.1473f)),
        new("nipplehearts", 0, 668, 32, new(0.59212f, 0.17930f), new(0.0810f, 1.2467f, 0.1484f)), new("nipplehearts", 1, 668, 32, new(0.40788f, 0.17930f), new(-0.0810f, 1.2467f, 0.1484f)),
    };
    internal static readonly Place[] Legs =
    {
        new("hips", 0, 132, 5.2f, new(0.58265f, 0.41594f), new(0.0823f, 1.0274f, 0.0817f)), new("hips", 1, 132, 5.2f, new(0.57715f, 0.42266f), new(0.0781f, 1.0170f, 0.0848f)), new("hips", 2, 132, 5.2f, new(0.57208f, 0.42966f), new(0.0738f, 1.0061f, 0.0863f)),
        new("hips", 3, 132, 5.2f, new(0.41735f, 0.41594f), new(-0.0823f, 1.0274f, 0.0817f)), new("hips", 4, 132, 5.2f, new(0.42285f, 0.42266f), new(-0.0781f, 1.0170f, 0.0848f)), new("hips", 5, 132, 5.2f, new(0.42792f, 0.42966f), new(-0.0738f, 1.0061f, 0.0863f)),
        new("christina", 0, 132, 4.7f, new(0.49965f, 0.04639f), new(0, 0.8854f, 0.0683f)), new("christina", 1, 160, 8.0f, new(0.49977f, 0.05442f), new(0, 0.8833f, 0.0644f)), new("christina", 2, 132, 5.0f, new(0.49977f, 0.06193f), new(0, 0.8795f, 0.0624f)),
        new("hood", 0, 132, 4.6f, new(0.49977f, 0.09507f), new(0, 0.8667f, 0.0531f)), new("hood", 1, 160, 8.2f, new(0.49977f, 0.10198f), new(0, 0.8654f, 0.0489f)), new("hood", 2, 132, 5.9f, new(0.49977f, 0.11643f), new(0, 0.8618f, 0.0459f)),
    };

    /// <summary>The kinds that are never changed, whatever else is.</summary>
    public static readonly string[] Never = { "nipples", "nipplehearts", "christina", "hood" };

    static readonly Regex Named = new(@"neolithe[_ -]?piercing", RegexOptions.IgnoreCase);
    /// <summary>A material by one of the names the body's piercings go by ("neolithe_piercings", a maker's own "top_neolithepiercings").</summary>
    public static bool IsNamed(string material) => Named.IsMatch(material);
    static string MatOf(MdlFile m, int mi) => m.Meshes[mi].MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[m.Meshes[mi].MaterialIndex] : "";

    public enum What { Old, Never, Unknown, New }

    /// <summary>One piercing on an outfit: a stud, the belly button's with its bar and both balls, a dangle.</summary>
    public sealed class Piece
    {
        public What Is; public string Kind = "", Why = "";
        /// <summary>Which of its kind, from the top; for left and right ones the left's first.</summary>
        public int Spot;
        public readonly List<Piercings.Bits> Bits = new();
        /// <summary>The tags its maker gave it (what turns it on and off).</summary>
        public string[] Tags = Array.Empty<string>();
        /// <summary>0.4.2: the shape keys of its maker's that squeeze it away.</summary>
        public List<string> Shapes = new();
        /// <summary>Drawn with the piercings' own material; else only its shape and its spot say what it is.</summary>
        public bool ByName = true;
        public Vector3 Mid;
        /// <summary>Metres from the spot it was made for.</summary>
        public float Off;
        public int Triangles => Bits.Sum(b => b.Tris.Length);
        /// <summary>What it's called: "Belly", "Hips, left".</summary>
        public string Name => Kind.Length == 0 ? "A piece Tailor doesn't know" : (Piercings.All.FirstOrDefault(k => k.Key == Kind)?.Name ?? Kind) + (Kind is "hips" ? Mid.X > 0 ? ", left" : ", right" : "");
    }

    /// <summary>How far a stud may sit from its spot and still be that one (they're a centimetre apart), and how near one has to be that only its shape speaks for.</summary>
    const float Reach = 0.006f, Exact = 0.002f;

    /// <summary>Cheap: whether a model may have any at all (its materials' names; loose bits just like a stud).</summary>
    public static bool May(MdlFile m) => SaysSo(m) || Lookalikes(m).Any();
    /// <summary>Whether its materials' names alone say so.</summary>
    public static bool SaysSo(MdlFile m) => m.LodMeshes(0).Any(mi => IsNamed(MatOf(m, mi)));
    /// <summary>The meshes that have a part big enough for a stud (and aren't plainly skin): the only ones May looks into.</summary>
    public static IEnumerable<int> Worth(MdlFile m) => m.LodMeshes(0).Where(mi => !BodySurface.IsPlainSkin(MatOf(m, mi)) && m.Meshes[mi] is var me && Enumerable.Range(me.SubMeshIndex, me.SubMeshCount).Any(s => s < m.Submeshes.Count && m.Submeshes[s].IndexCount >= 396));

    /// <summary>Bits outside the piercings' own material that are made just like a stud.</summary>
    static IEnumerable<(int mesh, int sub, LooseBits.Bit bit)> Lookalikes(MdlFile m)
    {
        var few = new List<int>();
        foreach (int mi in m.LodMeshes(0))
        {
            var me = m.Meshes[mi]; if (IsNamed(MatOf(m, mi)) || BodySurface.IsSkin(m, mi) || Jewels.MarkOf(m, mi).Length > 0) continue;
            for (int s = me.SubMeshIndex; s < me.SubMeshIndex + me.SubMeshCount && s < m.Submeshes.Count; s++)
            {
                var sm = m.Submeshes[s]; if (sm.IndexCount < 396 || sm.IndexOffset < me.StartIndex) continue;
                // most cloth has no triangles that small at all: only the ones that do are taken apart
                Small(m, mi, (int)(sm.IndexOffset - me.StartIndex), (int)sm.IndexCount, few); if (few.Count < 132 || !LooseBits.Any(m, mi, few, 132)) continue;
                foreach (var b in LooseBits.Of(m, mi, Enumerable.Range((int)(sm.IndexOffset - me.StartIndex) / 3, (int)sm.IndexCount / 3), 132)) if ((b.Hi - b.Lo).Length() is > 0.004f and < 0.0075f) yield return (mi, s, b);
            }
        }
    }

    /// <summary>The triangles of a part no bigger than a stud's.</summary>
    static void Small(MdlFile m, int mesh, int from, int count, List<int> res)
    {
        res.Clear(); var pe = m.Element(mesh, VUsage.Position); if (pe == null) return; var idx = m.IndicesOf(mesh); Vector3 P(int v) { var q = m.ReadVec(mesh, pe, v); return new(q.X, q.Y, q.Z); } const float most = 0.003f * 0.003f;
        for (int i = from; i + 2 < from + count && i + 2 < idx.Length; i += 3) { var a = P(idx[i]); var b = P(idx[i + 1]); if ((a - b).LengthSquared() >= most) continue; var c = P(idx[i + 2]); if ((b - c).LengthSquared() < most && (a - c).LengthSquared() < most) res.Add(i / 3); }
    }

    /// <summary>The piercings on a top or legs.</summary>
    /// <param name="own">The outfit's own skin by its texture.</param>
    public static List<Piece> In(MdlFile m, bool legs, SkinMap own)
    {
        var res = new List<Piece>(); var places = legs ? Legs : Top;
        var at = places.Select(p => own.Triangles > 0 && own.Find(p.Uv, p.Near, out var q, out _) ? (Vector3?)q : null).ToArray();
        var loose = new List<(int mesh, string[] tags, LooseBits.Bit bit, int place, float off, bool named, Vector3 mid)>();
        void Take(int mi, int s, LooseBits.Bit b, bool named)
        {
            var tags = m.AttributesOf(m.Submeshes[s].AttributeMask).ToArray(); if (tags.Any(Jewels.IsMark)) return;      // Tailor's own: known by its mark
            var pe = m.Element(mi, VUsage.Position)!; var mid = Vector3.Zero; foreach (int v in b.Points) { var q = m.ReadVec(mi, pe, v); mid += new Vector3(q.X, q.Y, q.Z); } mid /= b.Points.Length;
            float size = (b.Hi - b.Lo).Length() * 1000; int best = -1; float off = float.MaxValue;
            for (int i = 0; i < places.Length; i++) if (places[i].Tris == b.Tris.Length && at[i] is { } p && (p - mid).Length() is var d && d < off) { off = d; best = i; }
            // (nipples are as big as the chest makes them, and lie off the skin)
            bool never = best >= 0 && Never.Contains(places[best].Kind);
            if (best >= 0 && (never ? off > 0.03f : off > (named ? Reach : Exact) || size < places[best].Size * (named ? 0.75f : 0.88f) || size > places[best].Size * (named ? 1.35f : 1.12f))) best = -1;
            if (best < 0 && !named) return;
            loose.Add((mi, tags, b, best, off, named, mid));
        }
        foreach (int mi in m.LodMeshes(0))
        {
            var me = m.Meshes[mi]; if (!IsNamed(MatOf(m, mi)) || BodySurface.IsSkinMaterial(MatOf(m, mi))) continue;
            for (int s = me.SubMeshIndex; s < me.SubMeshIndex + me.SubMeshCount && s < m.Submeshes.Count; s++)
                if (m.Submeshes[s] is var sm && sm.IndexCount >= 3) foreach (var b in LooseBits.Of(m, mi, Enumerable.Range((int)(sm.IndexOffset - me.StartIndex) / 3, (int)sm.IndexCount / 3))) Take(mi, s, b, true);
        }
        foreach (var (mi, s, b) in Lookalikes(m)) Take(mi, s, b, false);

        Piece Make(What what, string kind, int spot, List<int> of, string why = "")
        {
            var p = new Piece { Is = what, Kind = kind, Spot = spot, Why = why, ByName = of.All(i => loose[i].named), Mid = of.Select(i => loose[i].mid).Aggregate(Vector3.Add) / of.Count, Off = of.Max(i => loose[i].off), Tags = of.SelectMany(i => loose[i].tags).Distinct().ToArray() };
            foreach (var g in of.GroupBy(i => loose[i].mesh)) p.Bits.Add(new Piercings.Bits(g.Key, g.SelectMany(i => loose[i].bit.Tris).OrderBy(t => t).ToArray()));
            res.Add(p); return p;
        }
        var kinds = Enumerable.Range(0, loose.Count).Where(i => loose[i].place >= 0).GroupBy(i => places[loose[i].place].Kind).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var (kind, of) in kinds)
        {
            if (Never.Contains(kind)) { Make(What.Never, kind, 0, of); continue; }
            // the looks a newer body has, stacked or not: that's no old one
            if (of.Any(i => loose[i].tags.Any(t => t.StartsWith("atrx_np_", StringComparison.OrdinalIgnoreCase)))) { Make(What.New, kind, 0, of); continue; }
            if (kind == "navel")
            {
                bool whole = of.Count == 3 && of.Select(i => places[loose[i].place].Spot).Distinct().Count() == 3;
                // a maker's own ball at one end: only some of it is there
                Make(whole ? What.Old : What.Unknown, kind, 0, of, whole ? "" : of.Count > 3 ? "there's more than one on that spot." : "only a part of it is there."); continue;
            }
            if (kind == "navelheart") { bool whole = of.Count(i => places[loose[i].place].Spot == 0) == 1 && of.Count is >= 3 and <= 4; Make(whole ? What.Old : What.Unknown, kind, 0, of, whole ? "" : "it isn't the whole of the body's own."); continue; }
            var twice = of.Where(i => of.Any(j => j != i && (loose[i].mid - loose[j].mid).Length() < 0.0025f)).ToHashSet();
            foreach (int i in of) Make(twice.Contains(i) ? What.Unknown : What.Old, kind, places[loose[i].place].Spot, new() { i }, twice.Contains(i) ? "there's more than one on that spot." : "");
        }
        // what's left in the piercings' material: whole pieces of whatever it is; one that's joined to a known piece makes that one unknown too
        var rest = Enumerable.Range(0, loose.Count).Where(i => loose[i].place < 0).ToList(); if (rest.Count == 0) return res;
        List<Vector3> Pts(int i) => Piercings.PointsOf(m, loose[i].mesh, loose[i].bit.Tris);
        var clouds = rest.Select(i => (IReadOnlyList<Vector3>)Pts(i)).ToList();
        foreach (var g in Jewels.Joined(clouds, Jewels.Touches))
        {
            var pts = g.SelectMany(k => clouds[k]).ToList();
            foreach (var p in res.Where(p => p.Is == What.Old)) if (p.Bits.Any(b => Jewels.Gap(Piercings.PointsOf(m, b.Mesh, b.Tris), pts, 0.001f, out _) < 0.001f)) { p.Is = What.Unknown; p.Why = "its maker joined something of their own to it."; }
            bool skin = at.Any(a => a != null), studs = g.All(k => loose[rest[k]].bit.Tris.Length == 132);
            var mid = pts.Aggregate(Vector3.Add) / pts.Count; bool bare = studs && Enumerable.Range(0, places.Length).Any(i => at[i] == null && (places[i].Near - mid).Length() < 0.03f);
            Make(What.Unknown, "", 0, g.Select(k => rest[k]).ToList(), !skin || bare ? "the outfit draws no skin there to tell the spot by." : studs ? "it's made like a stud, but isn't on any spot the body has." : "it isn't shaped like any the body has.");
        }
        return res;
    }

    /// <summary>What the old pieces become: group by group, the whole group for the whole group (0.4.4). Belly: three above the navel become two above and
    /// one below; chest three become two; hips keep the upper two of each side.</summary>
    /// <param name="spots">The new body's piercings on this half.</param>
    /// <param name="at">Where a single piece's spot is on this outfit (null: it has no skin there).</param>
    public static List<Change> Pairs(IReadOnlyList<Piece> pieces, IReadOnlyList<Piercings.Spot> spots, Func<string, Vector3?> at)
    {
        var res = new List<Change>(); var old = pieces.Where(p => p.Is == What.Old).ToList();
        foreach (var kind in new[] { "collar", "collarwide", "chest", "belly", "hips" })
        {
            var olds = old.Where(p => p.Kind == kind).OrderBy(p => p.Spot).ToList(); if (olds.Count == 0) continue; var c = new Change { Key = kind }; c.Olds.AddRange(olds); res.Add(c);
            var to = spots.Where(s => kind == "belly" ? s.Kind.Place == Piercings.Belly : s.Key == kind).SelectMany(g => Piercings.Singles(new[] { g }).Select(s => (group: g, side: s, at: at(s.Key)))).Where(x => x.at != null).Select(x => (x.group, x.side, at: x.at!.Value)).ToList();
            float Off(Piece p) => to.Min(t => (t.at - p.Mid).Length());
            // collarbones: each old one is on one of the new spots; hips: the lowest of each side go because the upper ones are there
            if (to.Count == 0 || kind is "collar" or "collarwide" && olds.Any(p => Off(p) > 0.01f) || kind == "hips" && olds.All(p => Off(p) > Reach)) { c.Why = "the body has no such spot now."; continue; }
            // which old one each new one takes over from: down the middle of the body in their order, else the nearest
            var from = new Dictionary<string, Piece>(); if (kind is "chest" or "belly" && olds.Count > 1) foreach (var (t, p) in to.OrderByDescending(t => t.at.Y).Zip(olds.OrderByDescending(p => p.Mid.Y))) from[t.side.Key] = p;
            var groups = from.Count > 0 ? to.Where(t => from.ContainsKey(t.side.Key)).Select(t => t.group).Distinct().ToList() : kind is "chest" or "belly" ? new() { to.MinBy(t => (t.at - olds[0].Mid).Length()).group } : to.Select(t => t.group).Distinct().ToList();
            foreach (var g in groups.OrderByDescending(g => to.Where(t => t.group == g).Max(t => t.at.Y)))
                c.News.Add(new(g, Piercings.Singles(new[] { g }).Select(s => (s, from.GetValueOrDefault(s.Key) ?? olds.MinBy(p => ((at(s.Key) ?? p.Mid) - p.Mid).Length())!)).ToList()));
        }
        if (old.FirstOrDefault(p => p.Kind == "navel") is { } navel)
        {
            var c = new Change { Key = "navel", Olds = { navel } }; res.Add(c);
            if (spots.FirstOrDefault(n => n.Key == Piercings.NavelKey) is { } to) c.News.Add(new(to, navel)); else c.Why = "the body has no such spot now.";
            if (old.FirstOrDefault(p => p.Kind == "navelheart") is { } heart) { c.Olds.Add(heart); if (spots.FirstOrDefault(n => n.Key == Piercings.Dangle) is { } hang) c.News.Add(new(hang, heart)); }
        }
        else if (old.FirstOrDefault(p => p.Kind == "navelheart") is { } alone) res.Add(new Change { Key = "navelheart", Olds = { alone }, Why = "it hangs from a belly button piece Tailor can't change here." });
        return res;
    }

    /// <summary>One new group (or a piece that is one by itself), with the old ones its single pieces take over from (their maker's tags go along). It has
    /// one tick, and goes on whole or not at all.</summary>
    public sealed class New
    {
        public readonly Piercings.Spot Spot; public readonly IReadOnlyList<(Piercings.Spot side, Piece from)> Sides; public Piece From => Sides[0].from;
        public New(Piercings.Spot spot, IReadOnlyList<(Piercings.Spot side, Piece from)> sides) { Spot = spot; Sides = sides; }
        public New(Piercings.Spot spot, Piece from) : this(spot, new[] { (spot, from) }) { }
        /// <summary>Why this one can't go on here ("" it can, or it isn't wanted).</summary>
        public string Why = "";
        /// <summary>It goes on, and in which look.</summary>
        public bool On; public string Look = "";
    }

    /// <summary>Old pieces that are changed together (they share the room they're in), and the new ones for them. The old ones go as a whole, when at least
    /// one new one goes on.</summary>
    public sealed class Change
    {
        public string Key = ""; public readonly List<Piece> Olds = new(); public readonly List<New> News = new();
        /// <summary>Why it can't be done here ("" it can). Stuck: whichever of its new ones are picked, in whatever look.</summary>
        public string Why = ""; public bool Stuck;
        /// <summary>It's done: these old ones go.</summary>
        public bool Goes;
        /// <summary>Only its shape and spot say what it is: it can be changed, but isn't unless asked.</summary>
        public bool Ask => Olds.Any(o => !o.ByName);
        public static string NameOf(string key) => key switch { "belly" => "Belly", "navel" => "Belly button", _ => Piercings.All.FirstOrDefault(k => k.Key == key)?.Name ?? key };
        public string Name => NameOf(Key);
    }
}

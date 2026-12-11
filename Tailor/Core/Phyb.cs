// Tailor - reading body physics files (.phyb) to show what the active physics
// does per body area. Read only: Tailor never writes physics files.
// Layout as in Penumbra.GameData (PhybFile / PhybStructs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Tailor.Core;

public enum PhysArea { Chest, Butt, Belly, Thighs, Groin, Skirt, Hair, Ears, Tail, Other }

public sealed class PhybNode
{
    public string Bone = "";
    public float Radius, AttractByAnimation, WindScale, GravityScale, ConeMaxAngle;
}

public sealed class PhybChain
{
    public float Dampening, MaxSpeed, Friction, CollisionDampening, Repulsion;
    public uint Type;
    public List<PhybNode> Nodes = new();
    public string FirstBone => Nodes.FirstOrDefault(n => n.Bone.Length > 0)?.Bone ?? "";
}

public sealed class PhybAttract
{
    public string Bone = "";
    public short Chain, Node;
    public float Stiffness;
}

public sealed class PhybSpring
{
    public short Chain1, Chain2, Node1, Node2;
    public float Stretch, Compress;
}

public sealed class PhybSim
{
    public Vector3 Gravity, Wind;
    public short ConstraintLoop, CollisionLoop;
    public byte Flags, Group;
    public List<string> Collisions = new();
    public List<PhybChain> Chains = new();
    public List<PhybAttract> Attracts = new();
    public List<PhybSpring> Springs = new();
    public bool Simulating => (Flags & 1) != 0;
}

public sealed class PhybFile
{
    public uint Version;
    public List<PhybSim> Sims = new();

    const int NodeSize = 84, CollDataSize = 36, AttractSize = 52, SpringSize = 16;

    public static PhybFile Read(byte[] d)
    {
        var f = new PhybFile();
        if (d.Length < 12) throw new FormatException("too short for a physics file");
        f.Version = U32(d, 0);
        if (f.Version == 0) return f;                       // empty physics
        uint simOff = U32(d, 12);
        if (simOff + 4 > d.Length) throw new FormatException("simulator section past the end");
        int nSim = (int)U32(d, (int)simOff);
        if (nSim > 255) throw new FormatException($"{nSim} simulators - not a physics file?");
        int hp = (int)simOff + 4;
        int At(uint o) => o == 0xCCCCCCCCu ? (int)simOff + 4 : (int)(simOff + o + 4);
        for (int s = 0; s < nSim; s++)
        {
            var cnt = d.AsSpan(hp, 8).ToArray();
            var sim = new PhybSim
            {
                Gravity = V3(d, hp + 8), Wind = V3(d, hp + 20),
                ConstraintLoop = I16(d, hp + 32), CollisionLoop = I16(d, hp + 34),
                Flags = d[hp + 36], Group = d[hp + 37],
            };
            var offs = new uint[8];
            for (int i = 0; i < 8; i++) offs[i] = U32(d, hp + 40 + 4 * i);
            hp += 72;

            int p = At(offs[0]);
            for (int i = 0; i < cnt[0]; i++, p += CollDataSize) sim.Collisions.Add(Str(d, p));
            p = At(offs[2]);
            for (int i = 0; i < cnt[2]; i++, p += 48)
            {
                int nColl = U16(d, p), nNode = U16(d, p + 2);
                var ch = new PhybChain
                {
                    Dampening = F(d, p + 4), MaxSpeed = F(d, p + 8), Friction = F(d, p + 12),
                    CollisionDampening = F(d, p + 16), Repulsion = F(d, p + 20), Type = U32(d, p + 36),
                };
                int np = At(U32(d, p + 44));
                for (int k = 0; k < nNode; k++, np += NodeSize)
                {
                    Check(d, np, NodeSize);
                    ch.Nodes.Add(new PhybNode
                    {
                        Bone = Str(d, np), Radius = F(d, np + 32), AttractByAnimation = F(d, np + 36),
                        WindScale = F(d, np + 40), GravityScale = F(d, np + 44), ConeMaxAngle = F(d, np + 48),
                    });
                }
                sim.Chains.Add(ch);
            }
            p = At(offs[4]);
            for (int i = 0; i < cnt[4]; i++, p += AttractSize)
            {
                Check(d, p, AttractSize);
                sim.Attracts.Add(new PhybAttract { Bone = Str(d, p), Chain = I16(d, p + 44), Node = I16(d, p + 46), Stiffness = F(d, p + 48) });
            }
            p = At(offs[6]);
            for (int i = 0; i < cnt[6]; i++, p += SpringSize)
            {
                Check(d, p, SpringSize);
                sim.Springs.Add(new PhybSpring
                {
                    Chain1 = I16(d, p), Chain2 = I16(d, p + 2), Node1 = I16(d, p + 4), Node2 = I16(d, p + 6),
                    Stretch = F(d, p + 8), Compress = F(d, p + 12),
                });
            }
            f.Sims.Add(sim);
        }
        return f;
    }

    static void Check(byte[] d, int p, int n) { if (p < 0 || p + n > d.Length) throw new FormatException("entry past the end of the file"); }
    static uint U32(byte[] d, int p) { Check(d, p, 4); return BitConverter.ToUInt32(d, p); }
    static int U16(byte[] d, int p) { Check(d, p, 2); return BitConverter.ToUInt16(d, p); }
    static short I16(byte[] d, int p) { Check(d, p, 2); return BitConverter.ToInt16(d, p); }
    static float F(byte[] d, int p) { Check(d, p, 4); return BitConverter.ToSingle(d, p); }
    static Vector3 V3(byte[] d, int p) => new(F(d, p), F(d, p + 4), F(d, p + 8));
    static string Str(byte[] d, int p)
    {
        Check(d, p, 32);
        int n = Array.IndexOf(d, (byte)0, p, 32);
        return Encoding.ASCII.GetString(d, p, (n < 0 ? p + 32 : n) - p);
    }

    /// <summary>A plain-text dump (for checking against the Python reader).</summary>
    public string Dump()
    {
        var sb = new StringBuilder();
        for (int s = 0; s < Sims.Count; s++)
        {
            var sim = Sims[s];
            sb.Append($"sim {s} flags 0x{sim.Flags:x2} group {sim.Group} grav {sim.Gravity.Y:F3} chains {sim.Chains.Count}\n");
            foreach (var c in sim.Chains)
            {
                sb.Append($"  chain damp {c.Dampening:F3} maxspd {c.MaxSpeed:F3} rep {c.Repulsion:F3}\n");
                foreach (var n in c.Nodes)
                    sb.Append($"    node {n.Bone} r {n.Radius:F4} attract {n.AttractByAnimation:F3} grav {n.GravityScale:F3} cone {n.ConeMaxAngle:F3}\n");
            }
            foreach (var a in sim.Attracts) sb.Append($"  attract {a.Bone} ({a.Chain}, {a.Node}) stiff {a.Stiffness:F3}\n");
            foreach (var p in sim.Springs) sb.Append($"  spring ({p.Chain1}, {p.Chain2}, {p.Node1}, {p.Node2}, {p.Stretch:F1}, {p.Compress:F1})\n");
        }
        return sb.ToString();
    }
}

/// <summary>What the physics does in one body area, read from the file.</summary>
public sealed class PhysAreaInfo
{
    public PhysArea Area;
    public int Chains;
    public bool On;                       // some chain here is simulated
    public float SwingDeg;                // largest swing limit of a named node (180 = no limit)
    public float Dampening = float.NaN;   // smallest (the bounciest chain)
    public float MaxSpeed;
    public float PullBack;                // strongest spring back to an anchor bone
    public float Follow;                  // strongest pull back to the animation
    public float Sag;                     // gravity scale x the simulator's gravity / 9.8
    public List<string> Bones = new();

    // rough 0..1 guides for bars (not a simulation)
    public float SwingBar => On ? Math.Clamp(SwingDeg / 90f, 0, 1) : 0;
    public float BounceBar => On && !float.IsNaN(Dampening) ? Math.Clamp(1 - Dampening / 0.25f, 0, 1) : 0;
    public float SpeedBar => On ? Math.Clamp(MathF.Log10(Math.Max(MaxSpeed, 1f)) / 2f, 0, 1) : 0;
    public float PullBar => On ? Math.Clamp(Math.Max(PullBack / 0.08f, Follow), 0, 1) : 0;
    /// <summary>How much this area moves overall, 0..1 - a rough mix of the four.</summary>
    public float Movement => On ? SwingBar * (0.4f + 0.6f * BounceBar) * (0.5f + 0.5f * SpeedBar) * (1f - 0.5f * PullBar) : 0;
}

public static class PhysicsReport
{
    public static readonly PhysArea[] BodyAreas = { PhysArea.Chest, PhysArea.Butt, PhysArea.Belly, PhysArea.Thighs, PhysArea.Groin };

    public static PhysArea AreaOf(string bone)
    {
        var b = bone.ToLowerInvariant();
        if (b.Contains("mune") || b.Contains("kyokin")) return PhysArea.Chest;
        if (b.Contains("shiri")) return PhysArea.Butt;
        if (b.Contains("fukubu")) return PhysArea.Belly;
        if (b.Contains("daitai")) return PhysArea.Thighs;
        foreach (var g in new[] { "kougan", "ochinko", "inshin", "kuritto", "omanko", "koumon", "kintama", "funyachin" })
            if (b.Contains(g)) return PhysArea.Groin;
        if (b.StartsWith("j_sk_")) return PhysArea.Skirt;
        if (b.Contains("kami")) return PhysArea.Hair;
        if (b.Contains("_ear") || b.Contains("mimi") || b.Contains("zerd")) return PhysArea.Ears;
        if (b.Contains("sippo")) return PhysArea.Tail;
        return PhysArea.Other;
    }

    /// <summary>The body bones the YAS physics files simulate (every AIO / Rue+
    /// option together) - used when the active physics file isn't known.</summary>
    public static readonly HashSet<string> DefaultSimulated = new()
    {
        "j_mune_l", "j_mune_r", "iv_shiri_l", "iv_shiri_r", "ya_shiri_phys_l", "ya_shiri_phys_r",
        "ya_fukubu_phys", "iv_fukubu_phys", "iv_daitai_phys_l", "iv_daitai_phys_r", "ya_daitai_phys_l", "ya_daitai_phys_r",
        "iv_ochinko_a", "iv_kougan_l", "iv_kougan_r", "iv_funyachin_phy_a", "iv_funyachin_phy_b", "iv_funyachin_phy_c", "iv_funyachin_phy_d",
    };

    /// <summary>Bones a physics file actually moves (named nodes of running simulators).</summary>
    public static HashSet<string> Simulated(PhybFile f)
    {
        var res = new HashSet<string>();
        foreach (var sim in f.Sims.Where(s => s.Simulating))
            foreach (var ch in sim.Chains)
                foreach (var n in ch.Nodes)
                    if (n.Bone.Length > 0) res.Add(n.Bone);
        return res;
    }

    /// <summary>Which body area's physics moves a skinned bone: the bone itself or
    /// a YAS bone it hangs from is simulated. null: physics doesn't move it.</summary>
    public static PhysArea? MovedBy(string bone, IReadOnlySet<string> simulated)
    {
        string p = bone;
        for (int guard = 0; guard < 10; guard++)
        {
            if (simulated.Contains(p))
            {
                var a = AreaOf(p);
                return a is PhysArea.Skirt or PhysArea.Hair or PhysArea.Ears or PhysArea.Tail or PhysArea.Other ? null : a;
            }
            if (!GearEditor.YasParent.TryGetValue(p, out var up)) return null;
            p = up;
        }
        return null;
    }

    public static Dictionary<PhysArea, PhysAreaInfo> Areas(PhybFile f)
    {
        var res = Enum.GetValues<PhysArea>().ToDictionary(a => a, a => new PhysAreaInfo { Area = a });
        foreach (var sim in f.Sims)
        {
            float g = sim.Gravity.Length() / 9.8f;
            for (int ci = 0; ci < sim.Chains.Count; ci++)
            {
                var ch = sim.Chains[ci];
                var first = ch.FirstBone;
                if (first.Length == 0) continue;
                var info = res[AreaOf(first)];
                info.Chains++;
                if (!sim.Simulating) continue;
                info.On = true;
                foreach (var n in ch.Nodes.Where(n => n.Bone.Length > 0))
                {
                    if (!info.Bones.Contains(n.Bone)) info.Bones.Add(n.Bone);
                    info.SwingDeg = Math.Max(info.SwingDeg, Math.Min(n.ConeMaxAngle, MathF.PI) * 180f / MathF.PI);
                    info.Sag = Math.Max(info.Sag, n.GravityScale * g);
                }
                foreach (var n in ch.Nodes) info.Follow = Math.Max(info.Follow, n.AttractByAnimation);
                info.Dampening = float.IsNaN(info.Dampening) ? ch.Dampening : Math.Min(info.Dampening, ch.Dampening);
                info.MaxSpeed = Math.Max(info.MaxSpeed, ch.MaxSpeed);
                foreach (var a in sim.Attracts.Where(a => a.Chain == ci)) info.PullBack = Math.Max(info.PullBack, a.Stiffness);
            }
        }
        return res;
    }
}

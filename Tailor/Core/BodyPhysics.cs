// Tailor - changing body physics per area (0.2.71). Every change sits on top of the physics mod's own numbers: nothing is
// invented, every chain keeps its shapes, links and collisions, only how lively it is changes. Off: the area's bones just follow
// the animation (no swing, held by it).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tailor.Core;

/// <summary>One area's changes. Simple: Movement (how far it may swing and how loosely it's held), Bounce (how long it keeps
/// wobbling), Speed (how fast it may move). Advanced: each of the file's numbers on its own, as a multiplier (1 = as made).</summary>
public sealed class AreaTune
{
    public bool Off;
    public float Movement = 1, Bounce = 1, Speed = 1;
    public float Swing = 1, Damping = 1, MaxSpeed = 1, PullBack = 1, Follow = 1, Weight = 1;
    public bool Any => Off || Movement != 1 || Bounce != 1 || Speed != 1 || Swing != 1 || Damping != 1 || MaxSpeed != 1 || PullBack != 1 || Follow != 1 || Weight != 1;
    public AreaTune Clone() => (AreaTune)MemberwiseClone();
}

public static class BodyPhysics
{
    /// <summary>The areas a body physics file has that can be changed (skirt, hair, ears and tail belong to other pieces).</summary>
    public static readonly PhysArea[] Editable = { PhysArea.Chest, PhysArea.Butt, PhysArea.Belly, PhysArea.Thighs, PhysArea.Groin };

    /// <summary>The physics file with the changes on: chains are found by the area of their first named bone. Returns the file
    /// and how many chains changed.</summary>
    public static (byte[] file, int chains) Apply(byte[] phyb, IReadOnlyDictionary<PhysArea, AreaTune> tune)
    {
        var doc = PhybDoc.Read(phyb);
        int n = 0;
        foreach (var sim in doc.Sims)
            for (int ci = 0; ci < sim.Chains.Count; ci++)
            {
                var ch = sim.Chains[ci];
                var first = ch.Nodes.FirstOrDefault(x => x.Bone.Length > 0)?.Bone;
                if (first == null || !tune.TryGetValue(PhysicsReport.AreaOf(first), out var t) || !t.Any) continue;
                n++;
                if (t.Off)
                {
                    foreach (var nd in ch.Nodes) { nd.ConeMax = 0; nd.Attract = 1; }
                    ch.Dampening = 1;
                    continue;
                }
                float swing = t.Movement * t.Swing, pull = t.PullBack / MathF.Max(0.1f, t.Movement);
                float follow = t.Follow / MathF.Max(0.1f, t.Movement);
                ch.Dampening = Math.Clamp(ch.Dampening * t.Damping / MathF.Max(0.1f, t.Bounce), 0f, 1f);
                ch.MaxSpeed = MathF.Max(0f, ch.MaxSpeed * t.Speed * t.MaxSpeed);
                foreach (var nd in ch.Nodes)
                {
                    nd.ConeMax = Math.Clamp(nd.ConeMax * swing, 0f, MathF.PI);
                    nd.Attract = Math.Clamp(nd.Attract * follow, 0f, 1f);
                    nd.Gravity *= t.Weight;
                }
                // the springs back to an anchor bone that pull on this chain (stiffness at byte 48, chain number at 44)
                foreach (var a in sim.Attracts)
                {
                    if (a.Length < 52 || BitConverter.ToInt16(a, 44) != ci) continue;
                    float s = BitConverter.ToSingle(a, 48);
                    BitConverter.TryWriteBytes(a.AsSpan(48), MathF.Max(0f, s * pull));
                }
            }
        return (doc.Write(), n);
    }

    /// <summary>The settings as text (kept in Tailor's own physics mod so a later session starts from them).</summary>
    public static string Save(IReadOnlyDictionary<PhysArea, AreaTune> tune) =>
        JsonSerializer.Serialize(tune.Where(kv => kv.Value.Any).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
                                 new JsonSerializerOptions { IncludeFields = true, WriteIndented = true });

    public static Dictionary<PhysArea, AreaTune> Load(string json)
    {
        var res = new Dictionary<PhysArea, AreaTune>();
        try
        {
            var d = JsonSerializer.Deserialize<Dictionary<string, AreaTune>>(json, new JsonSerializerOptions { IncludeFields = true });
            if (d != null) foreach (var (k, v) in d) if (Enum.TryParse<PhysArea>(k, out var a)) res[a] = v;
        }
        catch { }
        return res;
    }

    /// <summary>Which file a mod gives a game path, with these options ticked: its default files, then each ticked option's
    /// (later ones win, as Penumbra's option order does). Read from the mod's own json; "" = none.</summary>
    public static string ModFileFor(string modFolder, string gamePath, IReadOnlyDictionary<string, List<string>> chosen)
    {
        string found = "";
        string Pick(JsonNode? files)
        {
            if (files is not JsonObject o) return "";
            foreach (var (k, v) in o)
                if (string.Equals(k.Replace('\\', '/'), gamePath, StringComparison.OrdinalIgnoreCase) && v != null)
                    return Path.Combine(modFolder, v.GetValue<string>().Replace('/', Path.DirectorySeparatorChar));
            return "";
        }
        try
        {
            var def = Path.Combine(modFolder, "default_mod.json");
            if (File.Exists(def)) { var f = Pick(JsonNode.Parse(File.ReadAllText(def))?["Files"]); if (f.Length > 0) found = f; }
            foreach (var g in Directory.EnumerateFiles(modFolder, "group_*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var j = JsonNode.Parse(File.ReadAllText(g));
                string name = j?["Name"]?.GetValue<string>() ?? "";
                if (!chosen.TryGetValue(name, out var on) || j?["Options"] is not JsonArray opts) continue;
                foreach (var o in opts)
                {
                    string on1 = o?["Name"]?.GetValue<string>() ?? "";
                    if (!on.Contains(on1)) continue;
                    var f = Pick(o?["Files"]);
                    if (f.Length > 0) found = f;
                }
            }
        }
        catch { }
        return found.Length > 0 && File.Exists(found) ? found : "";
    }
}

// Tailor 0.4.2 - a maker's switch that's a shape key. Some outfits hide a piercing by squeezing all of it into one point: the option file turns the shape
// (shpx_...) on from the start, and the option for the piercing turns it off again. A new piece has no such shape, so it gets a name of its own instead
// (atrx_...), and beside every line that turns the shape on stands one that turns the name off, for the same slot, item and race, and the other
// way round. Penumbra reads both by the same rules (a shape is off and a name is on unless something says otherwise), so the same option goes on
// showing and hiding the piece. The maker's own lines stay as they are.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Tailor.Core;

public static class ShapeSwitches
{
    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static bool IsCustom(string shape) => shape.StartsWith("shpx_", StringComparison.OrdinalIgnoreCase) && shape.Length > 5;
    /// <summary>The name a new piece gets for a shape that hid the old one.</summary>
    public static string NameFor(string shape) => "atrx_" + shape[5..];

    /// <summary>The shapes that squeeze a piece away whole. why: a shape does something else to it, which a new piece couldn't follow.</summary>
    public static List<string> Hiding(MdlFile m, IReadOnlyList<Piercings.Bits> piece, out string why)
    {
        why = ""; var res = new List<string>();
        for (int s = 0; s < m.Shapes.Count; s++)
        {
            bool hides = true; int hit = 0;
            foreach (var b in piece)
            {
                var to = m.ShapeCorners(s, b.Mesh); if (to.Count == 0) { hides = false; continue; } var idx = m.ReadIndices(b.Mesh); var pe = m.Element(b.Mesh, VUsage.Position)!; int points = m.Meshes[b.Mesh].VertexCount; Vector3 P(int v) { var q = m.ReadVec(b.Mesh, pe, Math.Clamp(v, 0, points - 1)); return new(q.X, q.Y, q.Z); }
                foreach (int t in b.Tris)
                {
                    Vector3 At(int k) { var p = P(idx[k]); if (!to.TryGetValue(k, out int v)) return p; hit++; return P(v); }
                    var (x, y, z) = (At(3 * t), At(3 * t + 1), At(3 * t + 2)); hides &= Vector3.Cross(y - x, z - x).Length() < 1e-10f;
                }
            }
            if (hit == 0) continue; if (!hides) { why = "one of the outfit's options bends or moves it, and a new one wouldn't follow."; return res; }
            if (!IsCustom(m.Shapes[s].Name)) { why = "the game itself hides it together with other gear, and a new one wouldn't follow."; return res; } res.Add(m.Shapes[s].Name);
        }
        return res;
    }

    static IEnumerable<(ModOptions.Container c, JsonObject edit)> Lines(ModOptions opts, string type, string key, string name) =>
        opts.Containers().SelectMany(c => (c.Node["Manipulations"] as JsonArray)?.OfType<JsonObject>().Where(x => Str(x["Type"]).Equals(type, StringComparison.OrdinalIgnoreCase)).Select(x => (c, x["Manipulation"] as JsonObject)).Where(x => Str(x.Item2?[key]).Equals(name, StringComparison.OrdinalIgnoreCase)).Select(x => (x.c, x.Item2!)) ?? Enumerable.Empty<(ModOptions.Container, JsonObject)>());
    static string Where(JsonObject e) => string.Join("|", new[] { "Slot", "Id", "GenderRaceCondition" }.Select(k => e[k] is { } v ? v.ToJsonString().Trim('"') : ""));
    static bool On(JsonObject e) => e["Entry"] is not JsonValue v || !v.TryGetValue<bool>(out var b) || b;

    /// <summary>Why a shape can't be followed by a name in this mod ("" it can).</summary>
    public static string Cannot(ModOptions opts, string shape)
    {
        var lines = Lines(opts, "Shp", "Shape", shape).ToList(); if (lines.Count == 0) return "a shape of the outfit can hide it, and nothing in this mod says when.";
        if (lines.Any(l => Str(l.edit["ConnectorCondition"]) is { Length: > 0 } c && c != "None")) return "the outfit hides it only with some other gear, and a new one wouldn't follow.";
        // the name is taken: only by the same lines the other way round (an earlier change of another size) is it the same switch
        var want = lines.Select(l => (l.c.Name, Where(l.edit), !On(l.edit))).ToHashSet(); return Lines(opts, "Atr", "Attribute", NameFor(shape)).All(l => want.Contains((l.c.Name, Where(l.edit), On(l.edit)))) ? "" : "the outfit's own switch for it can't be carried over: its name is in use for something else.";
    }

    /// <summary>Puts a line for the name beside every line for the shape; the option files that changed.</summary>
    public static HashSet<string> Follow(ModOptions opts, IEnumerable<string> shapes)
    {
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shape in shapes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Cannot(opts, shape) is { Length: > 0 } why) throw new InvalidOperationException(why); string name = NameFor(shape);
            foreach (var (c, e) in Lines(opts, "Shp", "Shape", shape).ToList())
            {
                var all = (JsonArray)c.Node["Manipulations"]!; if (Lines(opts, "Atr", "Attribute", name).Any(l => ReferenceEquals(l.c.Node, c.Node) && Where(l.edit) == Where(e))) continue;
                var n = new JsonObject(); foreach (var k in new[] { "Slot", "Id" }) if (e[k] is { } v) n[k] = v.DeepClone(); n["Attribute"] = name; if (e["GenderRaceCondition"] is { } g) n["GenderRaceCondition"] = g.DeepClone(); n["Entry"] = !On(e);
                all.Add((JsonNode)new JsonObject { ["Type"] = "Atr", ["Manipulation"] = n }); changed.Add(c.File);
            }
        }
        return changed;
    }
}

// Tailor 0.4.0 - the looks a body mod offers for its jewellery, read out of its own options. A body can carry several looks of one piercing on top
// of each other: every part has a tag for on/off (atr_tv_a...) and tags for its look (atrx_...), and an option list in the mod turns off the looks
// that aren't picked. So a list of choices that turns such tags off is a style, and a part belongs to the choices that leave all its tags on.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public sealed class BodyLooks
{
    /// <summary>One choice of a style: its key (the tag only it leaves on), its name in the mod, and the tags that are off with it.</summary>
    public sealed record Look(string Style, string Key, string Name) { public HashSet<string> Off { get; init; } = new(); public static readonly Look Plain = new("", "", ""); }
    public sealed record Style(string Name, IReadOnlyList<Look> Looks, int Picked);
    /// <summary>A part that only shows with some choices of another style (a dermal a belly ring would hang over).</summary>
    public sealed record Need(string Style, IReadOnlyList<string> Keys);

    public readonly List<Style> Styles = new();
    /// <summary>What the mod calls its on/off tags (atr_tv_i: "Belly dermal (1 below)").</summary>
    public readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static long Int(JsonNode? n) => n is JsonValue v ? v.TryGetValue<long>(out var l) ? l : v.TryGetValue<int>(out var i) ? i : 0 : 0;
    static bool IsTag(string a) => a.StartsWith("atrx_", StringComparison.OrdinalIgnoreCase) && !Jewels.IsMark(a);

    /// <param name="choices">The options picked for the mod (null: its defaults).</param>
    public static BodyLooks Read(ModOptions mod, IReadOnlyDictionary<string, List<string>>? choices = null)
    {
        var res = new BodyLooks(); var from = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static IEnumerable<(string tag, bool on)> Tags(JsonObject o) => (o["Manipulations"] as JsonArray)?.OfType<JsonObject>().Where(x => Str(x["Type"]).Equals("Atr", StringComparison.OrdinalIgnoreCase))
            .Select(x => x["Manipulation"] as JsonObject).Where(x => x != null).Select(x => (Str(x!["Attribute"]), x["Entry"] is not JsonValue e || !e.TryGetValue<bool>(out var b) || b)).Where(x => IsTag(x.Item1)) ?? Enumerable.Empty<(string, bool)>();
        if (mod.Default(create: false) is { } def) foreach (var (t, on) in Tags(def.Node)) if (!on) from.Add(t);
        foreach (var g in mod.Groups())
        {
            var options = (g["Options"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new(); string type = Str(g["Type"]);
            if (type.Equals("Imc", StringComparison.OrdinalIgnoreCase))
            {
                string slot = Str((g["Identifier"] as JsonObject)?["EquipSlot"]) switch { "Body" => "atr_tv_", "Legs" => "atr_dv_", _ => "" };
                if (slot.Length > 0) foreach (var o in options) { long mask = Int(o["AttributeMask"]); if (mask > 0 && (mask & (mask - 1)) == 0 && mask < 1 << 10) res.Names.TryAdd(slot + (char)('a' + System.Numerics.BitOperations.Log2((ulong)mask)), Str(o["Name"])); }
                continue;
            }
            if (!type.Equals("Single", StringComparison.OrdinalIgnoreCase) || options.Count < 2) continue;
            var tags = options.Select(o => Tags(o).ToList()).ToList(); var mine = tags.SelectMany(t => t).Select(t => t.tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!tags.Any(t => t.Any(x => !x.on)) && !mine.Any(from.Contains)) continue;
            var off = tags.Select(t => { var s = mine.Where(from.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase); foreach (var (tag, on) in t) if (on) s.Remove(tag); else s.Add(tag); return s; }).ToList();
            string style = Regex.Replace(Str(g["Name"]), @"^[^:]*:\s*", "");
            var looks = options.Select((o, i) =>
            {
                var only = mine.Where(t => !off[i].Contains(t) && Enumerable.Range(0, off.Count).All(j => j == i || off[j].Contains(t))).OrderBy(t => t, StringComparer.Ordinal).ToList();
                return new Look(style, only.Count > 0 ? string.Join("+", only) : Str(o["Name"]), Str(o["Name"])) { Off = off[i] };
            }).ToList();
            if (looks.All(l => l.Off.Count == 0)) continue;
            int picked = choices != null && choices.TryGetValue(Str(g["Name"]), out var c) && c.Count > 0 ? looks.FindIndex(l => l.Name == c[0]) : (int)Int(g["DefaultSettings"]);
            res.Styles.Add(new Style(style, looks, picked >= 0 && picked < looks.Count ? picked : 0));
        }
        return res;
    }

    /// <summary>What a part with these tags is: its looks (one Plain: it has none), and what else it needs. No looks: the body never shows it.</summary>
    public (IReadOnlyList<Look> looks, IReadOnlyList<Need> needs) Of(IEnumerable<string> tags)
    {
        var has = tags.Where(IsTag).ToHashSet(StringComparer.OrdinalIgnoreCase); Style? own = null; List<Look>? looks = null; var some = new List<(Style s, List<Look> on)>();
        foreach (var s in Styles)
        {
            var on = s.Looks.Where(l => !l.Off.Overlaps(has)).ToList(); if (on.Count == s.Looks.Count) continue;
            if (on.Count == 0) return (Array.Empty<Look>(), Array.Empty<Need>());
            some.Add((s, on)); if (looks == null || on.Count < looks.Count) { own = s; looks = on; }
        }
        if (looks == null) return (new[] { Look.Plain }, Array.Empty<Need>());
        return (looks, some.Where(x => x.s != own).Select(x => new Need(x.s.Name, x.on.Select(l => l.Key).ToList())).ToList());
    }

    /// <summary>The look of a style that's picked in the mod.</summary>
    public string PickedIn(string style) => Styles.FirstOrDefault(s => s.Name == style) is { } s ? s.Looks[s.Picked].Key : "";
}

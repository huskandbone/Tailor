// Tailor - the game's "extra skeleton" tables (EST): which skeleton a hairstyle (face, hat, top) loads for each race.
// 0.1.18: a hair given new bones needs an entry here (in its mod, as a Penumbra edit) so the game loads its skeleton.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public static class Est
{
    static readonly System.Text.RegularExpressions.Regex SkelPath = new(@"(c\d{4})/skeleton/hair/h(\d{4})/skl_\1h\2(\.[^/]*)?\.sklb$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>0.2.91: whose hair skeleton a loaded file is: (c0801, 115), or null. games: the game paths Penumbra gives that file for (a
    /// mod may call its file anything); without them, by its own path - Tailor's saves have a time in the name (skl_c0801h0115.t26121916200000.sklb).</summary>
    public static (string race, int skel)? SkeletonOf(string file, IEnumerable<string>? games = null)
    {
        foreach (var p in (games ?? Array.Empty<string>()).Append(file))
            if (SkelPath.Match(p.Replace('\\', '/')) is { Success: true } m) return (m.Groups[1].Value.ToLowerInvariant(), int.Parse(m.Groups[2].Value));
        return null;
    }

    public const string HairPath = "chara/xls/charadb/hairskeletontemplate.est";

    /// <summary>The table's entries: (set, race number e.g. 1801) -> skeleton number. Layout: count, then count x (set u16,
    /// race u16), then count x skeleton u16 (Penumbra's EstFile).</summary>
    public static Dictionary<(int set, int race), int> Read(byte[] d)
    {
        var res = new Dictionary<(int, int), int>();
        if (d.Length < 4) return res;
        int n = BitConverter.ToInt32(d, 0);
        if (n < 0 || 4 + n * 6L > d.Length) return res;
        for (int i = 0; i < n; i++)
        {
            int set = BitConverter.ToUInt16(d, 4 + 4 * i), race = BitConverter.ToUInt16(d, 6 + 4 * i);
            int skel = BitConverter.ToUInt16(d, 4 + 4 * n + 2 * i);
            res[(set, race)] = skel;
        }
        return res;
    }

    /// <summary>"c1801" -> ("Female", "Viera") in Penumbra's names; null for codes it doesn't know.</summary>
    public static (string gender, string race)? Names(string code)
    {
        var m = Regex.Match(code ?? "", @"^c(\d{2})(\d{2})$");
        if (!m.Success) return null;
        int r = int.Parse(m.Groups[1].Value);
        string? race = r switch
        {
            1 or 2 => "Midlander", 3 or 4 => "Highlander", 5 or 6 => "Elezen", 7 or 8 => "Miqote", 9 or 10 => "Roegadyn",
            11 or 12 => "Lalafell", 13 or 14 => "AuRa", 15 or 16 => "Hrothgar", 17 or 18 => "Viera", _ => null,
        };
        if (race == null || m.Groups[2].Value != "01") return null;
        return (r % 2 == 1 ? "Male" : "Female", race);
    }

    static readonly Regex HairSet = new(@"/obj/hair/h(\d{4})/", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The hairstyle's number from its model's game path (chara/human/c0801/obj/hair/h0123/... -> 123), -1 if none.</summary>
    public static int HairSetOf(IEnumerable<string> gamePaths)
    {
        foreach (var g in gamePaths)
        {
            var m = HairSet.Match(g.Replace('\\', '/'));
            if (m.Success) return int.Parse(m.Groups[1].Value);
        }
        return -1;
    }

    public static string SkeletonPath(string race, int skel) => $"chara/human/{race}/skeleton/hair/h{skel:D4}/skl_{race}h{skel:D4}.sklb";
    public static string PhysicsPath(string race, int skel) => $"chara/human/{race}/skeleton/hair/h{skel:D4}/phy_{race}h{skel:D4}.phyb";

    /// <summary>Penumbra's EST edit, as it writes it in a mod's option file.</summary>
    public static JsonObject Manipulation(string race, int set, int skel)
    {
        var (g, r) = Names(race) ?? throw new ArgumentException($"Unknown race {race}.");
        return new JsonObject
        {
            ["Type"] = "Est",
            ["Manipulation"] = new JsonObject { ["Entry"] = skel, ["Gender"] = g, ["Race"] = r, ["SetId"] = set, ["Slot"] = "Hair" },
        };
    }

    public static bool IsHairEst(JsonNode? n, string race, int set)
    {
        var names = Names(race);
        return names != null && n is JsonObject o && string.Equals(o["Type"]?.GetValue<string>(), "Est", StringComparison.OrdinalIgnoreCase)
            && o["Manipulation"] is JsonObject m && string.Equals(m["Slot"]?.GetValue<string>(), "Hair", StringComparison.OrdinalIgnoreCase)
            && m["SetId"] is JsonValue sv && sv.TryGetValue<int>(out var s) && s == set
            && string.Equals(m["Race"]?.GetValue<string>(), names.Value.race, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m["Gender"]?.GetValue<string>(), names.Value.gender, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Penumbra's edits (EST, EQP...) as its temporary mods take them: version 0 = a 0 byte then the JSON list (as in a mod's
/// option files), gzipped, in base64 (Penumbra's MetaApi.ConvertManips).</summary>
public static class PenumbraMeta
{
    public static string Encode(IEnumerable<JsonObject> edits)
    {
        var arr = new JsonArray();
        foreach (var e in edits) arr.Add(JsonNode.Parse(e.ToJsonString()));
        var json = System.Text.Encoding.UTF8.GetBytes(arr.ToJsonString());
        using var ms = new System.IO.MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, true))
        {
            gz.WriteByte(0);
            gz.Write(json, 0, json.Length);
        }
        return Convert.ToBase64String(ms.ToArray());
    }
}

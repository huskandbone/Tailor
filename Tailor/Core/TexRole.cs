// Tailor - what a texture is for (0.2.10, for the Size tab's suggestions): a dye map that must never be shrunk, a bump or
// mask texture, a colour texture; and whether it sits where people look closely (face, eyes, hair, ears, hats).
// Decided from the game paths it's used at, and the file's own name in the mod.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tailor.Core;

public enum TexRole { Colour, Bump, Mask, Dye, Effect, Other }

public static class TexRoles
{
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
    static string Stem(string p) => Path.GetFileNameWithoutExtension(Norm(p));

    static readonly Regex Code = new(@"^([0-9]+|[0-9a-f]{6,})$", RegexOptions.Compiled);
    static readonly Dictionary<string, TexRole> Words = new()
    {
        ["norm"] = TexRole.Bump, ["normal"] = TexRole.Bump,
        ["mask"] = TexRole.Mask, ["spec"] = TexRole.Mask, ["multi"] = TexRole.Mask,
        ["base"] = TexRole.Colour, ["diff"] = TexRole.Colour, ["diffuse"] = TexRole.Colour, ["col"] = TexRole.Colour,
    };
    static readonly Dictionary<string, TexRole> Letters = new() { ["n"] = TexRole.Bump, ["m"] = TexRole.Mask, ["s"] = TexRole.Mask, ["d"] = TexRole.Colour };

    /// <summary>The name's parts, without the codes tools add on the end ("_norm_2872063148", "_base_4130895874_72698aaa").</summary>
    static List<string> Parts(string stem)
    {
        var parts = stem.Split('_', '-', ' ', '.').Where(x => x.Length > 0).ToList();
        while (parts.Count > 1 && Code.IsMatch(parts[^1])) parts.RemoveAt(parts.Count - 1);
        return parts;
    }

    /// <summary>One name's role, or null. Whole words count anywhere (the last one wins: "hir_b_norm"); a single letter
    /// (n, m, s, d) only as the last part, since letters elsewhere are usually variants ("ear_d_id", "hir_b_mask").</summary>
    static TexRole? NameRole(string stem)
    {
        var parts = Parts(stem);
        if (parts.Any(p => p is "id" or "index")) return TexRole.Dye;
        for (int i = parts.Count - 1; i >= 0; i--) if (Words.TryGetValue(parts[i], out var r)) return r;
        return parts.Count > 1 && Letters.TryGetValue(parts[^1], out var l) ? l : null;
    }

    /// <summary>What the texture is for. A dye map (the newer gear's "_id" texture, which says which dye colour goes where)
    /// wins if any name says so: shrinking one blends its numbers and makes dye colours bleed.</summary>
    public static TexRole RoleOf(IEnumerable<string> gamePaths, string relPath)
    {
        var games = gamePaths.Select(Norm).ToList();
        if (games.Any(g => g.StartsWith("vfx/"))) return TexRole.Effect;
        var names = games.Select(Stem).Append(Stem(relPath)).ToList();      // the game's names first, then the mod's
        var roles = names.Select(NameRole).ToList();
        if (roles.Any(r => r == TexRole.Dye)) return TexRole.Dye;
        return roles.FirstOrDefault(r => r != null) ?? TexRole.Other;
    }

    static readonly Regex HeadHuman = new(@"^chara/human/c\d{4}/obj/(face|hair|zear)/", RegexOptions.Compiled);
    static readonly Regex BodyHuman = new(@"^chara/human/c\d{4}/obj/(body|tail)/", RegexOptions.Compiled);
    static readonly Regex GearSlot = new(@"^chara/(equipment|accessory)/[a-z]\d{4}/.*_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)(_|\.|$)", RegexOptions.Compiled);

    /// <summary>Somewhere people look closely: face, eyes, hair, ears, hats. All their textures keep their size (hair's
    /// look is in its bump and mask textures: it has no colour one).</summary>
    public static bool KeepSharp(IEnumerable<string> gamePaths)
    {
        foreach (var g in gamePaths.Select(Norm))
        {
            if (HeadHuman.IsMatch(g) || g.StartsWith("chara/common/texture/eye/") || g.Contains("/decal_face/")) return true;
            var m = GearSlot.Match(g);
            if (m.Success && m.Groups[2].Value == "met") return true;
        }
        return false;
    }

    /// <summary>Where a colour texture may go down to 1024: body and tail skin, and chest, hands, legs and feet gear and
    /// accessories. Not weapons, not shared game textures (chara/common), not anything unknown.</summary>
    public static bool ColourMayShrink(IEnumerable<string> gamePaths)
    {
        var games = gamePaths.Select(Norm).ToList();
        if (games.Count == 0 || KeepSharp(games)) return false;
        return games.All(g => BodyHuman.IsMatch(g) || GearSlot.IsMatch(g));
    }

    /// <summary>Only textures on characters (gear, accessories, bodies) are looked at; shared game textures and
    /// weapons, mounts, monsters are left alone.</summary>
    public static bool OnCharacter(IEnumerable<string> gamePaths)
    {
        var games = gamePaths.Select(Norm).ToList();
        return games.Count > 0 && games.All(g => g.StartsWith("chara/human/") || g.StartsWith("chara/equipment/") || g.StartsWith("chara/accessory/"));
    }
}

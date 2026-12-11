// Tailor - the Size tab's reckoning: every file a mod puts on your character (or could, 0.2.9: emotes, effects and
// sounds your mods swap in that aren't playing right now), how big it is, what kind it is, which mod it's from, why
// it's big, and what would make it smaller. Reads files only; changing them is the tab's job (with a backup).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Tailor.Core;

public sealed class SizeFile
{
    public string FullPath = "";
    public string ModDir = "";
    public string RelPath = "";
    public List<string> GamePaths = new();
    public string Kind = "";        // the extension: tex, mdl, mtrl, scd, avfx...
    public string KindName = "";    // in plain words (ModFiles.Kinds): Textures, Emotes and animations, Effects...
    public bool OnYou;              // loaded on your character right now (else: a file your mods swap in that could travel with you)
    public long Bytes;
    public TexInfo? Tex;
    public int Triangles;
    public string Sha = "";         // textures only, to spot the same picture saved twice
    public int Suggest;             // a longest side worth making it (its own size: only compressed; 0: none)
    public long SuggestSaves;
    public bool SuggestViaPenumbra; // done through Penumbra's converter, so the saving is an estimate
    public string SuggestWhy = "";
    public TexRole Role;            // textures: what it's for (colour, bump, mask, dye map...)
    public string LeftAlone = "";   // textures the fixes never touch, and why (a dye map, an effect...)

    /// <summary>On an accessory (earrings, necklace, bracelets, rings): a few pixels on screen most of the time.</summary>
    public bool Small => GamePaths.Any(g => g.StartsWith("chara/accessory/", StringComparison.OrdinalIgnoreCase));
    public long Vram => Tex?.Vram ?? 0;
}

public sealed class SizeMod
{
    public string ModDir = "";
    public string ModName = "";
    public List<SizeFile> Files = new();
    public long Bytes => Files.Sum(f => f.Bytes);
    public long Vram => Files.Sum(f => f.Vram);
    public int Triangles => Files.Sum(f => f.Triangles);
    public long Saves => Files.Sum(f => f.SuggestSaves);
    public long NotOnYouBytes => Files.Where(f => !f.OnYou).Sum(f => f.Bytes);
    /// <summary>Size on disk by kind, biggest first.</summary>
    public List<(string kind, int count, long bytes)> ByKind => SizeReport.ByKind(Files);
    public List<string> Reasons = new();
}

public sealed class SizeTotals
{
    public int Files, Mods;
    public long Bytes, Vram, Saves;
    public int Triangles;
    public int Unread;              // files that couldn't be opened
    public List<(string kind, int count, long bytes)> Kinds = new();
}

public static class SizeReport
{
    public const int DenseModel = 150_000;      // triangles in one mod worth a word
    public const long Big = 8L << 20;           // a texture this big (8 MiB) gets a look

    /// <summary>Reads each file (sizes, texture headers, model headers). <paramref name="unread"/>: files that couldn't
    /// be opened. A file listed twice is read once (loaded on you wins).</summary>
    public static List<SizeFile> Read(IEnumerable<(string full, string modDir, string rel, List<string> games, bool onYou)> files, out int unread)
    {
        unread = 0;
        var res = new List<SizeFile>();
        var seen = new Dictionary<string, SizeFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (full, modDir, rel, games, onYou) in files)
        {
            if (seen.TryGetValue(full, out var had))
            {
                had.OnYou |= onYou;
                foreach (var g in games) if (!had.GamePaths.Contains(g, StringComparer.OrdinalIgnoreCase)) had.GamePaths.Add(g);
                continue;
            }
            var f = new SizeFile { FullPath = full, ModDir = modDir, RelPath = rel, GamePaths = games.OrderBy(g => g).ToList(), OnYou = onYou,
                                   Kind = Path.GetExtension(full).TrimStart('.').ToLowerInvariant() };
            f.KindName = ModFiles.KindOf(f.GamePaths.FirstOrDefault() ?? rel);
            try
            {
                if (f.Kind is "tex" or "mdl")
                {
                    var b = File.ReadAllBytes(full);
                    f.Bytes = b.Length;
                    if (f.Kind == "tex")
                    {
                        f.Tex = TexShrink.Read(b);
                        if (b.Length >= Big) f.Sha = Convert.ToHexString(SHA1.HashData(b));
                    }
                    else f.Triangles = TexShrink.ModelTriangles(b);
                }
                else f.Bytes = new FileInfo(full).Length;
            }
            catch { unread++; continue; }
            Suggest(f);
            seen[full] = f;
            res.Add(f);
        }
        return res;
    }

    /// <summary>Groups files by mod, biggest first, with each mod's reasons and the totals.</summary>
    public static List<SizeMod> Group(IEnumerable<SizeFile> files, IReadOnlyDictionary<string, string> modNames, int unread, out SizeTotals totals)
    {
        totals = new SizeTotals { Unread = unread };
        var mods = new Dictionary<string, SizeMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (!mods.TryGetValue(f.ModDir, out var m)) mods[f.ModDir] = m = new SizeMod { ModDir = f.ModDir, ModName = modNames.GetValueOrDefault(f.ModDir, f.ModDir) };
            m.Files.Add(f);
        }
        var list = mods.Values.ToList();
        var shaCount = list.SelectMany(m => m.Files).Where(f => f.Sha.Length > 0).GroupBy(f => f.Sha).ToDictionary(g => g.Key, g => g.Count());
        foreach (var m in list)
        {
            m.Files = m.Files.OrderByDescending(f => Math.Max(f.Vram, f.Bytes)).ToList();
            m.Reasons = Reasons(m, shaCount);
        }
        list = list.OrderByDescending(m => m.Vram + m.Bytes).ToList();
        totals.Mods = list.Count;
        totals.Files = list.Sum(m => m.Files.Count);
        totals.Bytes = list.Sum(m => m.Bytes);
        totals.Vram = list.Sum(m => m.Vram);
        totals.Triangles = list.Sum(m => m.Triangles);
        totals.Saves = list.Sum(m => m.Saves);
        totals.Kinds = ByKind(list.SelectMany(m => m.Files));
        return list;
    }

    /// <summary>Size on disk by kind, in ModFiles.Kinds order (every kind, even empty ones).</summary>
    public static List<(string kind, int count, long bytes)> ByKind(IEnumerable<SizeFile> files)
    {
        var by = files.GroupBy(f => f.KindName).ToDictionary(g => g.Key, g => (g.Count(), g.Sum(f => f.Bytes)));
        return ModFiles.Kinds.Select(k => by.TryGetValue(k, out var v) ? (k, v.Item1, v.Item2) : (k, 0, 0L)).ToList();
    }

    /// <summary>What's worth doing to a texture: accessories to 512, anything bigger than 2048 to 2048, and an
    /// uncompressed one compressed (BC7) even at its own size - when it can be done (see TexShrink.PlanFor).</summary>
    /// <summary>The sizes the fixes aim for (0.2.10): accessories 512; bump and mask textures 1024; colour textures 1024
    /// on body and tail skin, chest, hands, legs and feet gear; face, eyes, hair, ears and hats keep every texture (2048
    /// at most); nothing over 2048; uncompressed ones compressed. Never: dye maps, effects, anything not on a
    /// body or gear.</summary>
    public const int Light = 1024;

    public static void Suggest(SizeFile f)
    {
        f.Suggest = 0; f.SuggestSaves = 0; f.SuggestViaPenumbra = false; f.SuggestWhy = ""; f.LeftAlone = "";
        if (f.Tex is not { } t) return;
        f.Role = TexRoles.RoleOf(f.GamePaths, f.RelPath);
        f.LeftAlone = LeftAloneWhy(f);
        if (f.LeftAlone.Length > 0) return;
        int target = t.Largest;
        string why = "";
        if (f.Small && target > 512) { target = 512; why = "on an accessory: 512 looks the same at that size"; }
        else
        {
            if (target > 2048) { target = 2048; why = "2048 is what the game's own gear uses"; }
            if (target > Light && f.Role is TexRole.Bump or TexRole.Mask && !TexRoles.KeepSharp(f.GamePaths))
            {
                target = Light;
                why = f.Role == TexRole.Bump ? "a bump texture (shading detail): 1024 looks the same from a step away"
                                             : "a mask texture (shine and the like): 1024 looks the same from a step away";
            }
            else if (target > Light && TexRoles.ColourMayShrink(f.GamePaths))
            {
                target = Light;
                why = "colour on body, gear or a tail: 1024 is plenty there (face, eyes, hair, ears and hats keep theirs)";
            }
        }
        bool compress = !t.Compressed && t.Vram >= (1L << 20);
        if (target == t.Largest && !compress) return;
        var plan = TexShrink.PlanFor(t, target);
        if (!plan.Ok) return;
        f.Suggest = target;
        f.SuggestSaves = t.Vram - plan.After;
        f.SuggestViaPenumbra = plan.ViaPenumbra;
        string size = target == t.Largest ? $"{t.Width}x{t.Height} {t.FormatName}, uncompressed: BC7 is about a quarter of the size"
                    : $"{t.Width}x{t.Height}, {why}";
        f.SuggestWhy = size + (plan.ViaPenumbra ? " (through Penumbra's converter)" : "");
    }

    /// <summary>Why the fixes never touch this texture (empty: they may).</summary>
    public static string LeftAloneWhy(SizeFile f)
    {
        if (f.Tex == null) return "";
        if (f.Role == TexRole.Dye) return "A dye map (it says which dye colour goes where): making it smaller would make dye colours bleed at the edges, so Tailor never touches it.";
        if (f.Role == TexRole.Effect) return "An effect's texture: left as it is.";
        if (!TexRoles.OnCharacter(f.GamePaths)) return "Not on a body or gear (a shared game texture, a weapon...): left as it is.";
        return "";
    }

    static List<string> Reasons(SizeMod m, Dictionary<string, int> shaCount)
    {
        var r = new List<string>();
        var sug = m.Files.Where(f => f.Suggest > 0).ToList();
        if (sug.Count > 0)
            r.Add($"{sug.Count} texture{S(sug.Count)} bigger than {(sug.Count == 1 ? "it needs" : "they need")} to be (saves {(sug.Any(f => f.SuggestViaPenumbra) ? "about " : "")}{MiB(sug.Sum(f => f.SuggestSaves))})");
        var raw = m.Files.Where(f => f.Tex is { Compressed: false } t && t.Vram >= (1L << 20)).ToList();
        if (raw.Count > 0)
            r.Add($"{raw.Count} uncompressed texture{S(raw.Count)} ({MiB(raw.Sum(f => f.Vram))}): compressed, {(raw.Count == 1 ? "it's" : "they're")} about a quarter of the size");
        var stuck = m.Files.Where(f => f.Tex is { } t && t.Largest > 2048 && f.Suggest == 0 && f.LeftAlone.Length == 0).ToList();
        if (stuck.Count > 0)
            r.Add($"{stuck.Count} texture{S(stuck.Count)} at {stuck.Max(f => f.Tex!.Largest)} Tailor can't make smaller (layered, or a kind it doesn't convert)");
        int tris = m.Triangles;
        if (tris >= DenseModel) r.Add($"a very dense model (about {tris / 1000:N0}k triangles)");
        int dups = m.Files.Count(f => f.Sha.Length > 0 && shaCount.GetValueOrDefault(f.Sha) > 1);
        if (dups > 1) r.Add($"the same picture saved {dups} times under different names");
        long moving = m.Files.Where(f => f.KindName is ModFiles.Animations or ModFiles.Effects or ModFiles.Sounds).Sum(f => f.Bytes);
        if (moving >= (2L << 20) && moving * 2 >= m.Bytes)
            r.Add(m.NotOnYouBytes > 0 ? $"mostly emotes, effects and sounds ({MiB(moving)}): they play only now and then, but other players download all of them"
                                      : $"mostly emotes, effects and sounds ({MiB(moving)})");
        return r;
    }

    static string S(int n) => n == 1 ? "" : "s";

    public static string MiB(long bytes) => bytes >= (1L << 20) ? $"{bytes / 1048576.0:0.0} MiB" : $"{Math.Max(1, bytes / 1024)} KiB";
}

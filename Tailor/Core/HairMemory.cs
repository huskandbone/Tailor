// 0.2.21: what Tailor did to a hair is remembered. Every save of a hair with bones keeps, with its backup, the settings it was
// made with (hair.json) and where the files as they were before Tailor's first bones are. Opened again, the hair starts from
// those files with those settings: changing the bones replaces them, and nothing is done twice (a second set of bones, a
// posed lock reshaping the hair again, movement changed on top of changed physics).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Tailor.Core;

/// <summary>The settings a hair was saved with (hair.json in the save's backup folder).</summary>
public sealed class SavedHair
{
    public const string FileName = "hair.json";
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public bool On, KeepWeights;                 // Add hair bones ticked; the hair's own weights kept
    public EditSettings Edit = new();
    public HairBoneSettings Bones = new();
    public List<HairLockSave> Locks = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public EarCoverSettings? Ear;      // 0.3.0: its ear holes covered
    public string Race = "";
    public int Set;
    public int? Est;                             // the skeleton the mod gave the hairstyle after the save (null: none)
    /// <summary>Each file as it was before Tailor's first bones: path in the mod -> the backup folder that has it.</summary>
    public Dictionary<string, string> Before = new();

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static SavedHair? FromJson(string s) => JsonSerializer.Deserialize<SavedHair>(s, Json);
    public static SavedHair? Read(string folder)
    {
        try { var f = Path.Combine(folder, FileName); return File.Exists(f) ? FromJson(File.ReadAllText(f)) : null; } catch { return null; }
    }
}

/// <summary>A hair's mod as it was before Tailor's bones: its model, options, skeleton and physics.</summary>
public sealed class HairWas
{
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');
    static bool IsSkel(string p) => p.EndsWith(".sklb", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".phyb", StringComparison.OrdinalIgnoreCase);

    public string ModRoot = "", HairRel = "";
    public Dictionary<string, string> Before = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string?> _files = new(StringComparer.OrdinalIgnoreCase);    // path in the mod -> the backed up file (null: it wasn't there)
    public ModOptions Options = null!;
    /// <summary>The model as it was (null: the one on disk is the one to start from).</summary>
    public byte[]? Model;

    /// <summary>Reads it from the backups (backups: the mod's backup folder); null if one of them is gone or damaged.</summary>
    public static HairWas? Load(string modRoot, string hairRel, string backups, IReadOnlyDictionary<string, string> before)
    {
        var w = new HairWas { ModRoot = modRoot, HairRel = Norm(hairRel) };
        var entries = new Dictionary<string, BackupEntry>(StringComparer.OrdinalIgnoreCase);
        var json = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var (rel0, folder) in before)
            {
                string rel = Norm(rel0);
                if (!entries.TryGetValue(folder, out var e))
                {
                    string dir = Path.Combine(backups, Path.GetFileName(folder));
                    e = JsonSerializer.Deserialize<BackupEntry>(File.ReadAllText(Path.Combine(dir, "manifest.json")));
                    if (e == null) return null;
                    e.Folder = dir;
                    entries[folder] = e;
                }
                int i = e.Files.FindIndex(f => string.Equals(Norm(f), rel, StringComparison.OrdinalIgnoreCase));
                if (i < 0) return null;
                w.Before[rel] = folder;
                string? file = e.Created.Any(c => string.Equals(Norm(c), rel, StringComparison.OrdinalIgnoreCase)) ? null : e.SetFile(i);
                byte[]? bytes = null;
                if (file != null)
                {
                    bytes = File.ReadAllBytes(file);
                    if (BackupStore.Sha(bytes) != e.ShasBefore[i]) return null;
                }
                w._files[rel] = file;
                if (rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) json[rel] = bytes;
                if (string.Equals(rel, w.HairRel, StringComparison.OrdinalIgnoreCase)) w.Model = bytes;
            }
            w.Options = new ModOptions(modRoot, json);
            return w;
        }
        catch { return null; }
    }

    /// <summary>0.2.23: the skeleton and physics files Tailor's saves added to the mod (they weren't there before its first bones).</summary>
    public IEnumerable<string> AddedSkeletons => _files.Where(kv => kv.Value == null && IsSkel(kv.Key)).Select(kv => kv.Key);

    /// <summary>The mod as it is on disk now (nothing to go back to).</summary>
    public static HairWas AsIs(string modRoot) => new() { ModRoot = modRoot, Options = new ModOptions(modRoot) };

    /// <summary>The file on disk that had this game path's contents; "" if the mod brought none.</summary>
    public string FileFor(string gamePath)
    {
        if (Options.FileFor(gamePath) is not { } rel) return "";
        return _files.TryGetValue(Norm(rel), out var f) ? f ?? "" : Path.Combine(ModRoot, rel);
    }

    static List<ModOptions.Container> Bringing(ModOptions o, string hairRel) =>
        o.AllProviding(hairRel) is { Count: > 0 } cs ? cs : o.Default(false) is { } d ? new List<ModOptions.Container> { d } : new List<ModOptions.Container>();

    static List<KeyValuePair<string, string>> SkelFiles(ModOptions.Container? c, string? race)
    {
        var res = new List<KeyValuePair<string, string>>();
        if (c?.Node["Files"] is not JsonObject files) return res;
        foreach (var kv in files)
        {
            string gp = Norm(kv.Key).ToLowerInvariant();
            if (!IsSkel(gp) || !gp.Contains("/skeleton/hair/") || !gp.StartsWith("chara/human/" + (race ?? ""), StringComparison.Ordinal)) continue;
            if (kv.Value is JsonValue v && v.TryGetValue<string>(out var r)) res.Add(new(gp, Norm(r)));
        }
        return res.OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
    }

    static List<JsonObject> Ests(ModOptions.Container? c, string race, int set) =>
        c?.Node["Manipulations"] is JsonArray arr ? arr.Where(n => Est.IsHairEst(n, race, set)).Select(n => (JsonObject)n!).ToList() : new();

    /// <summary>Takes Tailor's bones for this hairstyle and race out of the mod's options (changed in place: the hair's options bring
    /// the skeletons they brought before), and adds those skeleton / physics files as they were to files. Returns the option files
    /// changed.</summary>
    public HashSet<string> Undo(ModOptions now, string race, int set, IDictionary<string, byte[]> files)
    {
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var was = Options.Containers().ToList();
        var all = now.Containers().ToList();
        foreach (var c in Bringing(now, HairRel))
        {
            int nth = all.Where(x => x.Name == c.Name).TakeWhile(x => !ReferenceEquals(x.Node, c.Node)).Count();
            var w = was.Where(x => x.Name == c.Name).Skip(nth).FirstOrDefault();
            if (w == null && c.Name != "Default") continue;          // an option made since: nothing to go back to
            var have = SkelFiles(c, race); var want = SkelFiles(w, race);
            if (!have.SequenceEqual(want))
            {
                var node = c.Node["Files"] as JsonObject ?? (JsonObject)(c.Node["Files"] = new JsonObject());
                foreach (var k in node.Select(kv => kv.Key).Where(k => have.Any(h => h.Key == Norm(k).ToLowerInvariant())).ToList()) node.Remove(k);
                foreach (var (gp, rel) in want) now.SetFile(c, gp, rel);
                changed.Add(c.File);
            }
            foreach (var (_, rel) in want)
                if (_files.TryGetValue(rel, out var f) && f != null) files[rel] = File.ReadAllBytes(f);
            var e0 = Ests(c, race, set); var e1 = Ests(w, race, set);
            if (!e0.Select(x => x.ToJsonString()).SequenceEqual(e1.Select(x => x.ToJsonString())))
            {
                var arr = c.Node["Manipulations"] as JsonArray ?? (JsonArray)(c.Node["Manipulations"] = new JsonArray());
                foreach (var x in e0) arr.Remove(x);
                foreach (var x in e1) arr.Add(JsonNode.Parse(x.ToJsonString()));
                changed.Add(c.File);
            }
        }
        return changed;
    }

    /// <summary>The hair's options bring the same skeletons now as they did before, and none of those files was changed (Tailor's
    /// bones are gone again).</summary>
    public bool SameSkeletons(ModOptions now)
    {
        string Text(ModOptions o) => string.Join("\n", Bringing(o, HairRel).Select(c => string.Join(";", SkelFiles(c, null).Select(x => x.Key + ">" + x.Value)) + "|" +
            (c.Node["Manipulations"] is JsonArray a ? string.Join(";", a.OfType<JsonObject>().Where(x => x["Type"]?.ToString() == "Est").Select(x => x.ToJsonString())) : "")));
        return Text(now) == Text(Options) && !_files.Any(f => IsSkel(f.Key));
    }
}

/// <summary>What the backups know about a hair's bones.</summary>
public sealed class HairMemory
{
    public HairWas Was = null!;
    /// <summary>The settings it was saved with; null: saved by 0.2.20 or older, which didn't keep them.</summary>
    public SavedHair? Saved;
    public DateTime When;
    /// <summary>Older saves: what kind of bones, from the backup's note.</summary>
    public bool Held, OwnBones;
    public int GameSkel;

    static readonly Regex BoneNote = new(@"new hair bones in skeleton h\d|game's hair skeleton h\d|physics changed \(skeleton|game's side hair bones|game's back hair bones|bones it came with \(h", RegexOptions.Compiled);
    // changes to the hair a step back would lose: then the model stays as it is, and only its skeleton goes back
    static readonly Regex OtherEdits = new(@"refit |parts under hats|YAS|own fit|moved/scaled|reweighted|follows set|pieces added|tight", RegexOptions.Compiled);
    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/');

    static string At(BackupEntry e, string rel, bool after)
    {
        if (!e.IsSet) return after ? e.ShaAfter : e.ShaBefore;
        int i = e.Files.FindIndex(f => string.Equals(Norm(f), rel, StringComparison.OrdinalIgnoreCase));
        var l = after ? e.ShasAfter : e.ShasBefore;
        return i >= 0 && i < l.Count ? l[i] : "";
    }

    /// <summary>Background: the bones Tailor gave the hair as it is on disk now (disk: the model's bytes); null: none, or the
    /// backups they'd be worked out from are gone.</summary>
    public static HairMemory? Find(BackupStore store, string modRoot, string modDir, string hairRel, byte[] disk)
    {
        string rel = Norm(hairRel), sha = BackupStore.Sha(disk);
        var all = store.List(modDir, hairRel).Where(e => !e.Note.StartsWith("before restoring", StringComparison.Ordinal)).ToList();     // newest first
        int at = all.FindIndex(e => string.Equals(At(e, rel, true), sha, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return null;
        var top = all[at];
        string backups = Path.GetDirectoryName(top.Folder)!;
        var now = new ModOptions(modRoot);
        // the skeleton and physics it was saved with are still there
        bool Intact(BackupEntry e) => e.Files.Select((f, i) => (f, i)).Where(x => x.f.EndsWith(".sklb", StringComparison.OrdinalIgnoreCase) || x.f.EndsWith(".phyb", StringComparison.OrdinalIgnoreCase))
            .All(x => x.i < e.ShasAfter.Count && (e.ShasAfter[x.i].Length == 0
                // 0.2.31: a file the save took out (an earlier save's skeleton) is right when it's still gone
                ? !File.Exists(Path.Combine(modRoot, x.f))
                : File.Exists(Path.Combine(modRoot, x.f)) && BackupStore.Sha(File.ReadAllBytes(Path.Combine(modRoot, x.f))) == e.ShasAfter[x.i]));
        if (SavedHair.Read(top.Folder) is { } saved)
        {
            if (!Intact(top) || now.HairEst(saved.Race, saved.Set) != saved.Est) return null;
            return HairWas.Load(modRoot, rel, backups, saved.Before) is { Model: not null } w ? new HairMemory { Was = w, Saved = saved, When = top.Saved } : null;
        }
        // older saves: back from save to save, to the first that gave it bones
        var chain = new List<BackupEntry>();
        string cur = sha;
        for (int i = at; i < all.Count; i++)
        {
            if (!string.Equals(At(all[i], rel, true), cur, StringComparison.OrdinalIgnoreCase)) continue;
            chain.Add(all[i]);
            cur = At(all[i], rel, false);
        }
        int first = chain.FindLastIndex(e => e.IsSet && BoneNote.IsMatch(e.Note));
        // bones taken off since: there are none
        if (first < 0 || chain.Take(chain.FindIndex(e => e.IsSet && BoneNote.IsMatch(e.Note))).Any(e => e.Note.Contains("hair bones taken off"))) return null;
        chain = chain.Take(first + 1).ToList();
        var last = chain.First(e => e.IsSet && BoneNote.IsMatch(e.Note));
        if (!Intact(last)) return null;
        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Enumerable.Reverse(chain).Where(e => e.IsSet))
            foreach (var f in e.Files) before.TryAdd(Norm(f), Path.GetFileName(e.Folder));
        if (chain.Any(e => OtherEdits.IsMatch(e.Note))) before.Remove(rel);
        if (HairWas.Load(modRoot, rel, backups, before) is not { } was || was.SameSkeletons(now)) return null;
        var m = Regex.Match(last.Note, @"game's hair skeleton h(\d{4})");
        return new HairMemory
        {
            Was = was, When = last.Saved, OwnBones = last.Note.Contains("new hair bones in skeleton"), GameSkel = m.Success ? int.Parse(m.Groups[1].Value) : 0,
            Held = last.Note.Contains("side hair bones") || last.Note.Contains("back hair bones") || last.Note.Contains("bones it came with"),
        };
    }

    /// <summary>After a save (entry: its backup): keeps the settings with it (s; null: none to keep), and gives the hair as it was
    /// before the first bones. was: the same from the saves before, if any.</summary>
    public static HairWas? Keep(BackupEntry entry, string modRoot, string hairRel, HairWas? was, SavedHair? s)
    {
        string rel = Norm(hairRel), folder = Path.GetFileName(entry.Folder);
        var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (was != null) foreach (var (k, v) in was.Before) before[k] = v;
        foreach (var f in entry.Files) before.TryAdd(Norm(f), folder);
        if (s != null)
        {
            s.Before = before;
            s.Est = new ModOptions(modRoot).HairEst(s.Race, s.Set);
            BackupStore.WriteAtomic(Path.Combine(entry.Folder, SavedHair.FileName), System.Text.Encoding.UTF8.GetBytes(s.ToJson()));
        }
        return HairWas.Load(modRoot, rel, Path.GetDirectoryName(entry.Folder)!, before);
    }
}

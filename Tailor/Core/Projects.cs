// 0.2.41: active projects. What's being worked on (edits, a mashup's sections, trims, cuts, picked strands) is written to
// Tailor's own folder a moment after each change, so closing the piece, a new build reloading Tailor, or the game closing
// never loses it: the Projects list opens it again as it was. One project per piece (mod folder + file).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tailor.Core;

/// <summary>A section added to a mashup (or one of the hair's own made a part, or picked strands), as written to disk.</summary>
public sealed class ProjectAdd
{
    public string SrcFile = "";          // the model it came from (full path); "" = the piece itself as opened
    public string GamePath = "", ModDir = "", Name = "";
    public int Mesh, Section = -1;
    public int[]? Tris;
    public bool Hair, FrontOnly, ShortOnly, NoScalp, SideOnly, Picked;
    public string PickedFrom = "";       // 0.2.65: picked out of this added section (by its name)
    public bool OwnLook;                 // 0.2.66: an added hair section keeps its own material (else the base hair's)
    public string Piercing = "";         // 0.2.78: one of Neolithe's piercings (Piercings.Kind.Key)
    public bool OnBaseBones;             // 0.2.67: an added hair section rides this hair's bones (else the ones it came with)
}

public sealed class ProjectCut { public float X, Y, Z, Radius; public bool Piece; }

public sealed class Project
{
    public const int Keep = 40;
    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public string Id = "";
    public DateTime Changed;             // UTC
    public DateTime? SavedTo;            // UTC: last saved into a mod (or as a new mod) - the work stays here too
    public string SavedWhere = "";
    // the piece
    public string FullPath = "", ModDir = "", ModName = "", RelPath = "", Slot = "";
    public List<string> GamePaths = new();
    public string OpenedSha = "";        // the file as it was when the work started on it
    // the work
    public EditSettings Edit = new();
    public SavedHair? Hair;              // 0.2.82: a hair's bones, how they're placed and how they move (null: not a hair, or an older project)
    public List<int> MashOff = new();
    public List<ProjectAdd> Adds = new();
    public List<ProjectCut> Cuts = new();
    public string MashName = "";
    public string Note = "";             // 0.2.51: why an earlier copy was kept ("before Clear 12 strokes")
    [JsonIgnore] public bool FromHistory;

    public string Label => $"{Slot} - {ModName}";
    public bool IsMashup => MashOff.Count > 0 || Cuts.Count > 0 || Adds.Any(a => !a.Picked && a.Section < 0 && a.Piercing.Length == 0);
    public string Summary
    {
        get
        {
            var bits = new List<string>();
            int added = Adds.Count(a => !a.Picked && a.Section < 0 && a.Piercing.Length == 0), pierced = Adds.Count(a => a.Piercing.Length > 0);
            if (MashOff.Count > 0) bits.Add($"{MashOff.Count} section(s) left out");
            if (added > 0) bits.Add($"{added} added");
            if (pierced > 0) bits.Add($"{pierced} piercing(s)");
            if (Cuts.Count > 0) bits.Add($"{Cuts.Count} cut(s)");
            int parts = Adds.Count(a => a.Picked || a.Section >= 0);
            if (parts > 0) bits.Add($"{parts} part(s) of their own");
            if (Edit.Any) bits.Add("edits");
            if (Hair is { On: true }) bits.Add(Hair.Bones.Held && Hair.Bones.Game && !Hair.Bones.Manual ? "Held" : "hair bones");
            return bits.Count > 0 ? string.Join(", ", bits) : "no changes";
        }
    }

    public static string KeyOf(string modDir, string relPath) => (modDir + "|" + relPath.Replace('\\', '/')).ToLowerInvariant();
    public string Key => KeyOf(ModDir, RelPath);

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static Project? FromJson(string s) { try { return JsonSerializer.Deserialize<Project>(s, Json); } catch { return null; } }
}

/// <summary>The projects folder: one file per piece, newest first; the oldest past <see cref="Project.Keep"/> go.</summary>
public sealed class ProjectStore
{
    public readonly string Folder;
    public ProjectStore(string configDir) { Folder = Path.Combine(configDir, "projects"); }

    static string FileName(string key)
    {
        var h = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..12];
        return h + ".json";
    }

    /// <summary>0.2.61: each file's project as last read (by its write time), so only changed files are read again.</summary>
    readonly Dictionary<string, (DateTime at, Project p)> _read = new();

    /// <summary>Every kept project, newest first. Reads only files changed since the last call (not on the game's frame:
    /// the list window calls it from a background task).</summary>
    public List<Project> All()
    {
        var res = new List<Project>();
        lock (_read)
        {
            try
            {
                if (!Directory.Exists(Folder)) return res;
                var seen = new HashSet<string>();
                foreach (var f in Directory.EnumerateFiles(Folder, "*.json"))
                {
                    seen.Add(f);
                    var at = File.GetLastWriteTimeUtc(f);
                    if (!_read.TryGetValue(f, out var had) || had.at != at)
                    {
                        if (Project.FromJson(File.ReadAllText(f)) is not { } p) continue;
                        p.Id = Path.GetFileNameWithoutExtension(f);
                        _read[f] = had = (at, p);
                    }
                    res.Add(had.p);
                }
                foreach (var gone in _read.Keys.Where(k => !seen.Contains(k)).ToList()) _read.Remove(gone);
            }
            catch { }
        }
        return res.OrderByDescending(p => p.Changed).ToList();
    }

    public Project? For(string modDir, string relPath)
    {
        try
        {
            var f = Path.Combine(Folder, FileName(Project.KeyOf(modDir, relPath)));
            return File.Exists(f) ? Project.FromJson(File.ReadAllText(f)) is { } p ? Tag(p, f) : null : null;
        }
        catch { return null; }
        static Project Tag(Project p, string f) { p.Id = Path.GetFileNameWithoutExtension(f); return p; }
    }

    /// <summary>Writes it (through a temporary file, so a crash mid-write can't leave half a project).</summary>
    public void Write(Project p, bool keepCopy = false)
    {
        Directory.CreateDirectory(Folder);
        string name = FileName(p.Key);
        p.Id = Path.GetFileNameWithoutExtension(name);
        string f = Path.Combine(Folder, name), tmp = f + ".tmp";
        File.WriteAllText(tmp, p.ToJson());
        File.Move(tmp, f, true);
        try { KeepHistory(p, p.Id, keepCopy); } catch { }
        // the oldest go past the limit
        try
        {
            var files = new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc).ToList();
            foreach (var old in files.Skip(Project.Keep)) old.Delete();
        }
        catch { }
    }

    /// <summary>0.2.51: earlier copies of a project, newest first (when, file, why).</summary>
    public List<(DateTime when, string file, string note)> History(string id)
    {
        var res = new List<(DateTime, string, string)>();
        try
        {
            var dir = Path.Combine(Folder, "history", id);
            if (!Directory.Exists(dir)) return res;
            foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
                if (Project.FromJson(File.ReadAllText(f)) is { } p) res.Add((p.Changed, f, p.Note.Length > 0 ? p.Note : p.Summary));
        }
        catch { }
        return res.OrderByDescending(x => Path.GetFileName(x.Item2), StringComparer.Ordinal).ToList();     // file names are the time kept
    }

    public Project? ReadFile(string file)
    {
        try { if (Project.FromJson(File.ReadAllText(file)) is { } p) { p.Id = Path.GetFileName(Path.GetDirectoryName(file)) ?? ""; p.FromHistory = true; return p; } }
        catch { }
        return null;
    }

    /// <summary>0.2.51: a copy kept in the project's history (once a minute at most, unless forced: before Clear or Reset),
    /// the newest 40 per project.</summary>
    void KeepHistory(Project p, string id, bool force)
    {
        var dir = Path.Combine(Folder, "history", id);
        Directory.CreateDirectory(dir);
        var files = new DirectoryInfo(dir).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc).ToList();
        if (!force && files.Count > 0 && (DateTime.UtcNow - files[0].LastWriteTimeUtc).TotalSeconds < 60) return;
        File.WriteAllText(Path.Combine(dir, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json"), p.ToJson());
        foreach (var old in files.Skip(39)) { try { old.Delete(); } catch { } }
    }

    public void Remove(string id)
    {
        try { var f = Path.Combine(Folder, id + ".json"); if (File.Exists(f)) File.Delete(f); } catch { }
    }
}

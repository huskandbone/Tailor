// Tailor - writing into a mod, with a backup of the file first.
//
// Backups live in <root>/<mod folder>/<time>/ : the file as it was
// ("before.mdl") and a manifest.json saying where it goes back. The newest
// KeepPerFile backups of each file are kept, and always the oldest one (0.2.11: the file as it first was, which "Put
// everything back" and a full undo need). 0.2.11: the root can be a folder people pick (BackupFolder in the settings,
// "Tailor Backups" inside it); if it isn't there (an unplugged drive), nothing is changed - no file is ever written
// without its backup. A change to several files at once
// (giving a mod's toggles their own names) is one backup set: before_0.bin,
// before_1.bin ... listed in the manifest's Files, restored together.
// (0.4.2: every write into a mod, and every putting back, is in BackupWrites.cs.)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Tailor.Core;

public sealed class BackupEntry
{
    public string Mod { get; set; } = "";        // mod folder name
    public string ModName { get; set; } = "";
    public string File { get; set; } = "";       // path inside the mod folder
    public DateTime Saved { get; set; }
    public string Note { get; set; } = "";
    public string ShaBefore { get; set; } = "";
    public string ShaAfter { get; set; } = "";
    public List<string> Files { get; set; } = new();       // a set: every file's path inside the mod folder
    public List<string> ShasBefore { get; set; } = new();
    public List<string> ShasAfter { get; set; } = new();
    public List<string> Created { get; set; } = new();     // 0.1.18: files of the set that weren't there before (restoring takes them out)
    public SavedYas? Settings { get; set; }               // 0.1.13: the YAS settings this save was made with
    /// <summary>0.4.1: one change to several mods at once: the same id on each mod's backup, and what it was ("" a change of its own).</summary>
    public string Batch { get; set; } = "";
    public string BatchName { get; set; } = "";
    public string Folder = "";                   // this backup's folder (not saved)
    public string BackupFile => Path.Combine(Folder, "before.mdl");
    [JsonIgnore] public bool IsSet => Files.Count > 0;
    public string SetFile(int i) => Path.Combine(Folder, $"before_{i}.bin");

    // 0.4.2: one file or a set, asked the same way: the files, and what each was before and after ("" = not there)
    [JsonIgnore] public IReadOnlyList<string> Paths => IsSet ? Files : new[] { File };
    public string Copy(int i) => IsSet ? SetFile(i) : BackupFile;
    public string Before(int i) => !IsSet ? ShaBefore : Created.Contains(Files[i]) ? "" : i < ShasBefore.Count ? ShasBefore[i] : "?";
    public string After(int i) => !IsSet ? ShaAfter : i < ShasAfter.Count ? ShasAfter[i] : "?";
    /// <summary>What a file was before this change (null: it wasn't there).</summary>
    public byte[]? ReadBefore(int i)
    {
        if (Before(i).Length == 0) return null;
        var b = System.IO.File.ReadAllBytes(Copy(i)); if (BackupStore.Sha(b) != Before(i)) throw new IOException("This backup is damaged (its files don't match what was saved)."); return b;
    }
}

public sealed partial class BackupStore
{
    public string Root { get; private set; }
    public int KeepPerFile = 20;

    // 0.4.3: writing into mods and moving the backup folder never go on together. Whatever writes says so for as long as it takes (a whole batch at once).
    readonly object _gate = new(); int _working; bool _moving;
    /// <summary>The backups are being moved to another folder: saving waits for it.</summary>
    public bool Moving { get { lock (_gate) return _moving; } }

    /// <summary>Held (using) while mods are written or put back: the backup folder stays where it is. Refused while it's being moved.</summary>
    public IDisposable Working()
    {
        lock (_gate) { if (_moving) throw new IOException("Tailor is moving your backups right now - try again when it's done. Nothing was changed."); _working++; } return new AtWork(this);
    }
    /// <summary>The same for a row of writes that each say for themselves when they can't: null while the backups are being moved.</summary>
    public IDisposable? TryWorking() { try { return Working(); } catch (IOException) { return null; } }
    sealed class AtWork : IDisposable { BackupStore? _s; public AtWork(BackupStore s) { _s = s; } public void Dispose() { if (Interlocked.Exchange(ref _s, null) is { } s) lock (s._gate) s._working--; } }

    /// <summary>Begins a move of the backup folder; what it says is why it can't now ("": begun, EndMove ends it).</summary>
    public string StartMove()
    {
        lock (_gate) { if (_moving) return "Your backups are being moved already."; if (_working > 0) return "Tailor is changing your mods or putting them back right now, and needs the backups where they are. Move them when it's done."; _moving = true; return ""; }
    }
    public void EndMove() { lock (_gate) _moving = false; }

    public const string FolderName = "Tailor Backups";

    public BackupStore(string root) { Root = root; try { Directory.CreateDirectory(root); } catch { } }

    /// <summary>Backups go here from now on (after a move).</summary>
    public void Use(string root) { Root = root; ForgetMarks(); try { Directory.CreateDirectory(root); } catch { } }

    /// <summary>The backup folder must be there before anything is changed.</summary>
    void EnsureRoot()
    {
        try { Directory.CreateDirectory(Root); } catch { }
        if (!Directory.Exists(Root))
            throw new IOException($"Your backup folder ({Root}) isn't there (an unplugged drive?), so nothing was changed. " +
                                  "Plug it in, or pick another folder on the Backups tab.");
    }

    /// <summary>The folder Tailor keeps backups in, inside the one picked.</summary>
    public static string RootFor(string picked) => Path.Combine(picked, FolderName);

    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

    /// <summary>0.2.96: where a path a mod's own files give (its option files, a material's name) leads, or null when that isn't a file
    /// inside the folder: "..\Other\x.mdl", a path with a drive.</summary>
    public static string? Inside(string root, string rel)
    {
        try
        {
            if (Path.IsPathRooted(rel) && !Path.IsPathFullyQualified(rel)) return null;      // "C:x.mdl", "\x.mdl": wherever that drive stands
            string all = Full(root), full = Path.GetFullPath(rel.Replace('/', Path.DirectorySeparatorChar), all);
            return full.Length > all.Length && full.StartsWith(all, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch { return null; }
    }

    /// <summary>The same for a file about to be written: refused when it isn't inside the mod's folder.</summary>
    public static string Within(string root, string rel) =>
        Inside(root, rel) ?? throw new IOException($"This mod points at a file outside its own folder ({rel}). Tailor only writes inside it, so nothing was changed.");

    /// <summary>0.4.3: the same for a file of a mod that's there already: refused too when a link on the way (a folder or the file) leads out of the mod.
    /// Written there, it would change something else.</summary>
    public static string Writable(string root, string rel)
    {
        string full = Within(root, rel), at = Path.GetFullPath(root).TrimEnd('\\', '/'), home = "";
        foreach (var part in full[Full(root).Length..].Split(Path.DirectorySeparatorChar))
        {
            at = Path.Combine(at, part); FileSystemInfo x = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at); if (x.Exists && (x.Attributes & FileAttributes.ReparsePoint) == 0 || x.LinkTarget == null) { if (!x.Exists) break; continue; }
            if (home.Length == 0) home = Full(ModTree.Real(root) ?? root); if (ModTree.Real(at) is { } to && Full(to).StartsWith(home, StringComparison.OrdinalIgnoreCase)) continue;
            throw new IOException($"{rel} is behind a link that leads out of this mod, so writing it would change something else. Nothing was changed.");
        }
        return full;
    }

    /// <summary>Why a picked folder can't hold backups (null: it can). forbidden: folders it mustn't be in, with why.</summary>
    public static string? FolderProblem(string picked, IEnumerable<(string path, string why)> forbidden)
    {
        if (string.IsNullOrWhiteSpace(picked) || !Path.IsPathFullyQualified(picked)) return "Pick a whole folder path, starting with its drive (like F:\\Backups).";
        string full;
        try { full = Full(picked); } catch { return "That isn't a folder path Windows accepts."; }
        foreach (var (path, why) in forbidden)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string f;
            try { f = Full(path); } catch { continue; }
            if (full.StartsWith(f, StringComparison.OrdinalIgnoreCase)) return why;
        }
        return null;
    }

    /// <summary>Whether Tailor can write in that folder (it tries a small file and takes it away).</summary>
    public static bool CanWrite(string root, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(root);
            string probe = Path.Combine(root, ".tailor-write-check");
            System.IO.File.WriteAllText(probe, "ok");
            System.IO.File.Delete(probe);
            return true;
        }
        catch (Exception e) { error = e.Message; return false; }
    }

    public sealed record MoveResult(int Copied, int AlreadyThere, List<string> Failed, bool OldRemoved);

    /// <summary>Copies every backup file to the new root and checks each copy matches; only when all do are the old
    /// copies taken away. On any failure both stay and nothing is removed.</summary>
    public static MoveResult MoveAll(string from, string to)
    {
        var failed = new List<string>();
        int copied = 0, already = 0;
        if (!Directory.Exists(from) || string.Equals(Full(from), Full(to), StringComparison.OrdinalIgnoreCase))
            return new MoveResult(0, 0, failed, false);
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList();
        foreach (var src in files)
        {
            string rel = Path.GetRelativePath(from, src), dst = Path.Combine(to, rel);
            try
            {
                var bytes = System.IO.File.ReadAllBytes(src);
                string want = Sha(bytes);
                if (System.IO.File.Exists(dst))
                {
                    if (Sha(System.IO.File.ReadAllBytes(dst)) == want) { already++; continue; }
                    failed.Add(rel + " (a different file is already there)"); continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                WriteFlushed(dst, bytes);      // (the old copies go after this)
                if (Sha(System.IO.File.ReadAllBytes(dst)) != want) { failed.Add(rel + " (the copy didn't match)"); continue; }
                copied++;
            }
            catch (Exception e) { failed.Add($"{rel} ({e.Message})"); }
        }
        if (failed.Count > 0) return new MoveResult(copied, already, failed, false);
        foreach (var src in files) { try { System.IO.File.Delete(src); } catch { } }
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
        try { if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from); } catch { }
        return new MoveResult(copied, already, failed, true);
    }

    public static string Sha(byte[] b) => Convert.ToHexString(SHA1.HashData(b));

    static string SafeName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s;
    }

    /// <summary>Writes a file and waits until it's on the disk itself (0.2.96: backups too, before the mod is touched).</summary>
    static void WriteFlushed(string file, byte[] bytes)
    {
        using var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(bytes);
        fs.Flush(true);
    }

    /// <summary>For the tests: called before each file is written into a mod (twice: before its copy is, and before that takes its place).</summary>
    public static Action<string>? OnWrite;

    public static void WriteAtomic(string target, byte[] bytes)
    {
        string tmp = target + ".tailor.tmp"; OnWrite?.Invoke(target);
        try
        {
            // 0.2.95: on the disk itself before it takes the old file's place - else a power cut just after could leave a mod file
            // with the right name and nothing in it
            WriteFlushed(tmp, bytes); OnWrite?.Invoke(tmp);
        }
        catch { try { System.IO.File.Delete(tmp); } catch { } throw; }   // e.g. a full disk: the mod file is untouched, no half file left
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (System.IO.File.Exists(target)) System.IO.File.Replace(tmp, target, null);
                else System.IO.File.Move(tmp, target);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                System.Threading.Thread.Sleep(100 * (attempt + 1));   // the game may be reading it
            }
            catch
            {
                // gave up: the mod file is still the old one, so the temp copy can go (only then - never lose the only copy)
                if (System.IO.File.Exists(target)) { try { System.IO.File.Delete(tmp); } catch { } }
                throw;
            }
        }
    }

    // 0.2.96: a new mod is made in <mods folder>/.tailor-new-<id>/mod and moved to its own name in one step once it's whole. Penumbra
    // takes a folder of the mods folder for a mod by the meta.json right inside it: this one never has any. Beside "mod" lies a
    // file with the folder's own name in it, held open while the mod is being made: it says Tailor made the folder, and is in use.
    const string MakingPrefix = ".tailor-new-", MakingMark = "made-by-tailor.txt", MakingMod = "mod";

    /// <summary>A folder in the mods folder where Tailor is making a mod (or was, when the game closed on it).</summary>
    public static bool IsMaking(string dir) => Path.GetFileName(dir).StartsWith(MakingPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Makes a new mod folder: <paramref name="fill"/> writes the mod into the folder it's given, which gets its own name
    /// only once everything is in it and on the disk. If anything goes wrong, the game closing on the way included, there's no
    /// half mod by that name. A folder that was there before is never touched. ct (0.3.2): heard until the very moment it gets its
    /// name; when this returns, the mod is there.</summary>
    public static void NewFolder(string root, Action<string> fill, System.Threading.CancellationToken ct = default)
    {
        if (Directory.Exists(root)) throw new IOException("There's a mod folder by that name already.");
        string mods = Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd('\\', '/'))!;
        ClearLeftovers(mods);
        string name = MakingPrefix + Guid.NewGuid().ToString("N"), making = Path.Combine(mods, name), mod = Path.Combine(making, MakingMod);
        Directory.CreateDirectory(making);
        try
        {
            using var mark = new FileStream(Path.Combine(making, MakingMark), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            mark.Write(System.Text.Encoding.UTF8.GetBytes(name));
            mark.Flush(true);
            Directory.CreateDirectory(mod);
            fill(mod);
            FlushAll(mod, ct);
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested(); BeforeName?.Invoke(attempt);
                ct.ThrowIfCancellationRequested();
                try { Directory.Move(mod, root); break; }
                catch (Exception e) when (attempt < 8 && !Directory.Exists(root) && e is IOException or UnauthorizedAccessException)
                {
                    ct.WaitHandle.WaitOne(100 * (attempt + 1));      // something may be reading the new files (a virus scan)
                }
            }
        }
        // 0.3.2: what Windows says names the folder the mod is being made in, which nobody but Tailor knows: the mod's own path instead
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && e.Message.Contains(name, StringComparison.OrdinalIgnoreCase))
        { throw new IOException(e.Message.Replace(mod + Path.DirectorySeparatorChar, "", StringComparison.OrdinalIgnoreCase).Replace(mod, root, StringComparison.OrdinalIgnoreCase).Replace(making, root, StringComparison.OrdinalIgnoreCase), e) { HResult = e.HResult }; }
        finally { ClearMaking(making); }
    }

    /// <summary>For the tests: called before each try to give a new mod its name.</summary>
    public static Action<int>? BeforeName;

    /// <summary>Waits until every file in a folder is on the disk itself.</summary>
    static void FlushAll(string folder, System.Threading.CancellationToken ct = default)
    {
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            try { using var fs = new FileStream(f, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); fs.Flush(true); }
            catch (UnauthorizedAccessException) { }                                 // a read-only file, copied from the mod it was made from
            catch (IOException e) when ((e.HResult & 0xFFFF) == 32) { }             // being read by something else
        }
    }

    /// <summary>Takes away what a crash left of a mod being made. Only a folder Tailor can tell it made itself: its name, the file with
    /// that same name in it, nothing else beside "mod", and nobody making it now (they'd hold that file open).</summary>
    static void ClearLeftovers(string mods)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(mods, MakingPrefix + "*").ToList()) if (LeftByTailor(dir)) ClearMaking(dir);
        }
        catch { }
    }

    static bool LeftByTailor(string dir)
    {
        try
        {
            foreach (var x in new DirectoryInfo(dir).EnumerateFileSystemInfos().Append(new DirectoryInfo(dir)))
                if ((x.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            if (Directory.EnumerateFileSystemEntries(dir).Any(x => Path.GetFileName(x) is not (MakingMark or MakingMod))) return false;
            using var mark = new StreamReader(new FileStream(Path.Combine(dir, MakingMark), FileMode.Open, FileAccess.Read, FileShare.None));
            return mark.ReadToEnd() == Path.GetFileName(dir);
        }
        catch { return false; }
    }

    /// <summary>The marking file goes last, so what couldn't be taken away can still be told by it next time.</summary>
    static void ClearMaking(string making)
    {
        try
        {
            string mod = Path.Combine(making, MakingMod);
            if (Directory.Exists(mod))
            {
                // (Windows won't delete a read-only file, and copies keep that)
                foreach (var f in new DirectoryInfo(mod).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    if (f.IsReadOnly) f.IsReadOnly = false;
                Directory.Delete(mod, true);
            }
            System.IO.File.Delete(Path.Combine(making, MakingMark));
            Directory.Delete(making);
        }
        catch { }
    }

    static void DropFolder(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
    }

    public List<BackupEntry> List(string? modDir = null, string? relPath = null)
    {
        var res = new List<BackupEntry>();
        if (!Directory.Exists(Root)) return res;
        string from = modDir == null ? Root : Path.Combine(Root, SafeName(modDir)); if (!Directory.Exists(from)) return res;      // 0.4.2: one mod's are all in its own folder
        foreach (var mf in Directory.EnumerateFiles(from, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var e = JsonSerializer.Deserialize<BackupEntry>(System.IO.File.ReadAllText(mf));
                if (e == null) continue;
                e.Folder = Path.GetDirectoryName(mf)!;
                if (e.Batch.Length == 0 && (e.IsSet ? Enumerable.Range(0, e.Files.Count).Any(i => !System.IO.File.Exists(e.SetFile(i))) : !System.IO.File.Exists(e.BackupFile))) continue;      // (one missing out of a batch is said)
                if (modDir != null && !string.Equals(e.Mod, modDir, StringComparison.OrdinalIgnoreCase)) continue;
                if (relPath != null && !(e.IsSet ? e.Files.Any(f => string.Equals(Norm(f), Norm(relPath), StringComparison.OrdinalIgnoreCase))
                                                 : string.Equals(Norm(e.File), Norm(relPath), StringComparison.OrdinalIgnoreCase))) continue;
                res.Add(e);
            }
            catch { }
        }
        return res.OrderByDescending(e => e.Saved.ToUniversalTime()).ToList();
    }

    static string Norm(string p) => p.Replace('\\', '/');

    void Prune(string modDir, string relPath)
    {
        // newest first; the oldest (the file as it first was) always stays
        var all = List(modDir, relPath).Where(x => !x.IsSet).ToList();
        foreach (var e in all.Take(Math.Max(0, all.Count - 1)).Skip(Math.Max(1, KeepPerFile - 1)))
        {
            try { Directory.Delete(e.Folder, true); } catch { }
        }
    }
}

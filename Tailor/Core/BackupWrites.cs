// Tailor 0.4.2, 0.4.3 - the one way files get into a mod, and back out of it.
//
// Every write is a backup first, with a mark beside it that says "being written" from before the first file until after the last one. A write that fails is
// taken back; if even that fails, it's said, and the backup and its mark stay. If the game closes on the way, the mark is still there at the next
// start: then the mod is part old and part new, and Tailor says so and offers to put it back or to finish it (the new files lie beside the backup).
//
// Putting back is going back in time: what a file was before the change that's put back is what the EARLIEST change since then found there. So the changes
// made later that belong to it go back too, newest first; which ones is said before anything is written. A mod is never left with the models of one
// save and the options or metals of another. (0.4.3: RestoreBatch is the only way back, for one file as for many: it never takes a later change along
// that wasn't asked about.)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Tailor.Core;

/// <summary>A write failed and couldn't be taken back either: the mod is part old, part new. The message says how to put it right.</summary>
public sealed class HalfWrittenException : IOException
{
    public readonly BackupEntry Entry;
    public HalfWrittenException(BackupEntry e, string message, Exception? inner = null) : base(message, inner) { Entry = e; }
}

public sealed partial class BackupStore
{
    const string WritingMark = "being-written.txt"; const string Undoing = "before restoring", UndoingBatch = "before putting back: ";
    /// <summary>A change to several mods at once: they're backed up together, and can be put back together.</summary>
    public sealed record Batch(string Id, string Name) { public static Batch New(string name) => new(DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8], name); }

    /// <summary>One change to a mod, backed up and with its new files ready; the mod isn't touched yet.</summary>
    public sealed class Waiting
    {
        public BackupEntry Entry = new(); public string ModRoot = "";
        /// <summary>The one new file of a change that has only one: it can't be left half done, so it isn't laid ready.</summary>
        internal byte[]? Only;
        /// <summary>Held open for as long as the new files lie ready for this change (the file goes by itself, also when the game closes).</summary>
        internal FileStream? Hold; internal void LetGo() { Hold?.Dispose(); Hold = null; }
    }
    const string ReadyMark = "ready.txt";
    /// <summary>Somebody has this file open for themselves right now.</summary>
    static bool InUse(string file) { try { using var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; } catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { return false; } catch (IOException) { return true; } }

    /// <summary>Lays the new files of a change ready beside its backup, and holds them until it's written or dropped. When that fails, the backup goes again.</summary>
    static void Lay(Waiting w, Func<int, byte[]?> files)
    {
        var e = w.Entry; if (e.Paths.Count == 1) { w.Only = files(0); return; }
        try { w.Hold = new FileStream(Path.Combine(e.Folder, ReadyMark), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); for (int i = 0; i < e.Paths.Count; i++) if (files(i) is { } b) WriteFlushed(NewFile(e, i), b); }
        catch { w.LetGo(); DropFolder(e.Folder); throw; }
    }
    static string NewFile(BackupEntry e, int i) => Path.Combine(e.Folder, $"after_{i}.new");
    static byte[] ReadNew(Waiting w, int i) { var b = w.Only ?? File.ReadAllBytes(NewFile(w.Entry, i)); return Sha(b) == w.Entry.After(i) ? b : throw new IOException("the new files were damaged before they were put in."); }
    static void ClearNew(BackupEntry e) { for (int i = 0; i < e.Paths.Count; i++) try { File.Delete(NewFile(e, i)); } catch { } }

    static byte[]? Now(string modRoot, string rel) { var f = Path.Combine(modRoot, rel); return File.Exists(f) ? File.ReadAllBytes(f) : null; }
    static string ShaNow(string modRoot, string rel) { var b = Now(modRoot, rel); return b == null ? "" : Sha(b); }

    // ------------------------------------------------------------------ writing
    /// <summary>Backs up the file (as it is on disk now) and writes the new bytes in its place. expectedSha: what the file should be now - if it changed on
    /// disk since it was opened, nothing is written.</summary>
    public BackupEntry SaveInto(string modRoot, string modDir, string modName, string relPath, byte[] newBytes, string expectedSha, string note, SavedYas? settings = null)
    {
        using var at = Working(); var current = File.ReadAllBytes(Writable(modRoot, relPath)); if (expectedSha.Length > 0 && Sha(current) != expectedSha) throw new IOException("The file changed on disk since you opened it - open it again first.");
        CheckWhole(modDir, modRoot);
        var w = new Waiting { ModRoot = modRoot, Only = newBytes, Entry = Backup(modDir, modName, relPath, current, Sha(newBytes), note, settings) }; Commit(w); Prune(modDir, relPath); return w.Entry;
    }

    /// <summary>Backs up several files of one mod together (one set), then writes the new bytes, all or none. expectedSha: what each file should be now - if
    /// any changed on disk since, nothing is written. remove (0.2.23): files to take out of the mod (backed up with the rest).</summary>
    public BackupEntry SaveSet(string modRoot, string modDir, string modName, IReadOnlyDictionary<string, byte[]> files, IReadOnlyDictionary<string, string> expectedSha, string note, IEnumerable<string>? remove = null, Batch? batch = null)
    {
        using var at = Working(); var all = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase); foreach (var (r, b) in files) all[r] = b; foreach (var r in remove ?? Enumerable.Empty<string>()) { Writable(modRoot, r); if (!all.ContainsKey(r) && File.Exists(Path.Combine(modRoot, r))) all[r] = null; }
        var w = Prepare(modRoot, modDir, modName, all, expectedSha, note, batch); Commit(w); return w.Entry;
    }

    /// <summary>Backs up one change to a mod and lays its new files ready (null: a file to take out). Nothing in the mod is changed.</summary>
    public Waiting Prepare(string modRoot, string modDir, string modName, IReadOnlyDictionary<string, byte[]?> files, IReadOnlyDictionary<string, string> expectedSha, string note, Batch? batch = null)
    {
        using var at = Working(); foreach (var rel in files.Keys) Writable(modRoot, rel); CheckWhole(modDir, modRoot); var rels = files.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(); var now = rels.Select(r => Now(modRoot, r)).ToList();
        for (int i = 0; i < rels.Count; i++) if (expectedSha.TryGetValue(rels[i], out var want) && want.Length > 0 && (now[i] == null || Sha(now[i]!) != want)) throw new IOException(now[i] == null ? $"{rels[i]} isn't there any more - look again first." : $"{rels[i]} changed on disk since it was looked at - look again first.");
        var w = new Waiting { ModRoot = modRoot, Entry = BackupSet(modDir, modName, rels, now, rels.Select(r => files[r] is { } b ? Sha(b) : "").ToList(), note, batch) };
        Lay(w, i => files[rels[i]]); return w;
    }

    /// <summary>Writes a change that lies ready: all its files or none. When it can't, the mod is as it was and the backup goes again; only a
    /// HalfWrittenException means otherwise.</summary>
    public void Commit(Waiting w)
    {
        var e = w.Entry; using var at = Working();
        try
        {
            for (int i = 0; i < e.Paths.Count; i++) { if (ShaNow(w.ModRoot, e.Paths[i]) != e.Before(i)) throw new IOException($"{e.Paths[i]} was changed by something else meanwhile."); if (e.After(i).Length > 0) ReadNew(w, i); }
            Write(e, w.ModRoot, i => e.After(i).Length > 0 ? ReadNew(w, i) : null, e.After);
        }
        catch (HalfWrittenException) { w.LetGo(); throw; }
        catch { Drop(w); throw; }
        ClearNew(e); w.LetGo();
    }

    /// <summary>Takes a change back that wasn't written: its backup isn't needed, when the mod is as it was.</summary>
    public void Drop(Waiting w) { w.LetGo(); ClearNew(w.Entry); DropIfUnchanged(w.Entry, w.ModRoot); }

    /// <summary>Brings the files of a backup to one state (<paramref name="to"/>, by <paramref name="sha"/>) under its mark. When that fails they go back to what
    /// they were before the change; when that fails too, the mark stays and it's said.</summary>
    void Write(BackupEntry e, string modRoot, Func<int, byte[]?> to, Func<int, string> sha)
    {
        foreach (var r in e.Paths) Writable(modRoot, r);
        string mark = Path.Combine(e.Folder, WritingMark); int at = 0; Exception? fault = null;
        using (var held = new FileStream(mark, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))      // held open: it's being written right now, by this game
        {
            if (held.Length == 0) { held.Write("Tailor is writing this change into the mod. If this file is still here, it was cut off."u8); held.Flush(true); }
            try { for (; at < e.Paths.Count; at++) if (ShaNow(modRoot, e.Paths[at]) != sha(at)) Put(Path.Combine(modRoot, e.Paths[at]), to(at)); }
            catch (Exception x) { fault = x; }
        }
        if (fault != null)
        {
            var stuck = new List<string>(); for (int i = 0; i < e.Paths.Count; i++) try { if (ShaNow(modRoot, e.Paths[i]) != e.Before(i)) Put(Path.Combine(modRoot, e.Paths[i]), e.ReadBefore(i)); ClearTemp(modRoot, e.Paths[i]); } catch { stuck.Add(e.Paths[i]); }
            if (stuck.Count > 0) { Remember(e); throw new HalfWrittenException(e, $"{fault.Message.TrimEnd('.')}. {Some(stuck)} couldn't be put back either, so {e.ModName} is part old and part new now. Its backup is safe: when the file is free again, press \"Put it back\" on the Backups tab.", fault); }
            foreach (var (r, i) in e.Paths.Select((r, i) => (r, i))) if (e.Before(i).Length == 0) DropEmpty(modRoot, r);
        }
        try { File.Delete(mark); } catch { }      // (still there: the next look finds the mod whole and takes it away)
        if (fault != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fault);
    }
    static string Some(IReadOnlyList<string> files) => string.Join(", ", files.Take(3).Select(Path.GetFileName)) + (files.Count > 3 ? $" and {files.Count - 3} more" : "");

    static void Put(string target, byte[]? bytes)
    {
        if (bytes == null) { OnWrite?.Invoke(target); if (File.Exists(target)) File.Delete(target); return; }
        var dir = Path.GetDirectoryName(target); if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir); WriteAtomic(target, bytes);
    }
    /// <summary>What a cut-off write left beside a file. Only once the file itself is as it should be (also: not there).</summary>
    static void ClearTemp(string modRoot, string rel) { string t = Path.Combine(modRoot, rel) + ".tailor.tmp"; if (File.Exists(t)) try { File.Delete(t); } catch { } }

    /// <summary>The folders a file was made with, when nothing is left in them.</summary>
    static void DropEmpty(string root, string rel)
    {
        try { for (var d = Path.GetDirectoryName(Path.Combine(root, rel)); d != null && Full(d).Length > Full(root).Length && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any(); d = Path.GetDirectoryName(d)) Directory.Delete(d); } catch { }
    }

    /// <summary>After a write that didn't happen: if the mod's files are exactly as they were, the backup made for it isn't needed. If they can't be read or
    /// differ, it stays - it may be the only good copy.</summary>
    static void DropIfUnchanged(BackupEntry e, string modRoot) { if (AsItWas(e, modRoot)) DropFolder(e.Folder); }
    /// <summary>Every file of a change is, read now, what it was before it.</summary>
    static bool AsItWas(BackupEntry e, string modRoot) { try { return Enumerable.Range(0, e.Paths.Count).All(i => ShaNow(modRoot, e.Paths[i]) == e.Before(i)); } catch { return false; } }

    // ------------------------------------------------------------------ the backups themselves
    static DateTime _last;
    /// <summary>A folder of its own for a new backup, and a time that's later than every other's (the order is what putting back goes by, also when the clock
    /// was set back).</summary>
    (string folder, DateTime when) NewEntry(string modDir)
    {
        EnsureRoot(); var now = DateTime.Now; foreach (var x in List(modDir).Take(1)) if (x.Saved.ToUniversalTime() >= now.ToUniversalTime()) now = x.Saved.ToUniversalTime().AddTicks(10).ToLocalTime(); lock (WritingMark) { if (now.ToUniversalTime() <= _last && _last - now.ToUniversalTime() < TimeSpan.FromMinutes(1)) now = _last.AddTicks(10).ToLocalTime(); _last = now.ToUniversalTime(); }
        string baseDir = Path.Combine(Root, SafeName(modDir)), folder = Path.Combine(baseDir, now.ToString("yyyyMMdd-HHmmss-fff")); int n = 1; while (Directory.Exists(folder)) folder = Path.Combine(baseDir, now.ToString("yyyyMMdd-HHmmss-fff") + "-" + n++); Directory.CreateDirectory(folder); return (folder, now);
    }

    BackupEntry BackupSet(string modDir, string modName, List<string> rels, List<byte[]?> current, List<string> shaAfter, string note, Batch? batch = null)
    {
        var (folder, now) = NewEntry(modDir);
        return Keep(new BackupEntry
        {
            Mod = modDir, ModName = modName, File = "", Saved = now, Note = note, Folder = folder, Batch = batch?.Id ?? "", BatchName = batch?.Name ?? "",
            Files = rels.ToList(), ShasBefore = current.Select(c => Sha(c ?? Array.Empty<byte>())).ToList(), ShasAfter = shaAfter.ToList(), Created = rels.Where((r, i) => current[i] == null).ToList(),
        }, i => current[i] ?? Array.Empty<byte>());
    }

    BackupEntry Backup(string modDir, string modName, string relPath, byte[] current, string shaAfter, string note, SavedYas? settings = null)
    {
        var (folder, now) = NewEntry(modDir);
        return Keep(new BackupEntry { Mod = modDir, ModName = modName, File = relPath, Saved = now, Note = note, ShaBefore = Sha(current), ShaAfter = shaAfter, Folder = folder, Settings = settings }, _ => current);
    }

    static BackupEntry Keep(BackupEntry e, Func<int, byte[]> was)
    {
        try { for (int i = 0; i < e.Paths.Count; i++) WriteFlushed(e.Copy(i), was(i)); WriteFlushed(Path.Combine(e.Folder, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(e, new JsonSerializerOptions { WriteIndented = true })); }
        catch { DropFolder(e.Folder); throw; }   // e.g. a full disk: no half backup left behind (the mod isn't touched yet)
        return e;
    }

    // ------------------------------------------------------------------ cut off half way
    /// <summary>A mod the game closed on (or a drive went away from) half way through a change: which files are new, which still old, and which neither.
    /// ModRoot: where it is now, also under another name (0.4.3). Missing: it's nowhere among the mods. Later: changes Tailor made to it since.</summary>
    public sealed record Half(BackupEntry Entry, string ModRoot, List<string> New, List<string> Old, List<string> Other, bool CanFinish)
    {
        public bool Missing { get; init; }
        public List<BackupEntry> Later { get; init; } = new();
        public string Dir => Path.GetFileName(ModRoot);
        public bool Moved => !Dir.Equals(Entry.Mod, StringComparison.OrdinalIgnoreCase);
        internal bool Mixed => Other.Count == 0 && New.Count > 0 && Old.Count > 0; internal bool Whole => Other.Count == 0 && !Mixed;
    }

    static string MarkOf(BackupEntry e) => Path.Combine(e.Folder, WritingMark);
    static bool Marked(BackupEntry e) => File.Exists(MarkOf(e));
    /// <summary>The mark is there and nobody is writing now.</summary>
    static bool CutOff(BackupEntry e) => Marked(e) && !InUse(MarkOf(e)) && Marked(e);

    // the marks there are, looked for once: a mod that was renamed isn't found by the name its backup has
    readonly object _marksGate = new(); HashSet<string>? _marks;
    void ForgetMarks() { lock (_marksGate) _marks = null; }
    void Remember(BackupEntry e) { lock (_marksGate) _marks?.Add(e.Folder); }
    List<string> Marks()
    {
        lock (_marksGate) { if (_marks == null) { if (!Directory.Exists(Root)) return new(); _marks = Directory.EnumerateFiles(Root, WritingMark, SearchOption.AllDirectories).Select(f => Path.GetDirectoryName(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase); } return _marks.ToList(); }
    }

    /// <summary>How the files of a change stand in one mod folder.</summary>
    Half Stand(BackupEntry e, string modRoot, IReadOnlyList<BackupEntry>? all = null)
    {
        var h = new Half(e, modRoot, new(), new(), new(), true); if (!h.Moved) h.Later.AddRange((all ?? List(e.Mod)).Where(x => x.Saved.ToUniversalTime() > e.Saved.ToUniversalTime())); bool can = true; var later = h.Later.SelectMany(x => x.Paths).Select(Norm).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < e.Paths.Count; i++)
        {
            string now; try { now = ShaNow(modRoot, e.Paths[i]); } catch { now = "?"; } bool isNew = now == e.After(i), isOld = now == e.Before(i); (isNew && isOld ? null : later.Contains(Norm(e.Paths[i])) && !isOld || !isNew && !isOld ? h.Other : isNew ? h.New : h.Old)?.Add(e.Paths[i]);
            if (isNew || e.After(i).Length == 0) continue; try { can &= Sha(File.ReadAllBytes(NewFile(e, i))) == e.After(i); } catch { can = false; }
        }
        return h with { CanFinish = can && h.Other.Count == 0 };
    }

    /// <summary>Whether a mod folder holds exactly the files this change left half done: every one of them is the old or the new one, and there are both. The
    /// likeliest to differ comes first, so the wrong mod is told by one look.</summary>
    static bool Holds(BackupEntry e, string modRoot)
    {
        bool isNew = false, isOld = false, real = false;
        foreach (int i in Enumerable.Range(0, e.Paths.Count).OrderBy(i => (e.Before(i).Length > 0 ? 0 : 2) + (e.Paths[i].EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? 1 : 0)))
        {
            string now; try { now = ShaNow(modRoot, e.Paths[i]); } catch { return false; } bool n = now == e.After(i), o = now == e.Before(i); if (!n && !o) return false; if (n != o) { isNew |= n; isOld |= o; } real |= now.Length > 0 && e.Before(i).Length > 0;
        }
        return isNew && isOld && real;
    }
    /// <summary>The folder a half done mod has now, when it was renamed: known by its files.</summary>
    string? Elsewhere(BackupEntry e, string modRoot)
    {
        if (e.Paths.Count == 1) return null; try { return Directory.EnumerateDirectories(Path.GetDirectoryName(Path.GetFullPath(modRoot).TrimEnd('\\', '/'))!).FirstOrDefault(d => !SameFolder(d, modRoot) && !IsMaking(d) && Holds(e, d) && !List(Path.GetFileName(d)).Any(Marked)); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return null; }
    }
    static bool SameFolder(string a, string b) => Full(a).Equals(Full(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>How a marked change stands: null when the mod turns out whole (the mark, and what lay ready, is cleared away).</summary>
    Half? Look(BackupEntry e, string modRoot, IReadOnlyList<BackupEntry>? all = null)
    {
        if (!CutOff(e)) return null; var h = Directory.Exists(modRoot) ? Stand(e, modRoot, all) : null; if (h is { Mixed: true }) return h;
        if (Elsewhere(e, modRoot) is { } there) return Stand(e, there); if (h is { Whole: false }) return h;
        if (h == null && e.Paths.Count > 1) return new Half(e, modRoot, new(), new(), new(), false) { Missing = true };
        Clear(e, h == null ? null : modRoot, h is { New.Count: 0 }); try { File.Delete(MarkOf(e)); } catch { } return null;      // (one file is never half: wherever that mod went, it's whole)
    }

    /// <summary>Clears away what a change left lying, once its mod is whole; the backup as well when the mod is what it was.</summary>
    static void Clear(BackupEntry e, string? modRoot, bool asBefore)
    {
        ClearNew(e); if (modRoot == null) return; foreach (var r in e.Paths) ClearTemp(modRoot, r); if (!asBefore) return; foreach (var r in e.Created) DropEmpty(modRoot, r); DropIfUnchanged(e, modRoot);
    }

    /// <summary>At the start: the mods that were cut off half way. Changes that were ready but never begun are cleared away with their backups; so is what's left
    /// of the ones that did get done. What something running holds is left alone, however old it is (0.4.3).</summary>
    public List<Half> CutOffHalfWay(string modsRoot)
    {
        var res = new List<Half>(); if (modsRoot.Length == 0 || !Directory.Exists(modsRoot) || !Directory.Exists(Root)) return res; using var at = TryWorking(); if (at == null) return res;
        try
        {
            ForgetMarks();
            foreach (var dir in Marks().Concat(Directory.EnumerateFiles(Root, "after_*.new", SearchOption.AllDirectories).Select(f => Path.GetDirectoryName(f)!)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (ReadEntry(dir) is not { } e || Inside(modsRoot, e.Mod) is not { } root) continue; if (Marked(e)) { if (Look(e, root) is { } h) res.Add(h); continue; }
                if (!InUse(Path.Combine(dir, ReadyMark))) { ClearNew(e); if (Directory.Exists(root)) DropIfUnchanged(e, root); }
            }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return res.OrderBy(h => h.Entry.Saved).ToList();
    }
    static BackupEntry? ReadEntry(string folder) { try { var e = JsonSerializer.Deserialize<BackupEntry>(File.ReadAllText(Path.Combine(folder, "manifest.json"))); if (e != null) e.Folder = folder; return e; } catch { return null; } }

    /// <summary>Nothing new is written into a mod that was left half done, whatever it's called now: first that one is put right. (but: the ones that are being put
    /// back.)</summary>
    void CheckWhole(string modDir, string modRoot, IReadOnlyCollection<BackupEntry>? but = null)
    {
        bool Asked(BackupEntry e) => but?.Any(b => SameFolder(b.Folder, e.Folder)) == true;
        var all = List(modDir); foreach (var e in all) if (Marked(e) && !Asked(e) && Look(e, modRoot, all) is { Missing: false, Moved: false }) throw Half(e);
        foreach (var f in Marks()) if (ReadEntry(f) is { } e && !e.Mod.Equals(modDir, StringComparison.OrdinalIgnoreCase) && CutOff(e) && Holds(e, modRoot)) throw Half(e);
        static IOException Half(BackupEntry e) => new($"{e.ModName} was cut off half way through a change on {e.Saved:g}: part of it is old, part new. On the Backups tab, put it back or finish it first. Nothing was changed now.");
    }

    /// <summary>Puts a mod that was cut off right: back to what it was, or on to what it was to be. When that fails, what it says is how the mod stands then.</summary>
    public void Settle(Half h, bool finish)
    {
        using var at = Working(); var e = h.Entry; EnsureRoot(); h = Look(e, h.ModRoot) ?? h; if (!Marked(e)) return; string root = h.ModRoot, failed = "";
        if (h.Missing) throw new IOException($"{e.ModName} isn't among your mods any more.");
        if (finish && !h.CanFinish) throw new IOException(h.Other.Count > 0 ? $"{Some(h.Other)} changed since, so it can't be finished. Put it back instead." : "Its new files aren't all there any more, so it can't be finished. Put it back instead.");
        if (!finish && h.Other.Count > 0)      // something else changed it since: what's there now is kept too
        {
            var p = PlanBack(new[] { e }, root); if (p.Later.Count > 0) throw new IOException($"changed again since by Tailor, and that would go back too: {Names(p.Later)}. Put it back from the list, which asks first."); Apply(p, null); return;
        }
        var w = new Waiting { Entry = e, ModRoot = root };
        try { if (finish) Write(e, root, i => e.After(i).Length > 0 ? ReadNew(w, i) : null, e.After); else Write(e, root, e.ReadBefore, e.Before); }
        catch (Exception x) when (x is not HalfWrittenException) { failed = x.Message.TrimEnd('.'); if (Marked(e) || !AsItWas(e, root)) throw new IOException($"{failed}. {e.ModName} is still part old and part new. Its backup is safe: try again.", x); }
        Clear(e, root, !finish || failed.Length > 0); if (finish && failed.Length > 0) throw new IOException($"{failed}. It couldn't be finished, so it was put back: {e.ModName} is whole, and as it was before the change.");
    }

    /// <summary>Stops looking for a half done mod that isn't among the mods any more. Its backup stays.</summary>
    public void Forget(Half h) { using var at = Working(); if (h.Missing && CutOff(h.Entry)) { File.Delete(MarkOf(h.Entry)); ClearNew(h.Entry); } }

    // ------------------------------------------------------------------ putting back
    /// <summary>How a mod stands to the changes that are to be put back. Later: Tailor changed it again since, and that has to go back too. Linked: a
    /// file of it is behind a link that leads out of the mod.</summary>
    public enum Standing { AsChanged, AsBefore, Later, Changed, Gone, Damaged, Linked }

    /// <summary>What putting some changes of one mod back comes to: every file and what it goes back to, the later changes that go with them, and the files something
    /// else changed since.</summary>
    public sealed class BackPlan
    {
        public string Mod = "", ModName = "", ModRoot = ""; public Standing How; public readonly List<BackupEntry> Of = new(), Included = new(), Later = new(); public readonly List<string> Changed = new();
        internal readonly List<(string rel, BackupEntry from, int i)> Files = new();
        public IReadOnlyList<string> Paths => Files.Select(f => f.rel).ToList();
    }

    static bool IsPicture(string rel) => rel.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".atex", StringComparison.OrdinalIgnoreCase);
    /// <summary>A change that set up options or brought files in: the ones after it may be built on it, whatever files they are in.</summary>
    static bool Lays(BackupEntry e) => e.IsSet && (e.Created.Count > 0 || e.Files.Any(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Works out what putting changes of one mod back comes to. Nothing is written. (Reads every file it's about: not on the game's frame.)</summary>
    public BackPlan PlanBack(IReadOnlyList<BackupEntry> of, string modRoot)
    {
        var p = new BackPlan { Mod = of[0].Mod, ModName = of[0].ModName, ModRoot = modRoot }; p.Of.AddRange(of.OrderBy(e => e.Saved.ToUniversalTime())); if (!Directory.Exists(modRoot)) { p.How = Standing.Gone; return p; }
        var mine = of.Select(e => Path.GetFullPath(e.Folder)).ToHashSet(StringComparer.OrdinalIgnoreCase); var first = p.Of[0].Saved.ToUniversalTime(); var hit = new HashSet<string>(StringComparer.OrdinalIgnoreCase); bool lays = false;
        foreach (var e in List(p.Mod).Where(e => !mine.Contains(Path.GetFullPath(e.Folder))).Concat(p.Of).Where(e => e.Saved.ToUniversalTime() >= first).OrderBy(e => e.Saved.ToUniversalTime()))
            if (mine.Contains(Path.GetFullPath(e.Folder)) || e.Paths.Any(r => hit.Contains(Norm(r)) || lays && !IsPicture(r))) { p.Included.Add(e); foreach (var r in e.Paths) hit.Add(Norm(r)); lays |= Lays(e); }
        // each file goes back to what the earliest of them found; what the last of them left is what should be there now
        var was = new Dictionary<string, (string rel, BackupEntry e, int i)>(StringComparer.OrdinalIgnoreCase); var left = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in p.Included) for (int i = 0; i < e.Paths.Count; i++) { string k = Norm(e.Paths[i]); was.TryAdd(k, (e.Paths[i], e, i)); left[k] = e.After(i); if (mine.Contains(Path.GetFullPath(e.Folder))) own[k] = e.After(i); }
        var now = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); foreach (var (k, f) in was) try { now[k] = ShaNow(modRoot, f.rel); } catch { now[k] = "?"; }
        // a file that wasn't there goes, unless an option that stays still gives it
        if (was.Any(x => x.Value.e.Before(x.Value.i).Length == 0 && now[x.Key].Length > 0)) { var used = Given(modRoot, was); foreach (var k in was.Keys.Where(k => was[k].e.Before(was[k].i).Length == 0 && used.Contains(k)).ToList()) was.Remove(k); }
        try { foreach (var (_, (rel, _, _)) in was) Writable(modRoot, rel); } catch (IOException) { p.How = Standing.Linked; return p; }
        try { foreach (var (_, (rel, e, i)) in was) { e.ReadBefore(i); p.Files.Add((rel, e, i)); } } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { p.How = Standing.Damaged; return p; }
        string To(string k) => was[k].e.Before(was[k].i); bool later = false;
        foreach (var k in was.Keys) { if (now[k] == To(k)) continue; if (now[k] != left[k] && !p.Included.Any(e => Marked(e) && e.Paths.Select((r, i) => (r, i)).Any(x => Norm(x.r).Equals(k, StringComparison.OrdinalIgnoreCase) && e.Before(x.i) == now[k]))) p.Changed.Add(was[k].rel); later |= !own.TryGetValue(k, out var o) || o != now[k]; }
        var since = p.Included.Where(e => !mine.Contains(Path.GetFullPath(e.Folder)) && !Undone(e, p.Included)).ToList(); p.Later.AddRange(since.Where(e => !e.Note.StartsWith(Undoing, StringComparison.Ordinal))); later |= p.Later.Count > 0; if (p.Later.Count == 0) p.Later.AddRange(since); p.Later.Reverse();
        p.How = was.Keys.All(k => now[k] == To(k)) ? Standing.AsBefore : p.Changed.Count > 0 ? Standing.Changed : later && p.Later.Count > 0 ? Standing.Later : Standing.AsChanged; return p;
    }

    /// <summary>Whether a later change brought every file of this one back to what it was.</summary>
    static bool Undone(BackupEntry e, List<BackupEntry> all)
    {
        var at = Enumerable.Range(0, e.Paths.Count).ToDictionary(i => Norm(e.Paths[i]), i => e.After(i), StringComparer.OrdinalIgnoreCase);
        foreach (var x in all.SkipWhile(x => x != e).Skip(1)) { for (int i = 0; i < x.Paths.Count; i++) if (at.ContainsKey(Norm(x.Paths[i]))) at[Norm(x.Paths[i])] = x.After(i); if (Enumerable.Range(0, e.Paths.Count).All(i => at[Norm(e.Paths[i])] == e.Before(i))) return true; }
        return false;
    }

    /// <summary>Every file the mod's option files will give once these are put back.</summary>
    static HashSet<string> Given(string modRoot, Dictionary<string, (string rel, BackupEntry e, int i)> back)
    {
        var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var texts = new List<byte[]>();
        foreach (var f in Directory.EnumerateFiles(modRoot, "*.json")) if (!back.ContainsKey(Norm(Path.GetRelativePath(modRoot, f)))) texts.Add(File.ReadAllBytes(f));
        foreach (var (k, (_, e, i)) in back) if (k.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && e.ReadBefore(i) is { } b) texts.Add(b);
        foreach (var t in texts)
            try { var r = new Utf8JsonReader(t.AsSpan(t.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); while (r.Read()) if (r.TokenType == JsonTokenType.String) res.Add(Norm(r.GetString()!)); }
            catch (JsonException) { foreach (var k in back.Keys) res.Add(k); }      // an option file that can't be read may give any of them
        return res;
    }

    /// <summary>Does what a plan says; what's there now is backed up first.</summary>
    void Apply(BackPlan p, Batch? undo)
    {
        if (p.How == Standing.Gone) throw new IOException("this mod isn't in your mods any more."); if (p.How == Standing.Damaged) throw new IOException("This backup is damaged (its files don't match what was saved)."); if (p.How == Standing.Linked) throw new IOException(BehindLink); if (p.Files.Count == 0) return;
        string note = Undoing + " " + p.Of[0].Saved.ToString("g"); var rels = p.Files.Select(f => f.rel).ToList(); var now = rels.Select(r => Now(p.ModRoot, r)).ToList();
        var before = undo == null && p.Files.Count == 1 && now[0] != null && p.Files[0].from.Before(p.Files[0].i).Length > 0 ? Backup(p.Mod, p.ModName, rels[0], now[0]!, p.Files[0].from.Before(p.Files[0].i), note)
            : BackupSet(p.Mod, p.ModName, rels, now, p.Files.Select(f => f.from.Before(f.i)).ToList(), note, undo); now.Clear();
        var w = new Waiting { Entry = before, ModRoot = p.ModRoot }; Lay(w, i => p.Files[i].from.ReadBefore(p.Files[i].i)); Commit(w);
        foreach (var f in p.Files) if (f.from.Before(f.i).Length == 0) DropEmpty(p.ModRoot, f.rel);
        foreach (var e in p.Included) if (Marked(e) && Elsewhere(e, p.ModRoot) == null) { try { File.Delete(MarkOf(e)); } catch { } ClearNew(e); foreach (var r in e.Paths) ClearTemp(p.ModRoot, r); }
        if (!before.IsSet) Prune(p.Mod, rels[0]);
    }

    public sealed record PutBackResult(List<BackPlan> Back, List<(BackupEntry entry, string why)> Left) { /// <summary>The ones that failed and couldn't be taken back either.</summary>
        public readonly List<BackupEntry> Half = new(); }

    /// <summary>Puts changes to several mods back, mod by mod, each whole or not at all, to the very bytes it had (PlanBack says what that comes to). A mod Tailor or something else changed since is
    /// left alone and said, unless it's in <paramref name="anyway"/>. What's there now is backed up first, as a batch of its own.</summary>
    /// <param name="asked">What was said before anyway was ticked: a later change that wasn't in it is asked about again, never taken along.</param>
    /// <param name="each">After each mod: Penumbra is told right then, so it can't write its old options over the new ones.</param>
    public PutBackResult RestoreBatch(IReadOnlyList<BackupEntry> entries, string modsRoot, IReadOnlySet<string>? anyway = null, CancellationToken ct = default, Action<int>? step = null, Action<BackPlan>? each = null, IReadOnlyList<BackPlan>? asked = null)
    {
        using var at = Working(); EnsureRoot(); var res = new PutBackResult(new(), new()); if (entries.Count == 0) return res; string name = entries[0].BatchName.Length > 0 ? entries[0].BatchName : entries[0].Note; while (name.StartsWith(UndoingBatch, StringComparison.Ordinal)) name = name[UndoingBatch.Length..]; var undo = entries.Count == 1 && entries[0].Batch.Length == 0 ? null : Batch.New(UndoingBatch + name); int n = 0;
        foreach (var g in entries.GroupBy(e => e.Mod, StringComparer.OrdinalIgnoreCase))
        {
            var of = g.ToList(); var first = of[0]; void Left(string why) => res.Left.Add((first, why)); step?.Invoke(n++); if (ct.IsCancellationRequested) { Left("stopped before it: still as it was changed."); continue; }
            string root = Inside(modsRoot, g.Key) ?? "";
            try
            {
                var half = new BackPlan { Mod = g.Key, ModName = of[0].ModName, ModRoot = root };      // cut off half way, and put right: that is putting it back
                if (root.Length > 0 && Directory.Exists(root)) { foreach (var e in of) if (Marked(e) && Look(e, root) is { } h) { if (h.Moved) throw new IOException($"it was cut off half way, and that mod's folder is called {h.Dir} now. Put it right at the top of the Backups tab"); if (h.Other.Count > 0) continue; Settle(h, false); half.Of.Add(e); half.Included.Add(e); half.Files.AddRange(e.Paths.Select((r, i) => (r, e, i))); } CheckWhole(g.Key, root, of); }
                if (half.Of.Count > 0) { of = of.Except(half.Of).ToList(); if (of.Count == 0) { res.Back.Add(half); each?.Invoke(half); continue; } }
                var p = root.Length == 0 ? new BackPlan { How = Standing.Gone } : PlanBack(of, root); bool ok = anyway?.Contains(g.Key) == true && (asked == null || asked.FirstOrDefault(a => a.Mod.Equals(g.Key, StringComparison.OrdinalIgnoreCase)) is { } said && p.Later.All(l => said.Later.Any(s => SameFolder(s.Folder, l.Folder))));
                string why = p.How switch
                {
                    Standing.Gone => "this mod isn't in your mods any more.", Standing.Damaged => "its backup is damaged.", Standing.Linked => BehindLink, Standing.AsBefore => AsBefore,
                    Standing.Changed when !ok => $"changed since: {Some(p.Changed)}.", Standing.Later when !ok => $"changed again since by Tailor, and that would go back too: {Names(p.Later)}.", _ => "",
                };
                if (why.Length > 0) { Left(why); continue; } Apply(p, undo); res.Back.Add(p); each?.Invoke(p);
            }
            catch (HalfWrittenException x) { Left(x.Message); res.Half.Add(x.Entry); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Left(x.Message.TrimEnd('.') + ". It's as it was before you pressed."); }
        }
        return res;
    }
    public const string BehindLink = "a file of it is behind a link that leads out of the mod, so putting it back would change something else.";
    public const string AsBefore = "it's as it was already.";

    /// <summary>One texture made smaller on the Size tab.</summary>
    public static bool IsSizeTab(BackupEntry e) => !e.IsSet && e.Note.EndsWith("Size tab", StringComparison.Ordinal);
    /// <summary>0.4.3: what "Put everything back" on the Size tab is about: every change it made to the textures that are still as it left them; how many are as
    /// they first were already, and the ones that changed since (left alone). Reads those textures: not on the game's frame.</summary>
    public (List<BackupEntry> back, int already, List<string> changed, List<string> failed) OfSizeTab(string modsRoot)
    {
        var back = new List<BackupEntry>(); int already = 0; var changed = new List<string>(); var failed = new List<string>();
        foreach (var g in List().Where(IsSizeTab).GroupBy(e => (e.Mod.ToLowerInvariant(), Norm(e.File).ToLowerInvariant())))
        {
            var of = g.OrderBy(e => e.Saved.ToUniversalTime()).ToList(); string name = Path.GetFileName(of[0].File);
            try { string now = ShaNow(Path.Combine(modsRoot, of[0].Mod), of[0].File); if (now == of[0].Before(0)) already++; else if (now != of[^1].After(0)) changed.Add(name); else back.AddRange(of); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { failed.Add(name); }
        }
        return (back, already, changed, failed);
    }
    /// <summary>Later changes by what they were and when.</summary>
    public static string Names(IReadOnlyList<BackupEntry> later) => string.Join(", ", later.Take(3).Select(e => $"{(e.BatchName.Length > 0 ? e.BatchName : e.Note)} ({e.Saved:g})")) + (later.Count > 3 ? $" and {later.Count - 3} more" : "");
}

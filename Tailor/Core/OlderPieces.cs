// Tailor - Husk & Bone
// 0.2.25: "Fix older pieces" - finds every model in the mods that an older Tailor left needing a repair, and repairs them all
// (each backed up first, the same repair one Save does): bone names Penumbra can't read past (0.2.1 and older: item swaps and
// Advanced Editing lose YAS), weights 4 to a point with bone numbers 8 (0.1.27 and older), and the missing 8-bone mark
// (0.2.12 and older: skin spikes) - that last one only on pieces Tailor saved, since other makers' files without it are fine.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Tailor.Core;

public sealed class OlderPieces
{
    public sealed record Found(string ModDir, string Rel, string Why, string Sha);

    public readonly List<Found> Pieces = new();
    public int Looked, Unreadable;
    public volatile int Done;
    public readonly List<string> Failed = new();

    static string Norm(string p) => p.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    /// <summary>What a piece needs (empty: nothing). tailorSaved: Tailor has saved this file before.</summary>
    public static string Needs(MdlFile m, bool tailorSaved)
    {
        var why = new List<string>();
        if (!m.NamesReadableByPenumbra) why.Add("bone names");
        if (m.AnyMixedWeights) why.Add("half-done 8 bones");
        else if (tailorSaved && m.AnyEightUnmarked) why.Add("8-bone mark");
        return string.Join(", ", why);
    }

    /// <summary>The repair (as GearEditor.Apply does first): null if it doesn't read back the same.</summary>
    public static byte[]? Repair(byte[] bytes)
    {
        var m = MdlFile.Read(bytes);
        if (m.AnyMixedWeights) m.WidenTo8(out _, onlyMixed: true);
        m.MarkEightBones();
        if (!m.NamesReadableByPenumbra) m.RepackNames();
        var res = m.Write();
        return MdlFile.Read(res).Write().AsSpan().SequenceEqual(res) ? res : null;
    }

    /// <summary>Looks at every model in the mods (background).</summary>
    public static OlderPieces Scan(string modsRoot, BackupStore backups, CancellationToken ct, Action<int>? progress = null)
    {
        var r = new OlderPieces();
        var saved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in backups.List())
        {
            if (e.IsSet) foreach (var f in e.Files) saved.Add(Norm(e.Mod + "/" + f));
            else saved.Add(Norm(e.Mod + "/" + e.File));
        }
        foreach (var dir in Directory.EnumerateDirectories(modsRoot))
        {
            if (BackupStore.IsMaking(dir)) continue;
            string modDir = Path.GetFileName(dir);
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.mdl", SearchOption.AllDirectories).ToList(); }
            catch { continue; }
            foreach (var path in files)
            {
                ct.ThrowIfCancellationRequested();
                string rel = Path.GetRelativePath(dir, path);
                r.Looked++;
                if (r.Looked % 50 == 0) progress?.Invoke(r.Looked);
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    var m = MdlFile.Read(bytes);
                    string why = Needs(m, saved.Contains(Norm(modDir + "/" + rel)));
                    if (why.Length > 0) r.Pieces.Add(new Found(modDir, rel, why, BackupStore.Sha(bytes)));
                }
                catch { r.Unreadable++; }
            }
        }
        return r;
    }

    /// <summary>Repairs every piece found (each backed up first; a file changed since the look is left alone).</summary>
    public void FixAll(string modsRoot, BackupStore backups, CancellationToken ct)
    {
        using var at = backups.TryWorking(); var all = BackupStore.Batch.New("older pieces fixed");      // 0.4.1: put back in one go too
        foreach (var f in Pieces)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                string modRoot = Path.Combine(modsRoot, f.ModDir);
                var bytes = File.ReadAllBytes(Path.Combine(modRoot, f.Rel));
                if (BackupStore.Sha(bytes) != f.Sha) throw new IOException("it changed since the look");
                var fixedBytes = Repair(bytes) ?? throw new IOException("the repair didn't read back the same");
                backups.SaveSet(modRoot, f.ModDir, f.ModDir, new Dictionary<string, byte[]> { [f.Rel] = fixedBytes }, new Dictionary<string, string> { [f.Rel] = f.Sha }, "older piece fixed (" + f.Why + ")", batch: all);
            }
            catch (Exception e) { lock (Failed) Failed.Add($"{f.ModDir}/{f.Rel}: {e.Message}"); }
            Done++;
        }
    }
}

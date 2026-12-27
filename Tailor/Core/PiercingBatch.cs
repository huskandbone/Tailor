// Tailor 0.4.1 - old piercings for new on several outfits in one go. Every outfit is worked out and backed up first, all as one batch, and its new
// files lie ready beside the backup; only then the first mod is written. Each mod gets all its files or none: whatever fails on the way (a full drive,
// Stop, a file something else changed), an outfit is the old one or the new one, and the list says which. Two things can cut a mod off half way: the
// game closing while its files are being written, and a write that fails and can't be taken back. Both leave their mark with the backup (0.4.2): the
// list says so, or the next start does, and the Backups tab puts it back or finishes it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Tailor.Core;

public static class PiercingBatch
{
    public sealed class Outcome
    {
        public int Changed, Failed, Left, Half; public bool Stopped; public string Why = ""; public BackupStore.Batch? Batch;
        /// <summary>The mods that were written, with the ticks they got and the files that changed.</summary>
        public readonly List<(SwapOutfit outfit, PiercingSwap.Made made)> Done = new();
    }

    /// <summary>For the tests: called before each step ("make", "write") of each outfit.</summary>
    public static Action<string, SwapOutfit>? Before;

    /// <summary>Changes the ticked outfits.</summary>
    /// <param name="step">done, of how many, and what's happening.</param>
    /// <param name="each">After each mod, as soon as its files are written: Penumbra is told before the next one.</param>
    /// <param name="half">The same for a mod that was left part old and part new.</param>
    public static Outcome Run(PiercingSwap swap, BackupStore backups, string name, Func<string, bool>? given, IReadOnlyDictionary<string, IReadOnlyDictionary<string, List<string>>>? choices, CancellationToken ct, Action<int, int, string>? step = null, Action<SwapOutfit, PiercingSwap.Made>? each = null, Action<SwapOutfit, PiercingSwap.Made>? half = null)
    {
        using var at = backups.Working();
        var res = new Outcome(); var todo = swap.Outfits.Where(o => o.Use && o.CanUse && o.State != SwapState.Done).ToList(); if (todo.Count == 0) { res.Why = "Nothing is ticked."; return res; }
        long need = todo.Sum(o => o.Files.Sum(f => f.Bytes)) * 9 / 4 + (64L << 20), free = FreeAt(backups.Root); if (free >= 0 && free < need) { res.Why = $"The backups need about {AllSizes.Mb(need)}, and that drive has {AllSizes.Mb(free)} free. Nothing was changed."; return res; }
        var batch = res.Batch = BackupStore.Batch.New(name); var ready = new List<(SwapOutfit o, BackupStore.Waiting w, PiercingSwap.Made made)>(); int n = 0, all = todo.Count * 2;
        foreach (var o in todo) { o.State = SwapState.Ready; o.Said = ""; }
        bool Stop() => res.Stopped |= ct.IsCancellationRequested;
        foreach (var o in todo)
        {
            if (Stop()) break; o.State = SwapState.Working; step?.Invoke(n++, all, "Backing up " + o.ModName);
            try
            {
                Before?.Invoke("make", o); var made = swap.Make(o, given, choices, ct);
                var w = backups.Prepare(o.Root, o.ModDir, o.ModName, made.Files.ToDictionary(x => x.Key, x => (byte[]?)x.Value, StringComparer.OrdinalIgnoreCase), made.Expect, "old piercings for new", batch); foreach (var k in made.Files.Keys.ToList()) made.Files[k] = Array.Empty<byte>();      // (they lie on the drive now)
                ready.Add((o, w, made)); o.State = SwapState.Ready;
            }
            catch (OperationCanceledException) { o.State = SwapState.Ready; res.Stopped = true; }
            catch (Exception e) { o.State = SwapState.Failed; o.Said = Says(e) + " It stays as it was."; res.Failed++; }
        }
        // stopped before anything was written: as if it never ran
        if (res.Stopped) { foreach (var x in ready) backups.Drop(x.w); foreach (var o in todo) if (o.State != SwapState.Failed) { o.State = SwapState.Left; o.Said = "Stopped before it: as it was."; res.Left++; } step?.Invoke(all, all, ""); return res; }
        foreach (var (o, w, made) in ready)
        {
            if (Stop()) { backups.Drop(w); o.State = SwapState.Left; o.Said = "Stopped before it: as it was."; res.Left++; continue; }
            o.State = SwapState.Working; step?.Invoke(n++, all, "Changing " + o.ModName);
            try { Before?.Invoke("write", o); }
            catch (Exception e) { backups.Drop(w); o.State = SwapState.Failed; o.Said = Says(e) + " It stays as it was."; res.Failed++; continue; }
            try { backups.Commit(w); }
            catch (HalfWrittenException e) { o.State = SwapState.Failed; o.Said = e.Message; o.Use = false; res.Failed++; res.Half++; half?.Invoke(o, made); continue; }
            catch (Exception e) { o.State = SwapState.Failed; o.Said = Says(e) + " It stays as it was."; res.Failed++; continue; }
            o.State = SwapState.Done; o.Said = $"{made.Pieces} new {(made.Pieces == 1 ? "piece" : "pieces")} in {made.Models} {(made.Models == 1 ? "file" : "files")}."; o.Use = false; res.Changed++; res.Done.Add((o, made)); each?.Invoke(o, made);
        }
        step?.Invoke(all, all, ""); return res;
    }
    static string Says(Exception e) { var s = e.Message.TrimEnd('.') + "."; return char.ToUpperInvariant(s[0]) + s[1..]; }
    static long FreeAt(string path) { try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; } catch { return -1; } }
}

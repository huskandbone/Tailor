// Tailor 0.3.2 - a kept project put back on its piece. Between "chosen" and "the piece on screen is made with it" anything can end it: Stop, an
// error, another piece opened, a file that isn't in the mods any more, Tailor switched off. The rule here: whatever ends it, what's written to the
// project never holds less than the project did. Plain sums and lists (the window's side is in Session).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Tailor.Core;

/// <summary>A project's added section whose file isn't in the mods now: kept with what was done to it, for when it's back.</summary>
public sealed class AwayAdd { public ProjectAdd Add = new(); public EditSettings Edit = new(); }

public static class PutBack
{
    /// <summary>What a list of added sections became: a part's new number from its old one. The piece's own parts come first, then the
    /// sections in their order, then the ear covers. -1: gone.</summary>
    /// <param name="parts">0.4.0: how many parts each is (a stone and its metal: 2), one after the other.</param>
    public static Func<int, int> Numbers<T>(int own, IReadOnlyList<T> was, IReadOnlyList<T> now, Func<T, int> parts) where T : class => n =>
    {
        if (n < own) return n; int left = n - own;
        for (int i = 0; i < was.Count; i++)
        {
            int size = parts(was[i]); if (left >= size) { left -= size; continue; } int at = own;
            for (int j = 0; j < now.Count; at += parts(now[j]), j++) if (ReferenceEquals(now[j], was[i])) return at + left; return -1;
        }
        return own + now.Sum(parts) + left;
    };
    public static Func<int, int> Numbers<T>(int own, IReadOnlyList<T> was, IReadOnlyList<T> now) where T : class => Numbers(own, was, now, _ => 1);

    /// <summary>The sections that are parts now: all but the piece's own ones that are left out.</summary>
    public static bool IsPart(ProjectAdd a, ICollection<int> off) => !(a.Section >= 0 && off.Contains(a.Section));

    /// <summary>What was done to one part alone, as part 0.</summary>
    public static EditSettings Of(EditSettings e, int part)
    {
        var o = e.Clone(); o.Whole = new(); o.Yas = new(); o.Hair = new(); o.Strokes.RemoveAll(k => k.Part < 0 && k.Pieces == null); o.Renumber(n => n == part ? 0 : -1); return o;
    }
    /// <summary>...and back onto the part it is now.</summary>
    public static void Onto(EditSettings e, EditSettings one, int part)
    {
        var o = one.Clone(); o.Renumber(n => n == 0 ? part : -1); foreach (var (k, v) in o.Meshes) e.Meshes[k] = v; foreach (var (k, v) in o.HatHide) e.HatHide[k] = v; foreach (var (k, v) in o.Switches) e.Switches[k] = v;
        if (o.Strokes.Count > 0 && o.Strokes[0].Pieces is { } p) p.Instead = false;      // (its steps go on from its own, not from another part's)
        e.Strokes.AddRange(o.Strokes);
    }

    /// <summary>A project taken apart for putting back: the sections that can come (Later: what to do to one that was away until now, once it has
    /// its number), those that can't, and the edits with the numbers the parts will have.</summary>
    public static (List<(ProjectAdd add, EditSettings? later)> come, List<AwayAdd> away, EditSettings edit) Split(Project pr, int own, Func<ProjectAdd, bool> there)
    {
        var come = new List<(ProjectAdd, EditSettings?)>(); var away = new List<AwayAdd>(); var edit = (pr.Edit ?? new EditSettings { Slot = pr.Slot }).Clone(); var parts = pr.Adds.Where(a => IsPart(a, pr.MashOff)).ToList();
        foreach (var a in pr.Adds) if (there(a)) come.Add((a, null)); else { int i = parts.IndexOf(a); away.Add(new AwayAdd { Add = a, Edit = i >= 0 ? Of(edit, own + parts.Take(i).Sum(x => x.Parts)) : new() }); }
        foreach (var a in pr.Away ?? new()) if (there(a.Add)) come.Add((a.Add, a.Edit)); else away.Add(a);
        var now = come.Select(x => x.Item1).Where(a => IsPart(a, pr.MashOff)).ToList(); if (!parts.SequenceEqual(now)) edit.Renumber(Numbers(own, parts, now, x => x.Parts)); return (come, away, edit);
    }

    /// <summary>The project to write: its sections that are away, and those that are back but not on the piece yet, go along with what was done
    /// to them. (The covers' numbers come after the sections that are written as added.)</summary>
    public static Project Whole(Project p, int own, IReadOnlyList<(ProjectAdd add, EditSettings? later)> adds, IReadOnlyList<AwayAdd> away)
    {
        p.Adds = adds.Where(a => a.later == null).Select(a => a.add).ToList(); var rest = away.Concat(adds.Where(a => a.later != null).Select(a => new AwayAdd { Add = a.add, Edit = a.later! })).ToList(); p.Away = rest.Count > 0 ? rest : null;
        var was = adds.Select(a => a.add).Where(a => IsPart(a, p.MashOff)).ToList(); var now = p.Adds.Where(a => IsPart(a, p.MashOff)).ToList(); if (was.Count != now.Count) p.Edit.Renumber(Numbers(own, was, now, x => x.Parts)); return p;
    }
}

/// <summary>Where the putting back stands, and what that means for Stop and for saving.</summary>
public sealed class ProjectHold
{
    public enum Goes { Nowhere, Copies, Project }
    /// <summary>The project's choices are chosen, but the piece on screen isn't made with them (yet, or because it was stopped or failed).</summary>
    public bool Open { get; private set; }
    public void Begin() => Open = true;
    /// <summary>The piece on screen is made with its choices, all of them.</summary>
    public void Made() => Open = false;

    /// <summary>Stop: whether every choice stays as it is (nothing is made of the project yet, so there's nothing to go back to). Otherwise they go
    /// back to what the piece on screen was made with, and that's a change to keep.</summary>
    public bool StopKeeps => Open;
    public string Said(bool stopped, string why, bool hair) => (stopped ? "Stopped. " : $"Your work couldn't be put back{(why.Length > 0 ? $" ({why.TrimEnd('.')})" : "")}. ") + $"The {(hair ? "hair" : "piece")} shows as it was opened; everything you chose for it is kept.";

    /// <summary>Where the work as it is now may be written. While a project waits (for an answer, or for its files to be read) the work here
    /// isn't it: never over it, at most as one of its earlier copies when that's asked for.</summary>
    public static Goes Saves(bool waiting, bool pending, bool copy) => waiting || pending ? copy ? Goes.Copies : Goes.Nowhere : Goes.Project;
    /// <summary>After a save into a mod: whether the project is done with. Not when the piece that was saved didn't have all of it.</summary>
    public bool DoneBySaving(bool waiting, bool pending, int away) => !waiting && !pending && !Open && away == 0;
}

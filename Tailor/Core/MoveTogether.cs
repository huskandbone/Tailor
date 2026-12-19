// Tailor - 0.2.90: several parts moved, turned and sized as one, and Undo / Redo for moving, turning and sizing.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Tailor.Core;

/// <summary>Several parts as one: Edit holds what they've been moved, turned and sized together (round their shared middle) since they were
/// picked; Apply gives each part its own share of it, on top of what it had.</summary>
public sealed class MoveTogether
{
    public readonly int[] Parts;
    /// <summary>Their shared middle, where they were when picked.</summary>
    public readonly Vector3 Pivot;
    public readonly MeshEdit Edit = new();
    readonly Dictionary<int, Matrix4x4> _start = new();          // each part's own move, turn and size then
    readonly Dictionary<int, Vector3> _pivots = new();
    Dictionary<int, (Vector3 m, Vector3 r, Vector3 s)> _now = new();   // what they have now

    static (Vector3 m, Vector3 r, Vector3 s) Of(EditSettings e, int part) => e.Meshes.TryGetValue(part, out var x) ? (x.Move, x.Rotate, x.Scale) : (Vector3.Zero, Vector3.Zero, Vector3.One);

    public MoveTogether(EditSettings e, IEnumerable<int> parts, IReadOnlyDictionary<int, Vector3> pivots, Vector3 wholePivot)
    {
        Parts = parts.Distinct().OrderBy(x => x).ToArray();
        foreach (int k in Parts)
        {
            var v = Of(e, k); _now[k] = v; _pivots[k] = pivots.TryGetValue(k, out var p) ? p : wholePivot;
            _start[k] = GizmoMath.Compose(v.m, v.r, v.s, _pivots[k]); Pivot += _start[k].Translation / Parts.Length;
        }
    }

    /// <summary>Still these parts, and nothing else moved them since.</summary>
    public bool Fits(EditSettings e, IReadOnlyCollection<int> parts) => parts.Count == Parts.Length && Parts.All(parts.Contains) && Parts.All(k => Of(e, k).Equals(_now[k]));

    /// <summary>Gives every part its share of Edit.</summary>
    public void Apply(EditSettings e)
    {
        Edit.Scale = Vector3.Clamp(Edit.Scale, new Vector3(0.2f), new Vector3(5f));
        var by = Matrix4x4.CreateTranslation(-Pivot) * GizmoMath.Compose(Edit.Move, Edit.Rotate, Edit.Scale, Pivot);
        foreach (int k in Parts)
        {
            var (m, r, s) = GizmoMath.Decompose(_start[k] * by, _pivots[k]);
            s = Vector3.Clamp(s, new Vector3(0.2f), new Vector3(5f));
            if (!e.Meshes.TryGetValue(k, out var x)) e.Meshes[k] = x = new MeshEdit();
            x.Move = m; x.Rotate = r; x.Scale = s; _now[k] = (m, r, s);
        }
    }

    /// <summary>What a part's edit does to a point of the piece, as a matrix.</summary>
    public static Matrix4x4 PointMove(MeshEdit e, Vector3 pivot) => Matrix4x4.CreateTranslation(-pivot) * GizmoMath.Compose(e.Move, e.Rotate, e.Scale, pivot);

    /// <summary>Two parts moved the same way (together): neither drags the other along on top of it (Neighbours follow).</summary>
    public static bool SameMove(MeshEdit a, Vector3 pa, MeshEdit b, Vector3 pb)
    {
        var x = PointMove(a, pa); var y = PointMove(b, pb);
        foreach (var p in new[] { pa, pb, (pa + pb) / 2 + new Vector3(0.05f, 0, 0), (pa + pb) / 2 + new Vector3(0, 0.05f, 0) })
            if (Vector3.Distance(Vector3.Transform(p, x), Vector3.Transform(p, y)) > 0.0002f) return false;
        return true;
    }
}

/// <summary>Undo and Redo for moving, turning and sizing: one step per drag (gizmo or slider), of the whole piece and every part.</summary>
public sealed class MoveHistory
{
    sealed class Step : Dictionary<int, (Vector3 m, Vector3 r, Vector3 s)>      // -1 = the whole piece; parts as made aren't in it
    {
        public bool Same(Step o) => Count == o.Count && this.All(x => o.TryGetValue(x.Key, out var v) && v.Equals(x.Value));
    }
    readonly List<Step> _undo = new(), _redo = new();
    EditSettings? _for;
    bool _open;
    const int Most = 100;

    static Step Take(EditSettings e)
    {
        var s = new Step();
        foreach (var (k, x) in e.Meshes.Select(x => (x.Key, x.Value)).Append((-1, e.Whole))) if (x.Move != Vector3.Zero || x.Rotate != Vector3.Zero || x.Scale != Vector3.One) s[k] = (x.Move, x.Rotate, x.Scale);
        return s;
    }
    static void Put(EditSettings e, Step s)
    {
        foreach (int k in s.Keys) if (k >= 0 && !e.Meshes.ContainsKey(k)) e.Meshes[k] = new MeshEdit();
        foreach (var (k, x) in e.Meshes.Select(x => (x.Key, x.Value)).Append((-1, e.Whole))) (x.Move, x.Rotate, x.Scale) = s.TryGetValue(k, out var v) ? v : (Vector3.Zero, Vector3.Zero, Vector3.One);
    }
    void Mine(EditSettings e) { if (!ReferenceEquals(_for, e)) { Clear(); _for = e; } }

    public void Clear() { _undo.Clear(); _redo.Clear(); _open = false; }
    /// <summary>Call right before anything is moved: the first call of a drag keeps how it was.</summary>
    public void Before(EditSettings e)
    {
        Mine(e); if (_open) return;
        _open = true; _undo.Add(Take(e)); _redo.Clear(); if (_undo.Count > Most) _undo.RemoveAt(0);
    }
    /// <summary>The drag is over (the mouse is up): the next change is a step of its own.</summary>
    public void Done() => _open = false;
    public bool CanUndo(EditSettings e) { Mine(e); var now = Take(e); return _undo.Any(s => !s.Same(now)); }
    public bool CanRedo(EditSettings e) { Mine(e); return _redo.Count > 0; }
    public bool Undo(EditSettings e) => Go(e, _undo, _redo);
    public bool Redo(EditSettings e) => Go(e, _redo, _undo);
    bool Go(EditSettings e, List<Step> from, List<Step> to)
    {
        Mine(e); _open = false; var now = Take(e);
        while (from.Count > 0)
        {
            var s = from[^1]; from.RemoveAt(from.Count - 1); if (s.Same(now)) continue;      // a drag that went nowhere
            to.Add(now); Put(e, s); return true;
        }
        return false;
    }
    /// <summary>The parts have new numbers (a mashup's section came out): the steps go along.</summary>
    public void Renumber(Func<int, int> to)
    {
        foreach (var l in new[] { _undo, _redo }) for (int i = 0; i < l.Count; i++) { var s = new Step(); foreach (var (k, v) in l[i]) if (k < 0) s[k] = v; else if (to(k) is var n && n >= 0) s[n] = v; l[i] = s; }
    }
}

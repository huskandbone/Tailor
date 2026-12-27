// Tailor 0.3.1 - Pick pieces: what's picked on the open piece, and the steps made with it. Everything that takes time (finding the
// loose pieces, what touches what, the matches on the other side, boxes) is worked out off the game's frame, and only while the
// tool is in use and its picture or your character is being looked at.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Tailor.Core;

namespace Tailor;

public sealed class PieceTool : IPieces, IDisposable
{
    public const float SizeMin = 0.05f, SizeMax = 20f;
    readonly Plugin _p;
    public PieceTool(Plugin p) { _p = p; _pk.Skip = x => x.Skin || BodyView.LockedOf(_p.Session).Contains(x.Part); }

    /// <summary>What the numbers of the frame come from; made off the frame, never changed after.</summary>
    public sealed class Facts
    {
        public string Key = ""; public PieceMove Step = new(); public byte[] Marks = Array.Empty<byte>();      // per point: 1 picked, 2 its match
        public int[] Who = Array.Empty<int>(), Tris = Array.Empty<int>(); public List<int> Touching = new(); public int Twins, Triangles; public bool Joined; public string Bone = "j_kao"; public PieceField.Stand Now = new(); public int Version;
    }

    readonly PiecePicker _pk = new(); readonly CancellationTokenSource _gone = new();
    LoosePieces? _lp; byte[]? _lpOf; BrushSurface? _now; EditResult? _nowOf; string _file = ""; Facts? _facts;
    Task? _task; Action? _done; string _error = ""; object? _failedFor;
    Stroke? _closed; bool _again; int _undone;       // _closed: a run of steps that's ended (another pivot): the next is a new one
    PieceMove? _standOf; PieceField.Stand? _stand;
    // a drag of the gizmo
    Matrix4x4 _raw; PieceMove? _drag; int _dragIn;
    public bool Dragging => _drag != null;
    // a click, a box or a paint stroke on its way
    Task<(List<int> hit, bool shift, bool ctrl, int kind)>? _hit; Vector2 _clickAt; int _clickPick = -1; bool _painting;

    // ---- the panel
    public PieceChoices Set { get; } = new();
    public string Wait { get; private set; } = "";
    public string Says { get; private set; } = "";
    public int Pieces => _lp?.All.Count(x => !x.Skin) ?? 0;
    public int Picked => _pk.Picked.Count;
    public int Triangles => _facts?.Triangles ?? 0;
    public int Twins => _facts?.Twins ?? 0;
    public int Touching => _facts is { } f && f.Version == _pk.Version ? f.Touching.Count : 0;
    public bool Joined => _facts?.Joined == true;
    public bool CanUndo => _p.Session.Edit.Strokes.Count > 0;
    public bool CanRedo => BodyView.RedoCount(_p.Session) > 0;
    public int OnlyPart => _p.Main.SelectedPart;
    public Vector3 Move => Total().Move; public Vector3 Rotate => Total().Rotate; public Vector3 Scale => Total().Scale;
    public ImGuizmoOperation Op { get => _p.View.Op; set => _p.View.Op = value; }
    public void All() => _pk.All(OnlyPart);
    public void None() => _pk.None();
    public void Other() => _pk.Other(OnlyPart);
    public void AddTouching() { if (_facts is { } f && f.Version == _pk.Version) _pk.Add(f.Touching); }
    public void Undo() { _again = false; _p.View.UndoOne(_p.Session); }
    public void Redo() { _again = false; _p.View.RedoOne(_p.Session); }
    /// <summary>The step already made is made again with the new setting, once the matches are known.</summary>
    public void Again() { if (Cur() != null) { _again = true; } }
    public void PivotChanged() { if (Cur() is not null) _closed = _p.Session.Edit.Strokes[^1]; }

    // ---- what's going on
    public LoosePieces? Lp => _lp;
    public BrushSurface? Now => _now;
    public Facts? Has => _facts;
    public byte[]? Marks => _facts is { } f && f.Marks.Any0() ? f.Marks : null;
    public string MarkKey => _facts?.Key ?? "";
    public bool Fits(int points) => _lp != null && _lp.P.Length == points;
    public bool IsPicked(int piece) => _pk.Picked.Contains(piece);
    public string Name(int piece) { var x = _lp!.All[piece]; return $"part {x.Part + 1}, a loose piece of {x.Tris.Length:N0} triangle{(x.Tris.Length == 1 ? "" : "s")}"; }

    /// <summary>The last step, when it's one with what's picked now.</summary>
    PieceMove? Cur()
    {
        var st = _p.Session.Edit.Strokes; if (st.Count == 0 || st[^1] is not { Kind: StrokeKind.Pieces, Pieces: { } k } || ReferenceEquals(st[^1], _closed) || _lp == null || k.Picked != _pk.Picked.Count) return null;
        for (int i = 0; i < k.Picked; i++) { var x = _lp.All[_pk.Picked[i]]; if (x.Part != k.Part[i] || x.Seed != k.Seed[i]) return null; } return k;
    }
    static readonly PieceMove Zero = new();
    PieceMove Total() => _drag ?? Cur() ?? Zero;

    /// <summary>Each frame the tool is in use somewhere that can be seen: takes in what's done and starts what's needed next.</summary>
    public void Tick()
    {
        var s = _p.Session;
        if (s.Item == null || s.Original.Length == 0 || s.Shown == null) { Wait = "Open a piece first."; return; }
        if (s.Item.FullPath != _file) { _file = s.Item.FullPath; _pk.Pieces = new(); _pk.None(); _lp = null; _lpOf = null; _now = null; _nowOf = null; _facts = null; _closed = null; _again = false; _drag = null; Says = ""; }
        if (_task is { IsCompleted: true }) { _task = null; var d = _done; _done = null; d?.Invoke(); }
        if (_hit is { IsCompleted: true } h) { _hit = null; if (h.IsCompletedSuccessfully) Took(h.Result); }
        if (_undone != s.Edit.Strokes.Count) { _undone = s.Edit.Strokes.Count; if (_closed != null && !s.Edit.Strokes.Contains(_closed)) _closed = null; }
        var orig = s.Original; var shown = s.Shown;
        if (_task == null && !_gone.IsCancellationRequested)
        {
            if (!ReferenceEquals(_lpOf, orig)) { if (!ReferenceEquals(_failedFor, orig)) Do(orig, ct => { var r = LoosePieces.Read(MdlFile.Read(orig), null, ct); return () => { _lp = r; _lpOf = orig; _pk.Use(r); _facts = null; }; }); }
            else if (!ReferenceEquals(_nowOf, shown)) { if (!ReferenceEquals(_failedFor, shown)) Do(shown, ct => { var r = BrushSurface.Read(MdlFile.Read(shown.Bytes)); return () => { _now = r; _nowOf = shown; }; }); }
            else if (_now != null && _lp != null && _now.P.Length == _lp.P.Length && (_facts == null || _facts.Key != FactsKey())) MakeFacts();
        }
        Wait = _error.Length > 0 && _task == null && (!ReferenceEquals(_lpOf, orig) || _now == null) ? "Can't find the loose pieces here: " + _error
             : _lp == null || _now == null ? "Finding the loose pieces..."
             : _now.P.Length != _lp.P.Length ? "This piece shows with other points than its file has, so its loose pieces can't be told apart." : "";
        if (_again && _facts is { } f && f.Version == _pk.Version && f.Key == FactsKey() && !Dragging) { _again = false; if (Cur() is { } c) Commit(c.Move, c.Rotate, c.Scale); }
        if (Picked > 0 && s.Last?.Pieces is { } l && ReferenceEquals(l.step, Cur()))
            Says = l.did.Missing > 0 ? $"{l.did.Missing} of them {(l.did.Missing == 1 ? "isn't" : "aren't")} in this file any more." : l.did.Held > 0 ? $"{l.did.Held} of them can't move: every edge is on skin or a locked part." : "";
        else if (_hit == null && !_keepSays) Says = "";
    }
    bool _keepSays;

    string FactsKey() => $"{_pk.Version}|{Set.Mirror}|{Set.NearMm:0.000}|{(int)Set.Pivot}|{_nowOf?.GetHashCode()}|{string.Join(",", BodyView.LockedOf(_p.Session))}|{_lp?.GetHashCode()}";

    void Do(object of, Func<CancellationToken, Action> work)
    {
        var ct = _gone.Token; Action? next = null; string err = "";
        _task = Task.Run(() => { try { next = work(ct); } catch (OperationCanceledException) { } catch (Exception e) { err = e.Message; if (!ct.IsCancellationRequested) Plugin.Log.Warning(e, "Tailor: loose pieces"); } });
        _done = () => { _error = err; if (err.Length > 0) _failedFor = of; else if (ReferenceEquals(_failedFor, of)) _failedFor = null; next?.Invoke(); };
    }

    void MakeFacts()
    {
        var lp = _lp!; var now = _now!; string key = FactsKey(); int version = _pk.Version; bool mirror = Set.Mirror; float near = Set.NearMm / 1000f; var locked = BodyView.LockedOf(_p.Session).ToHashSet();
        var pk = new PiecePicker { Pieces = lp, Skip = x => x.Skin || locked.Contains(x.Part) }; pk.Picked.AddRange(_pk.Picked); var pivot = Set.Pivot;
        Do(key, ct =>
        {
            var f = new Facts { Key = key, Version = version, Marks = new byte[lp.P.Length], Who = new int[lp.P.Length] }; if (pk.Picked.Count == 0) return () => _facts = f;
            var twins = mirror ? pk.Twins() : new List<(int, int)>(); f.Twins = twins.Count; f.Step = pk.Step(twins); f.Step.Pivot = pivot; var named = pk.Picked.Concat(twins.Select(t => t.Item1)).Select(x => (LoosePieces.Piece?)lp.All[x]).ToArray();
            for (int i = 0; i < named.Length; i++) foreach (int v in named[i]!.Points) { f.Marks[v] = (byte)(i < pk.Picked.Count ? 1 : 2); f.Who[v] = i; }
            f.Triangles = pk.Picked.Sum(x => lp.All[x].Tris.Length); f.Tris = named.SelectMany(x => x!.Tris).ToArray(); f.Now = PieceField.StandOf(lp, f.Step, named, (pt, v) => now.P[lp.Index(pt, v)]); f.Bone = now.Anchor(named.Take(pk.Picked.Count).SelectMany(x => x!.Points));
            f.Joined = lp.Joined(pk.Picked); ct.ThrowIfCancellationRequested(); f.Touching = lp.Touching(pk.Picked, near, ct).Where(x => !pk.Skip(x)).Select(x => x.No).ToList(); return () => _facts = f;
        });
    }

    // ---- moving
    /// <summary>Where the pieces stood before the step that's being made (null: not known yet, for a moment).</summary>
    PieceField.Stand? Stand()
    {
        var s = _p.Session; var cur = Cur();
        if (cur == null) return _facts is { } f && f.Version == _pk.Version && ReferenceEquals(_nowOf, s.Shown) && s.Settled && f.Key == FactsKey() ? f.Now : null;
        if (ReferenceEquals(_standOf, cur)) return _stand;
        if (s.Last?.Pieces is { } l && ReferenceEquals(l.step, cur)) { _standOf = cur; return _stand = l.did.Before; }
        return null;
    }

    PieceMove? NewStep(Vector3 move, Vector3 rot, Vector3 scale)
    {
        if (_facts is not { } f || f.Version != _pk.Version || f.Step.Picked == 0) return null; var cur = Cur(); var k = f.Step.Copy();
        k.Move = move; k.Rotate = rot; k.Scale = Vector3.Clamp(scale, new(SizeMin), new(SizeMax)); k.Pivot = cur?.Pivot ?? Set.Pivot; k.Soft = Set.SoftMm / 1000f; k.Stay = Set.Stay; k.Instead = cur != null; return k;
    }

    public void Put(Vector3 move, Vector3 rotate, Vector3 scale) => Commit(move, rotate, scale);

    void Commit(Vector3 move, Vector3 rot, Vector3 scale)
    {
        var s = _p.Session; if (s.MergeBusy || NewStep(move, rot, scale) is not { } k) return; var cur = Cur(); var stand = Stand(); if (cur == null && k.Nothing) return;
        if (cur != null && cur.Key() == k.Key()) return;
        if (stand != null && (cur == null || cur.SamePieces(k))) { _stand = stand; _standOf = k; }
        _p.View.AddStroke(s, new Stroke { Kind = StrokeKind.Pieces, Pieces = k }); s.PreviewNow();
    }

    /// <summary>The gizmo of what's picked. frame: from the pieces' own space to where it's drawn; it goes in and out of the one matrix
    /// ImGuizmo is given. True while the mouse is on it.</summary>
    public bool Gizmo(ref Matrix4x4 view, ref Matrix4x4 proj, in Matrix4x4 toShown, int owner, bool mayStart = true)
    {
        if (_drag != null && _dragIn != owner) return false; var stand = Stand(); if (stand == null && _drag == null) return false; if (_drag == null && _p.Session.MergeBusy) return false;
        var t = Total(); var op = Op; var pivot = stand?.Pivot ?? _stand!.Pivot; if (_drag == null) _raw = GizmoMath.Compose(t.Move, t.Rotate, t.Scale, pivot); var shown = _raw * toShown;
        bool moved = ImGuizmo.Manipulate(ref view, ref proj, op, op == ImGuizmoOperation.Translate ? ImGuizmoMode.World : ImGuizmoMode.Local, ref shown); bool use = ImGuizmo.IsUsing();
        if (use && mayStart && _drag == null && ImGui.IsMouseDown(ImGuiMouseButton.Left) && NewStep(t.Move, t.Rotate, t.Scale) is { } k) { _drag = k; _dragIn = owner; _stand = stand; }
        if (_drag != null && moved && Matrix4x4.Invert(toShown, out var undo))
        {
            _raw = shown * undo; var (mv, rt, sc) = GizmoMath.Decompose(_raw, pivot);
            if (Fine(mv) && Fine(rt) && Fine(sc)) { var d = _drag.Copy(); if (op == ImGuizmoOperation.Translate) d.Move = Step(mv, Set.SnapMm / 1000f); else if (op == ImGuizmoOperation.Rotate) d.Rotate = Step(rt, Set.SnapDeg); else d.Scale = Vector3.Clamp(Step(sc, Set.SnapPct / 100f), new(SizeMin), new(SizeMax)); _drag = d; }
        }
        if (_drag != null && (!use || !ImGui.IsMouseDown(ImGuiMouseButton.Left))) { if (use) { ImGuizmo.Enable(false); ImGuizmo.Enable(true); } EndDrag(); }
        return ImGuizmo.IsOver() || _drag != null;
    }

    /// <summary>Let go: the step is made (or, when what it stood on is gone, dropped).</summary>
    public void EndDrag() { if (_drag is not { } d) return; _drag = null; Commit(d.Move, d.Rotate, d.Scale); }

    Vector3 Step(Vector3 v, float by) { if (Set.Snap == ImGui.GetIO().KeyCtrl || by <= 0) return v; return new(MathF.Round(v.X / by) * by, MathF.Round(v.Y / by) * by, MathF.Round(v.Z / by) * by); }
    static bool Fine(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>What takes the picked pieces from where the picture shows them to where the step has them (null: they're there).</summary>
    public Matrix4x4[]? Ahead()
    {
        var cur = Total(); if (ReferenceEquals(cur, Zero) || _facts is not { } f || f.Version != _pk.Version || _nowOf == null) return null; var stand = _drag != null ? _stand : Stand(); if (stand == null || cur.Part.Length != stand.Mid.Length || f.Step.Part.Length != cur.Part.Length) return null;
        var at = _nowOf.Pieces is { } l && l.step.SamePieces(cur) && InRun(l.step) ? l.step : null; if (at != null && at.Move == cur.Move && at.Rotate == cur.Rotate && at.Scale == cur.Scale) return null; if (at == null && cur.Nothing) return null;
        var to = PieceField.Turns(cur, stand); if (at == null) return to; var from = PieceField.Turns(at, stand); for (int i = 0; i < to.Length; i++) if (Matrix4x4.Invert(from[i], out var inv)) to[i] = inv * to[i]; return to;
    }

    bool InRun(PieceMove k)
    {
        var st = _p.Session.Edit.Strokes; for (int i = st.Count - 1; i >= 0 && st[i] is { Kind: StrokeKind.Pieces, Pieces: { } x }; i--) { if (ReferenceEquals(x, k)) return true; if (!x.Instead) break; } return false;
    }

    // ---- picking
    /// <summary>A click on a piece (the one that's lit up); the same spot again: the one behind it. screen, depth: every point as it's drawn.</summary>
    public void Click(int piece, Func<(Vector2[] screen, float[] depth)> points, Vector2 at, bool shift)
    {
        if (_p.Session.MergeBusy || _lp == null || _drag != null) return; bool same = (at - _clickAt).Length() < 5f && !shift && _clickPick >= 0 && _pk.Picked.Count == 1 && _pk.Picked[0] == _clickPick; _clickAt = at;
        if (!same) { _clickPick = piece; Told(piece); _pk.Click(piece, shift); return; }
        if (_hit != null) return; var lp = _lp; int last = _clickPick; var (sc, d) = points(); var skip = Skipper();
        _hit = Task.Run(() => { var u = lp.Under(sc, d, at, skip); int i = u.IndexOf(last); return (u.Count == 0 ? new List<int>() : new List<int> { u[(i + 1) % u.Count] }, false, false, 0); });
    }

    void Told(int piece) { _keepSays = false; if (_lp!.All[piece].Skin) { Says = "That's skin: it stays where it is."; _keepSays = true; } }

    public void Box(Func<(Vector2[] screen, float[] depth)> points, Vector2 a, Vector2 b, bool shift, bool ctrl)
    {
        if (_hit != null || _lp == null || _p.Session.MergeBusy) return; var lp = _lp; var (sc, d) = points(); var skip = Skipper(); bool through = Set.Through; var ct = _gone.Token; _hit = Task.Run(() => (lp.InBox(sc, d, a, b, through, skip, ct).ToList(), shift, ctrl, 1));
    }

    public void Paint(IEnumerable<int> pieces, bool start, bool off) { if (_p.Session.MergeBusy) return; if (start) _painting = true; if (!_painting) return; if (off) _pk.Take(pieces); else _pk.Add(pieces); }
    public void PaintEnd() => _painting = false;
    public bool Painting => _painting;

    Func<LoosePieces.Piece, bool> Skipper() { var l = BodyView.LockedOf(_p.Session).ToHashSet(); return x => l.Contains(x.Part); }

    void Took((List<int> hit, bool shift, bool ctrl, int kind) r)
    {
        if (_lp == null || r.hit.Any(x => x >= _lp.All.Count)) return;
        if (r.kind == 0) { if (r.hit.Count > 0) { _clickPick = r.hit[0]; _pk.Click(r.hit[0], false); } return; }
        if (r.ctrl) { _pk.Take(r.hit); return; } if (!r.shift) _pk.None(); _pk.Add(r.hit);
    }

    /// <summary>The tool's put away: a drag ends where it is.</summary>
    public void Stop() { EndDrag(); _painting = false; _clickPick = -1; }
    public void Dispose() { _drag = null; _gone.Cancel(); }
}

static class PieceToolBits { public static bool Any0(this byte[] a) => a.AsSpan().IndexOfAnyExcept((byte)0) >= 0; }

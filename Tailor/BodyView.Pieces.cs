// Tailor 0.3.1 - Pick pieces in the body view's picture: picking by click, box or paint, the gizmo of what's picked, and while it's
// dragged the pieces drawn where they will be (the picture itself is made again when it's let go).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface.Utility;
using Tailor.Core;

namespace Tailor;

public sealed partial class BodyView
{
    public readonly PieceTool Loose;
    Vector2? _boxFrom;
    static uint Lit(Vector4 c, float a) => ImGui.ColorConvertFloat4ToU32(Theme.A(c, a));

    public static int RedoCount(Session s) => RedoOf(s).Count;
    public void UndoOne(Session s) { UndoStroke(s); s.PreviewNow(); }
    public void RedoOne(Session s) { RedoStroke(s); s.PreviewNow(); }
    public void AddStroke(Session s, Stroke k) { k.Skip = SkipNow(); NewStroke(s); s.Edit.Strokes.Add(k); s.Changed(); }

    /// <summary>The picture with Pick pieces in hand. True while the left button is its own (the view doesn't turn).</summary>
    bool PiecesInView(Vector2 min, bool over, bool charSpace)
    {
        var s = _p.Session; var t = Loose; var fr = _frame!; var pv = _piece; var dl = ImGui.GetWindowDrawList(); var io = ImGui.GetIO(); var mouse = io.MousePos;
        if (t.Wait.Length > 0 || t.Lp is not { } lp || pv == null || !t.Fits(pv.P.Count)) { _boxFrom = null; return false; }
        Matrix4x4 bend = Matrix4x4.Identity;
        if (charSpace && t.Has is { } fb && _p.Donors.Chain(s.Item?.Race ?? "", _p.Donors.CharRace) is { } chain && (chain.TryGetValue(fb.Bone, out var a) || chain.TryGetValue("j_kao", out a))) bend = a.ToMatrix();
        dl.PushClipRect(min, min + new Vector2(fr.W, fr.H), true);
        try
        {
            using (_p.Cost.Time("pieces: ghost")) if (t.Ahead() is { } go) Ghost(dl, min, fr, lp, pv, t, go, bend);
            bool onGizmo = false;
            if (GizmoOn && t.Picked > 0 && _boxFrom == null && !t.Painting)
            {
                var (view, proj) = fr.Camera(); ImGuizmo.SetID(GizmoId); ImGuizmo.BeginFrame(); ImGuizmo.SetDrawlist(); ImGuizmo.SetOrthographic(true); ImGuizmo.AllowAxisFlip(true); ImGuizmo.SetGizmoSizeClipSpace(0.1f); ImGuizmo.SetRect(min.X, min.Y, fr.W, fr.H);
                onGizmo = t.Gizmo(ref view, ref proj, bend, GizmoId);
            }
            if (over && !io.WantTextInput)
            {
                if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.IsAnyItemActive()) ImGui.SetWindowFocus();
                if (io.KeyCtrl && (ImGui.IsKeyPressed(ImGuiKey.Y) || (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.Z)))) RedoOne(s); else if (io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Z)) UndoOne(s);
            }
            if (onGizmo) { _boxFrom = null; return true; }
            (Vector2[], float[]) Points() { var sc = new Vector2[pv.P.Count]; var d = new float[sc.Length]; for (int i = 0; i < sc.Length; i++) { sc[i] = min + fr.ToScreen(pv.P[i]); d[i] = MathF.Max(0.01f, 100f - Vector3.Dot(pv.P[i], fr.Toward)); } return (sc, d); }
            bool down = ImGui.IsMouseDown(ImGuiMouseButton.Left), click = over && ImGui.IsMouseClicked(ImGuiMouseButton.Left); var rel = mouse - min;
            if (t.Set.How == 1)
            {
                if (click) _boxFrom = mouse;
                if (_boxFrom is { } from)
                {
                    var hue = io.KeyCtrl ? Theme.Rose : Theme.Gold; dl.AddRectFilled(Vector2.Min(from, mouse), Vector2.Max(from, mouse), Lit(hue, 0.12f), 3f); dl.AddRect(Vector2.Min(from, mouse), Vector2.Max(from, mouse), Lit(hue, 0.95f), 3f, ImDrawFlags.None, 1.6f * Theme.S);
                    if (!down) { _boxFrom = null; if ((mouse - from).Length() > 4f) t.Box(Points, from, mouse, io.KeyShift, io.KeyCtrl); }
                }
                return over || _boxFrom != null;
            }
            _boxFrom = null;
            if (t.Set.How == 2)
            {
                if (!down) t.PaintEnd(); if (!over && !t.Painting) return false; float r = t.Set.PaintPx * Theme.S; dl.AddCircle(mouse, r, Lit(io.KeyShift ? Theme.Rose : Theme.Gold, 0.95f), 40, 1.6f * Theme.S);
                if (down && (click || t.Painting)) t.Paint(InCircle(lp, rel, r), click, io.KeyShift); return true;
            }
            if (!over) return false; int hit = PieceNear(lp, rel, 6f * Theme.S); if (hit < 0) return false;
            using (_p.Cost.Time("pieces: lit up")) Outline(dl, min, fr, lp, pv, hit, Lit(lp.All[hit].Skin ? Theme.Rose : Theme.Gold, 0.5f));
            ImGui.SetTooltip(lp.All[hit].Skin ? "That's skin: it stays where it is." : $"{char.ToUpper(t.Name(hit)[0])}{t.Name(hit)[1..]}\n" + (io.KeyShift ? t.IsPicked(hit) ? "Shift-click: take it away" : "Shift-click: add it" : "Click: pick it (again: the one behind it). Shift-click: add it."));
            if (click) t.Click(hit, Points, mouse, io.KeyShift); return true;
        }
        finally { dl.PopClipRect(); }
    }

    int PieceAt(LoosePieces lp, int x, int y)
    {
        if (_frame is not { } fr || x < 0 || y < 0 || x >= fr.W || y >= fr.H || _pick.Length != fr.W * fr.H) return -1; int i = -2 - _pick[y * fr.W + x]; return i >= 0 && i < lp.Of.Length ? lp.Of[i] : -1;
    }

    /// <summary>The piece under the mouse, or the nearest one within reach when there's none right there (a stud a pixel wide).</summary>
    int PieceNear(LoosePieces lp, Vector2 at, float reach)
    {
        int x = (int)at.X, y = (int)at.Y, hit = PieceAt(lp, x, y); if (hit >= 0) return hit; float best = reach * reach + 0.5f; int R = (int)MathF.Ceiling(reach);
        for (int dy = -R; dy <= R; dy++) for (int dx = -R; dx <= R; dx++) if (dx * dx + dy * dy < best && PieceAt(lp, x + dx, y + dy) is var k and >= 0) { best = dx * dx + dy * dy; hit = k; } return hit;
    }

    HashSet<int> InCircle(LoosePieces lp, Vector2 at, float r)
    {
        var res = new HashSet<int>(); int R = (int)MathF.Ceiling(r); for (int dy = -R; dy <= R; dy++) for (int dx = -R; dx <= R; dx++) if (dx * dx + dy * dy <= r * r && PieceAt(lp, (int)at.X + dx, (int)at.Y + dy) is var k and >= 0) res.Add(k); return res;
    }

    static void Outline(ImDrawListPtr dl, Vector2 min, ViewFrame fr, LoosePieces lp, PieceView pv, int piece, uint col)
    {
        var tr = lp.All[piece].Tris; int by = 1 + tr.Length / 3000;       // a very big one: every so many triangles is enough to see it
        for (int i = 0; i < tr.Length; i += by) { var (a, b, c) = lp.Triangles[tr[i]]; dl.AddTriangleFilled(min + fr.ToScreen(pv.P[a]), min + fr.ToScreen(pv.P[b]), min + fr.ToScreen(pv.P[c]), col); }
    }

    /// <summary>What's picked where the step will have it, over the picture.</summary>
    static void Ghost(ImDrawListPtr dl, Vector2 min, ViewFrame fr, LoosePieces lp, PieceView pv, PieceTool t, Matrix4x4[] go, in Matrix4x4 bend)
    {
        var f = t.Has!; var own = t.Now!.P; if (own.Length != pv.P.Count) return; int by = 1 + f.Tris.Length / 5000; uint a0 = Lit(Theme.Accent, 0.62f), a1 = Lit(Theme.Bright, 0.55f); var turn = bend; turn.M41 = turn.M42 = turn.M43 = 0;
        Vector2 At(int i) => min + fr.ToScreen(pv.P[i] + Vector3.Transform(Vector3.Transform(own[i], go[f.Who[i]]) - own[i], turn));
        for (int i = 0; i < f.Tris.Length; i += by) { var (a, b, c) = lp.Triangles[f.Tris[i]]; dl.AddTriangleFilled(At(a), At(b), At(c), f.Marks[a] == 1 ? a0 : a1); }
    }
}

// Tailor 0.3.1 - Pick pieces straight on your character in the game. Where the pieces are is worked out off the game's frame, from the
// bones as they were read on it; a click picks the piece that's lit up, so it's the right one while your character moves.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface.Utility;
using Tailor.Core;

namespace Tailor;

public sealed unsafe partial class WorldGizmo
{
    const int PiecesGizmoId = 0x7A13;
    readonly Looker _pieceLooker = new();
    Look? _pieceLook; Vector2? _pBoxFrom; bool _pPaint; int _pieceFails; Matrix4x4 _pX, _pF, _pFInv; bool _pMine;

    void DrawPieces()
    {
        var s = _p.Session; var view = _p.View; var t = view.Loose;
        if (view.Using != BodyView.Tool.Pieces || !_p.ViewWindow.IsOpen || s.Item == null || s.Model == null) { if (t.Dragging) t.Stop(); PiecesStop(); return; }
        string why = !_p.Config.LivePreview ? "needs Live preview." : s.ShowingOriginal ? "not while the original shows." : Plugin.ClientState.IsGPosing ? "not in GPose." : Plugin.Objects.LocalPlayer == null ? "waiting for your character." : "";
        if (why.Length > 0) { BrushStatus = "On my character: " + why; PiecesStop(); return; }
        t.Tick(); if (t.Wait.Length > 0 || t.Lp is not { } lp || t.Now is not { } surf) { BrushStatus = "On my character: reading the piece..."; return; }
        if (!Camera(out var viewM, out var proj)) { BrushStatus = "On my character: can't read the game camera."; return; }
        var sk = PlayerSkeleton(); if (sk == null) { BrushStatus = "On my character: your character isn't drawn right now."; return; }
        Bones(sk); var charM = CharMatrix(sk); var chain = _p.Donors.Chain(s.Item.Race, _p.Donors.CharRace); var viewProj = viewM * proj; var vp = ImGui.GetMainViewport(); Vector2 at = vp.Pos, size = vp.Size; var io = ImGui.GetIO(); var mouse = io.MousePos;
        BrushStatus = "Pick them here or straight on your character. Hold Alt for the game's camera.";
        bool down = ImGui.IsMouseDown(ImGuiMouseButton.Left), windowed = ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && ImGui.GetFrameCount() - _capFrame > 2;

        if (_pieceLooker.Take(out var err) is { } fresh) { _pieceFails = 0; _pieceLook = fresh; }
        else if (err != null) { Plugin.Log.Warning(err, "Tailor: pieces on your character"); if (++_pieceFails >= 10) { _pieceFails = 0; throw err; } }
        if (!_pieceLooker.Busy)
        {
            var bones = new Matrix4x4?[surf.Bones.Length]; for (int i = 0; i < bones.Length; i++) bones[i] = SkinMatrix(sk, surf.Bones[i], charM, chain, out var m) ? m : null;
            var locked = BodyView.LockedOf(s).ToHashSet(); Func<int, bool>? skip = locked.Count > 0 ? locked.Contains : null; var go = t.Ahead(); var f = t.Has; float slack = 6f * ImGuiHelpers.GlobalScale; bool look = !windowed && !io.KeyAlt; float paint = t.Set.How == 2 ? t.Set.PaintPx * ImGuiHelpers.GlobalScale : 0;
            _pieceLooker.Start(() =>
            {
                var k = new Look { Bones = bones, Mouse = mouse, At = DateTime.UtcNow, Of = new BrushSample { Item = s.Item!, S = surf } };
                surf.Pose(bones, viewProj, at, size, go == null || f == null ? null : i => f.Marks[i] == 0 ? surf.P[i] : Vector3.Transform(surf.P[i], go[f.Who[i]]));
                k.Screen = (Vector2[])surf.Screen.Clone(); k.Depth = (float[])surf.Depth.Clone();
                if (look) { k.Hit = surf.Pick(mouse, skip, slack); if (k.Hit is { } h) k.Way.Add(h); if (paint > 0) for (int i = 0; i < 12; i++) { var (sn, cs) = MathF.SinCos(MathF.Tau * i / 12); if (surf.Pick(mouse + new Vector2(cs, sn) * paint * (i % 2 == 0 ? 1f : 0.5f), skip, 1f) is { } w) k.Way.Add(w); } }
                return k;
            });
        }
        var L = _pieceLook is { } p0 && ReferenceEquals(p0.Of.Item, s.Item) && p0.Screen.Length == lp.P.Length && (DateTime.UtcNow - p0.At).TotalSeconds < 1.5 ? p0 : null; var dl = ImGui.GetBackgroundDrawList(vp);
        if (L != null && t.Has is { } fa && fa.Marks.Length == lp.P.Length) using (_p.Cost.Time("pieces: marks on me")) Fill(dl, L, lp, fa.Tris, 8000, i => fa.Marks[i] == 1 ? Theme.U(Theme.A(Theme.Accent, 0.5f)) : Theme.U(Theme.A(Theme.Bright, 0.42f)));

        bool onGizmo = t.Picked > 0 && _pBoxFrom == null && !_pPaint && PiecesGizmo(sk, charM, chain, viewM, proj, vp, t);
        if (t.Dragging && !onGizmo) return;          // it's being dragged in the body view
        if (onGizmo) { _pBoxFrom = null; ImGui.SetNextFrameWantCaptureMouse(true); return; }
        if (!down) { if (_pPaint) { _pPaint = false; t.PaintEnd(); } }
        if (io.KeyAlt) { _capFrame = -10; _pBoxFrom = null; return; }
        if (windowed && _pBoxFrom == null && !_pPaint) { return; }
        if (L == null) return; bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left); var top = ImGui.GetForegroundDrawList(); (Vector2[], float[]) Points() => (L.Screen, L.Depth);
        if (t.Set.How == 1)
        {
            if (_pBoxFrom == null && !Near(L, mouse, 60f * ImGuiHelpers.GlobalScale)) return; Capture(mouse, 30f); if (click) _pBoxFrom = mouse;
            if (_pBoxFrom is { } from)
            {
                var hue = io.KeyCtrl ? Theme.Rose : Theme.Gold; top.AddRectFilled(Vector2.Min(from, mouse), Vector2.Max(from, mouse), Theme.U(Theme.A(hue, 0.12f)), 3f); top.AddRect(Vector2.Min(from, mouse), Vector2.Max(from, mouse), Theme.U(hue), 3f, ImDrawFlags.None, 1.6f * ImGuiHelpers.GlobalScale);
                if (!down) { _pBoxFrom = null; if ((mouse - from).Length() > 4f) t.Box(Points, from, mouse, io.KeyShift, io.KeyCtrl); }
            }
            return;
        }
        var under = (L.Mouse - mouse).Length() < 60f && L.Hit is { } h0 ? lp.Of[h0.Point] : -1;
        if (t.Set.How == 2)
        {
            if (under < 0 && !_pPaint) return; float r = t.Set.PaintPx * ImGuiHelpers.GlobalScale; Capture(mouse, r); top.AddCircle(mouse, r, Theme.U(io.KeyShift ? Theme.Rose : Theme.Gold), 40, 1.6f * ImGuiHelpers.GlobalScale); if (click) _pPaint = true;
            if (_pPaint && down) t.Paint(L.Way.Select(w => lp.Of[w.Point]).Where(x => x >= 0), click, io.KeyShift); return;
        }
        if (under < 0) return; Capture(mouse, 24f); bool skin = lp.All[under].Skin; using (_p.Cost.Time("pieces: lit up on me")) Fill(top, L, lp, lp.All[under].Tris, 4000, _ => Theme.U(Theme.A(skin ? Theme.Rose : Theme.Gold, 0.5f)));
        ImGui.SetTooltip(skin ? "That's skin: it stays where it is." : io.KeyShift ? t.IsPicked(under) ? "Shift-click: take it away" : "Shift-click: add it" : "Click: pick this piece (again: the one behind it). Shift-click: add it.");
        if (click) t.Click(under, Points, mouse, io.KeyShift);
    }

    /// <summary>Whether the mouse is on the piece or right round it (a box may start beside it, but not anywhere in the game).</summary>
    static bool Near(Look k, Vector2 mouse, float by) { Vector2 lo = new(float.MaxValue), hi = new(float.MinValue); for (int i = 0; i < k.Screen.Length; i += 3) if (k.Depth[i] > 0) { lo = Vector2.Min(lo, k.Screen[i]); hi = Vector2.Max(hi, k.Screen[i]); } return mouse.X > lo.X - by && mouse.Y > lo.Y - by && mouse.X < hi.X + by && mouse.Y < hi.Y + by; }

    static void Fill(ImDrawListPtr dl, Look k, LoosePieces lp, int[] tris, int most, Func<int, uint> col)
    {
        int by = 1 + tris.Length / most; for (int i = 0; i < tris.Length; i += by) { var (a, b, c) = lp.Triangles[tris[i]]; if (k.Depth[a] > 0 && k.Depth[b] > 0 && k.Depth[c] > 0) dl.AddTriangleFilled(k.Screen[a], k.Screen[b], k.Screen[c], col(a)); }
    }

    bool PiecesGizmo(FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton* sk, in Matrix4x4 charM, Dictionary<string, Affine>? chain, Matrix4x4 viewM, Matrix4x4 proj, ImGuiViewportPtr vp, PieceTool t)
    {
        if (t.Has is not { } f) return false;
        // it holds still while it's dragged, like the gizmo of a part: an idle doesn't nudge it
        if (!t.Dragging) { if (!SkinMatrix(sk, f.Bone, charM, chain, out _pX) && !SkinMatrix(sk, "j_kao", charM, chain, out _pX)) return false; _pF = GizmoMath.Frame(_pX); if (!Matrix4x4.Invert(_pF, out _pFInv)) return false; }
        ImGui.SetNextWindowPos(vp.Pos); ImGui.SetNextWindowSize(vp.Size); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero); ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID); bool open = ImGui.Begin("##TailorPiecesGizmo", Flags); ImGui.PopStyleVar(2);
        try
        {
            if (!open) return false; ImGuizmo.SetID(PiecesGizmoId); ImGuizmo.BeginFrame(); ImGuizmo.SetDrawlist(ImGui.GetWindowDrawList()); ImGuizmo.SetOrthographic(false); ImGuizmo.AllowAxisFlip(true); ImGuizmo.SetGizmoSizeClipSpace(0.1f); ImGuizmo.SetRect(vp.Pos.X, vp.Pos.Y, vp.Size.X, vp.Size.Y);
            var view = _pF * viewM; bool was = t.Dragging; bool on = t.Gizmo(ref view, ref proj, _pX * _pFInv, PiecesGizmoId, _pMine || !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) || ImGui.GetFrameCount() - _capFrame <= 2); _pMine = on && !was; return on;
        }
        finally { ImGui.End(); }
    }

    void PiecesStop() { if (_pieceLook == null && _pBoxFrom == null && !_pPaint) return; _pieceLook = null; _pBoxFrom = null; _pPaint = false; _pMine = false; }
}

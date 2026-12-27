// Tailor - the body view: the loaded body (and the piece being edited) drawn
// small, coloured by where physics moves it, how much the piece jiggles, how
// that compares with the skin under it, or where something looks wrong.
// Plain software drawing into an RGBA picture (shown in the window as a texture).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace Tailor.Core;

public enum ViewSide { Front, Back, Left, Right }
public enum ViewMode { BodyPhysics, Jiggle, VsSkin, Problems, Place, HairSway, HairGroups }

/// <summary>Where the picture is seen from (0.1.17, the pop-out view you can turn): turned round the body (Yaw, degrees: 0 = the
/// front, 90 = your left side, 180 = the back, -90 = your right), from above or below (Pitch, degrees, + = above), how close
/// (Zoom, 1 = fitted) and how far its centre is moved in the picture's own plane (Pan, metres right / up of the fitted centre).</summary>
public readonly record struct ViewCam(float Yaw, float Pitch, float Zoom, Vector2 Pan)
{
    public static float YawOf(ViewSide s) => s switch { ViewSide.Back => 180f, ViewSide.Left => 90f, ViewSide.Right => -90f, _ => 0f };
    public static ViewCam Of(ViewSide s, float zoom = 1f) => new(YawOf(s), 0f, zoom, Vector2.Zero);
}

/// <summary>How a picture maps the world: its centre, pixels per metre and the way it looks - enough to rebuild the camera
/// (for the gizmo) and to find any point on screen.</summary>
public sealed class ViewFrame
{
    public Vector3 Mid;                                  // the world point at the picture's centre
    public Vector3 FitMid;                               // where the fitted picture is centred (ViewCam.Pan is from here)
    public float PxPerM, FitPxPerM;                      // pixels per metre now, and when fitted (zoom 1)
    public Vector3 Right = Vector3.UnitX, Up = Vector3.UnitY, Toward = Vector3.UnitZ;
    public int W, H;
    ViewSide _side;
    /// <summary>Looking straight at one side (sets Right / Up / Toward).</summary>
    public ViewSide Side { get => _side; set { _side = value; (Right, Up, Toward) = Basis(ViewCam.YawOf(value), 0f); } }

    /// <summary>The picture's right, up, and toward-you directions for a yaw and pitch (degrees).</summary>
    public static (Vector3 right, Vector3 up, Vector3 toward) Basis(float yawDeg, float pitchDeg)
    {
        float y = yawDeg * MathF.PI / 180f, p = Math.Clamp(pitchDeg, -89f, 89f) * MathF.PI / 180f;
        var toward = new Vector3(MathF.Sin(y) * MathF.Cos(p), MathF.Sin(p), MathF.Cos(y) * MathF.Cos(p));
        var right = new Vector3(MathF.Cos(y), 0f, -MathF.Sin(y));
        var up = Vector3.Cross(toward, right);
        return (right, up, toward);
    }
    /// <summary>A mouse movement in pixels as a world movement in the picture's plane.</summary>
    public Vector3 FromScreenDelta(Vector2 d) => (Right * d.X - Up * d.Y) / PxPerM;
    public static Vector2 Proj(ViewSide side, Vector3 p) => side switch
    {
        ViewSide.Front => new(p.X, p.Y),
        ViewSide.Back => new(-p.X, p.Y),
        ViewSide.Left => new(-p.Z, p.Y),
        _ => new(p.Z, p.Y),
    };
    /// <summary>Pixel position of a world point in the picture.</summary>
    public Vector2 ToScreen(Vector3 p)
    {
        var q = p - Mid;
        return new Vector2(W / 2f + Vector3.Dot(q, Right) * PxPerM, H / 2f - Vector3.Dot(q, Up) * PxPerM);
    }
    /// <summary>The world point at a pixel, on the plane through the picture's centre.</summary>
    public Vector3 FromScreen(Vector2 s) => Mid + Right * ((s.X - W / 2f) / PxPerM) - Up * ((s.Y - H / 2f) / PxPerM);
    /// <summary>A camera matching the picture (System.Numerics, as ImGuizmo takes it).</summary>
    public (Matrix4x4 view, Matrix4x4 proj) Camera()
    {
        var view = Matrix4x4.CreateLookAt(Mid + Toward * 5f, Mid, Up);
        float hw = W / 2f / PxPerM, hh = H / 2f / PxPerM;
        var proj = Matrix4x4.CreateOrthographicOffCenter(-hw, hw, -hh, hh, 0.01f, 20f);
        return (view, proj);
    }
}

/// <summary>The piece being edited, ready to draw: LOD0 points, triangles,
/// weights, and the values each mode colours by.</summary>
public sealed class PieceView
{
    public readonly List<Vector3> P = new();
    public readonly List<(int a, int b, int c)> Tris = new();
    public readonly List<Dictionary<string, float>> W = new();
    public readonly List<(int part, int vertex)> Where = new();
    public float[] Jiggle = Array.Empty<float>();     // share on bones physics moves (0..1)
    public float[] Skin = Array.Empty<float>();       // the same for the skin under it (NaN: no skin near)
    public float[] Seam = Array.Empty<float>();       // weight difference with other points at the same spot (0..1)
    public float[] Jump = Array.Empty<float>();       // biggest jiggle difference to a neighbouring point
    public float[] WrongSide = Array.Empty<float>();  // share on left bones of a point on the right, or the reverse
    public float[] Sway = Array.Empty<float>();       // hair: share on hair bones (j_kami / j_ex_h) - 0.1.17
    /// <summary>0.2.15: what each point's piece of hair does when it's held (null: not held), and how far it's drawn pulled apart.</summary>
    public HairGroup[]? Group;
    public Vector3[]? Apart;
    /// <summary>0.2.38: points picked with Select (drawn pink).</summary>
    public bool[]? Marked;
    /// <summary>0.3.1: loose pieces picked (1) and the ones that match them on the other side (2), in Tailor's own violets.</summary>
    public byte[]? Pieces;
    /// <summary>0.2.53: the per-point values of the points kept from another view (map: its point -> this one's, -1 = left out).</summary>
    public void FillFor(int[] map, PieceView from)
    {
        int n = P.Count;
        float[] Pick(float[] src) { var r = new float[n]; if (src.Length == 0) return src; for (int i = 0; i < map.Length; i++) if (map[i] >= 0 && i < src.Length) r[map[i]] = src[i]; return r; }
        for (int i = 0; i < map.Length; i++) if (map[i] >= 0) W.Add(i < from.W.Count ? from.W[i] : new Dictionary<string, float>());
        Jiggle = Pick(from.Jiggle); Skin = Pick(from.Skin); Seam = Pick(from.Seam); Jump = Pick(from.Jump); WrongSide = Pick(from.WrongSide); Sway = Pick(from.Sway);
    }
    /// <summary>Takes the held hair's groups from the edit; apart: draws the front hair out to its sides and the back hair up.</summary>
    public void SetGroups(Dictionary<int, (HairGroup[] group, sbyte[] side)> groups, bool apart)
    {
        if (groups.Count == 0) return;
        Group = new HairGroup[P.Count];
        if (apart) Apart = new Vector3[P.Count];
        for (int i = 0; i < P.Count; i++)
        {
            var (part, v) = Where[i];
            if (!groups.TryGetValue(part, out var g) || v >= g.group.Length) continue;
            Group[i] = g.group[v];
            if (Apart == null) continue;
            Apart[i] = g.group[v] switch
            {
                HairGroup.Front => new Vector3(g.side[v] * 0.16f, 0f, 0.06f),
                HairGroup.Back => new Vector3(0f, 0.32f, -0.06f),
                _ => Vector3.Zero,
            };
            P[i] += Apart[i];
        }
    }
    /// <summary>A point's share on some bones (0..1) - 0.1.19: the picked lock's.</summary>
    public float ShareOn(int i, IReadOnlySet<string> bones)
    {
        float tw = 0, on = 0;
        foreach (var (b, x) in W[i]) { tw += x; if (bones.Contains(b)) on += x; }
        return tw > 1e-6f ? on / tw : 0f;
    }
    public float Problem(int i) => Math.Max(Seam[i] * 2f, Math.Max(Jump[i] / 0.3f, WrongSide[i] / 0.15f));
    public const float JiggleScale = 0.6f, VsSkinScale = 0.3f;

    /// <summary>Reads the piece and works out the values. skinAt: the skin's
    /// weights near a point (null: too far from the skin). simulated: the bones
    /// the physics moves. area: only that area counts (null: all body areas).</summary>
    public static PieceView Build(MdlFile m, Func<Vector3, (float dist, Dictionary<string, float> w)?>? skinAt,
                                  IReadOnlySet<string> simulated, PhysArea? area, float skinRange, CancellationToken ct = default,
                                  Func<Vector3, Dictionary<string, float>, Vector3>? toView = null)
    {
        var pv = new PieceView();
        int part = -1;
        foreach (int mi in m.LodMeshes(0))
        {
            part++;
            var me = m.Meshes[mi];
            var pe = m.Element(mi, VUsage.Position);
            if (pe == null || me.VertexCount == 0) continue;
            var table = me.BoneTableIndex < m.BoneTables.Count ? m.BoneTables[me.BoneTableIndex] : new List<ushort>();
            int baseV = pv.P.Count;
            for (int v = 0; v < me.VertexCount; v++)
            {
                var p = m.ReadVec(mi, pe, v);
                var d = new Dictionary<string, float>();
                foreach (var (sl, w) in m.ReadWeights(mi, v))
                {
                    if (sl >= table.Count || w == 0) continue;
                    string bn = m.BoneNames[table[sl]];
                    d[bn] = d.GetValueOrDefault(bn) + w / 255f;
                }
                var pp = new Vector3(p.X, p.Y, p.Z);
                pv.P.Add(toView != null ? toView(pp, d) : pp);
                pv.W.Add(d);
                pv.Where.Add((part, v));
            }
            var idx = m.ReadIndices(mi);
            for (int k = 0; k + 2 < idx.Length; k += 3)
            {
                int a = idx[k], b = idx[k + 1], c = idx[k + 2];
                if (a == b || b == c || a == c || a >= me.VertexCount || b >= me.VertexCount || c >= me.VertexCount) continue;
                pv.Tris.Add((baseV + a, baseV + b, baseV + c));
            }
        }
        int n = pv.P.Count;
        pv.Jiggle = new float[n]; pv.Skin = new float[n]; pv.Seam = new float[n]; pv.Jump = new float[n]; pv.WrongSide = new float[n];
        pv.Sway = new float[n];
        for (int i = 0; i < n; i++)
        {
            ct.ThrowIfCancellationRequested();
            float tw = pv.W[i].Values.Sum();
            pv.Sway[i] = tw > 1e-6f ? pv.W[i].Where(kv => HairRig.IsSway(kv.Key)).Sum(kv => kv.Value) / tw : 0f;
            pv.Jiggle[i] = Moved(pv.W[i], simulated, area);
            float wrong = WrongSideShare(pv.P[i], pv.W[i]);
            pv.Skin[i] = float.NaN;
            if (skinAt != null)
            {
                var hit = skinAt(pv.P[i]);
                if (hit != null && hit.Value.dist <= skinRange)
                {
                    float t = hit.Value.w.Values.Sum();
                    if (t > 1e-6f)
                    {
                        pv.Skin[i] = Moved(hit.Value.w, simulated, area) / t;
                        // the skin crossing over there too (cleavage, crotch) is fine
                        wrong = Math.Max(0, wrong - WrongSideShare(pv.P[i], hit.Value.w) / t);
                    }
                }
            }
            pv.WrongSide[i] = wrong;
        }
        // neighbours through triangles: sudden jiggle changes
        foreach (var (a, b, c) in pv.Tris)
        {
            Edge(a, b); Edge(b, c); Edge(c, a);
        }
        void Edge(int x, int y)
        {
            float dj = MathF.Abs(pv.Jiggle[x] - pv.Jiggle[y]);
            if (dj > pv.Jump[x]) pv.Jump[x] = dj;
            if (dj > pv.Jump[y]) pv.Jump[y] = dj;
        }
        // points at the same spot (split edges, seams between parts) that are weighted differently tear apart in game
        var spots = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < n; i++)
        {
            var k = ((int)MathF.Round(pv.P[i].X * 5000), (int)MathF.Round(pv.P[i].Y * 5000), (int)MathF.Round(pv.P[i].Z * 5000));
            if (!spots.TryGetValue(k, out var l)) spots[k] = l = new List<int>();
            l.Add(i);
        }
        foreach (var l in spots.Values)
        {
            if (l.Count < 2) continue;
            for (int x = 0; x < l.Count; x++)
                for (int y = x + 1; y < l.Count; y++)
                {
                    float diff = Diff(pv.W[l[x]], pv.W[l[y]]);
                    if (diff > pv.Seam[l[x]]) pv.Seam[l[x]] = diff;
                    if (diff > pv.Seam[l[y]]) pv.Seam[l[y]] = diff;
                }
        }
        return pv;
    }

    /// <summary>Share of the weight on bones physics moves (optionally one area).</summary>
    public static float Moved(Dictionary<string, float> w, IReadOnlySet<string> simulated, PhysArea? area)
    {
        float s = 0;
        foreach (var kv in w)
        {
            var a = PhysicsReport.MovedBy(kv.Key, simulated);
            if (a != null && (area == null || a == area)) s += kv.Value;
        }
        return s;
    }

    /// <summary>Half the summed difference per bone: 0 = same weights, 1 = nothing shared.</summary>
    public static float Diff(Dictionary<string, float> a, Dictionary<string, float> b)
    {
        float s = 0;
        foreach (var kv in a) s += MathF.Abs(kv.Value - b.GetValueOrDefault(kv.Key));
        foreach (var kv in b) if (!a.ContainsKey(kv.Key)) s += kv.Value;
        return s / 2f;
    }

    /// <summary>Weight on bones of the other side: _r bones on a point clearly
    /// on the left (x &gt; 2 cm) and the reverse. FFXIV models face +Z, so the
    /// character's left is +X.</summary>
    public static float WrongSideShare(Vector3 p, Dictionary<string, float> w)
    {
        const float mid = 0.03f;
        if (MathF.Abs(p.X) < mid) return 0;
        string bad = p.X > 0 ? "_r" : "_l";
        float s = 0;
        foreach (var kv in w)
            if (kv.Key.EndsWith(bad) || kv.Key.Contains(bad + "_")) s += kv.Value;
        return s;
    }
}

public static class WeightView
{
    /// <summary>Full red on the body physics map.</summary>
    public const float BodyScale = 0.4f;

    /// <summary>Skin values for the body physics map: per body point, how much
    /// physics moves it (its weight per area x that area's rough movement),
    /// divided by BodyScale.</summary>
    public static float[] BodyPhysics(BodySurface body, IReadOnlyDictionary<PhysArea, PhysAreaInfo>? areas, IReadOnlySet<string> simulated, PhysArea? only)
    {
        var res = new float[body.P.Count];
        for (int i = 0; i < res.Length; i++)
        {
            float s = 0;
            foreach (var kv in body.W[i])
            {
                var a = PhysicsReport.MovedBy(kv.Key, simulated);
                if (a == null || (only != null && a != only)) continue;
                float mv = areas == null ? 1f : (areas.TryGetValue(a.Value, out var inf) ? inf.Movement : 0f);
                s += kv.Value * mv;
            }
            float t = body.W[i].Values.Sum();
            res[i] = t > 1e-6f ? s / t / BodyScale : 0;
        }
        return res;
    }

    /// <summary>Draws the picture. Values: body (0..1, null = plain grey) and
    /// piece (meaning per mode; null = no piece). pick: per pixel, a body point
    /// (0..) or a piece point (-2 - i), -1 = nothing.</summary>
    public static byte[] Render(BodySurface body, float[]? bodyVals, PieceView? piece, ViewMode mode, ViewSide side,
                                int w, int h, out int[] pick, bool zoomToPiece = true, int ss = 2)
        => Render(body, bodyVals, piece, mode, side, w, h, out pick, out _, zoomToPiece, ss);

    /// <summary>As above, plus: extras = more models drawn grey (face, ears, hair...), selected = a
    /// part to highlight, zoom (1 = fit) around focus (null = the frame's centre), and the frame used.</summary>
    public static byte[] Render(BodySurface body, float[]? bodyVals, PieceView? piece, ViewMode mode, ViewSide side,
                                int w, int h, out int[] pick, out ViewFrame frame, bool zoomToPiece = true, int ss = 2,
                                IReadOnlyList<BodySurface>? extras = null, int selected = -1, float zoom = 1f, Vector3? focus = null)
        => Render(body, bodyVals, piece, mode, ViewCam.Of(side, zoom), w, h, out pick, out frame, zoomToPiece, ss, extras, selected, focus);

    /// <summary>Drawn from any angle (0.1.17): cam turns, tilts, zooms and moves the picture; focus (with zoom over 1) centres it
    /// on a point first. The fit doesn't change as it turns (the same scale from every side).</summary>
    public static byte[] Render(BodySurface body, float[]? bodyVals, PieceView? piece, ViewMode mode, ViewCam cam,
                                int w, int h, out int[] pick, out ViewFrame frame, bool zoomToPiece = true, int ss = 2,
                                IReadOnlyList<BodySurface>? extras = null, int selected = -1, Vector3? focus = null,
                                IReadOnlySet<string>? swayOn = null, int others = 0, bool drawBody = true, IReadOnlySet<int>? locked = null, IReadOnlySet<int>? ticked = null)
    {
        bool IsPicked(int part) => part == selected || ticked?.Contains(part) == true;      // 0.2.90: several parts ticked
        float zoom = cam.Zoom;
        int W2 = w * ss, H2 = h * ss;
        var col = new float[W2 * H2 * 3];
        var depth = new float[W2 * H2];
        var pk = new int[W2 * H2];
        Array.Fill(depth, float.NegativeInfinity);
        Array.Fill(pk, -1);
        // background: transparent-ish dark, filled at the end
        var bg = new Vector3(0.11f, 0.11f, 0.13f);

        // frame: the whole body, or the piece (a little around it); the same scale from every side
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        bool onPiece = zoomToPiece && piece != null && piece.P.Count > 0 && mode != ViewMode.BodyPhysics;
        foreach (var p in onPiece ? piece!.P : body.P) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        if (onPiece) { lo -= new Vector3(0.04f); hi += new Vector3(0.04f); }
        var (right, up, viewDir) = ViewFrame.Basis(cam.Yaw, cam.Pitch);
        var fitMid = (lo + hi) / 2;
        // the same fit from every side: height, and the widest the shown model is across (left-right or front-back)
        float spanY = hi.Y - lo.Y, spanU = Math.Max(hi.X - lo.X, hi.Z - lo.Z);
        // physics map: fit the height (the arms may run off the sides - physics doesn't move them)
        float fitScale = mode == ViewMode.BodyPhysics ? 0.94f * H2 / Math.Max(spanY, 1e-3f)
                                                      : 0.94f * Math.Min(H2 / Math.Max(spanY, 1e-3f), W2 / Math.Max(spanU, 1e-3f));
        zoom = Math.Clamp(zoom, 0.25f, 50f);
        float scale = fitScale * zoom;
        var mid = focus != null && zoom > 1.001f ? focus.Value : fitMid;
        mid += right * cam.Pan.X + up * cam.Pan.Y;
        frame = new ViewFrame { Mid = mid, FitMid = fitMid, PxPerM = scale / ss, FitPxPerM = fitScale / ss, Right = right, Up = up, Toward = viewDir, W = w, H = h };
        (float x, float y, float z) S(Vector3 p)
        {
            var q = p - mid;
            return (W2 / 2f + Vector3.Dot(q, right) * scale, H2 / 2f - Vector3.Dot(q, up) * scale, Vector3.Dot(p, viewDir));
        }

        static Vector3 GroupColour(HairGroup g) => g switch
        {
            HairGroup.Front => new Vector3(1f, 0.55f, 0.72f), HairGroup.Back => new Vector3(0.45f, 0.70f, 1f),
            HairGroup.Head => new Vector3(1f, 0.82f, 0.3f), _ => new Vector3(0.80f, 0.80f, 0.84f),
        };
        bool dimBody = piece != null && mode != ViewMode.BodyPhysics;
        Vector3 BodyColour(int i)
        {
            if (bodyVals != null && mode == ViewMode.BodyPhysics) return Heat(bodyVals[i]);
            return dimBody ? new Vector3(0.42f) : new Vector3(0.72f);
        }
        Vector3 PieceColour(int i)
        {
            if (piece!.Marked is { } mk && i < mk.Length && mk[i]) return new Vector3(1f, 0.42f, 0.72f);
            if (piece.Pieces is { } pc && i < pc.Length && pc[i] != 0) return pc[i] == 1 ? new Vector3(0.518f, 0.4f, 0.941f) : new Vector3(0.765f, 0.694f, 1f);
            var c = PieceColourOf(i);
            // 0.2.39: a part picked - in the colour views the others go grey, so it's clear which part the brushes work on
            if (selected >= 0 && mode != ViewMode.Place && !IsPicked(piece.Where[i].part)) c = Vector3.Lerp(c, new Vector3(0.5f, 0.5f, 0.55f), 0.8f);
            return c;
        }
        Vector3 PieceColourOf(int i)
        {
            switch (mode)
            {
                case ViewMode.Jiggle: return Heat(piece!.Jiggle[i] / PieceView.JiggleScale);
                case ViewMode.VsSkin:
                    if (float.IsNaN(piece!.Skin[i])) return new Vector3(0.55f);
                    return Diverging((piece.Jiggle[i] - piece.Skin[i]) / PieceView.VsSkinScale);
                case ViewMode.Problems:
                    {
                        float pr = Math.Clamp(piece!.Problem(i), 0, 1);
                        return Vector3.Lerp(new Vector3(0.62f), new Vector3(1f, 0.15f, 0.1f), pr < 0.15f ? 0 : pr);
                    }
                case ViewMode.Place:
                    return IsPicked(piece!.Where[i].part) ? new Vector3(1f, 0.82f, 0.3f) : new Vector3(0.70f, 0.76f, 0.88f);
                case ViewMode.HairSway: return Heat(swayOn != null ? piece!.ShareOn(i, swayOn) : piece!.Sway[i]);   // 0.1.19: one lock's bones
                case ViewMode.HairGroups: return GroupColour(piece!.Group?[i] ?? HairGroup.AsMade);
                default: return new Vector3(0.62f, 0.62f, 0.68f);
            }
        }

        void DrawMesh(List<Vector3> P, List<(int a, int b, int c)> tris, Func<int, Vector3> colour, float bias, int pickBase, bool isPiece, float ghost = 0f)
        {
            var sp = new (float x, float y, float z)[P.Count];
            var vc = new Vector3[P.Count];
            for (int i = 0; i < P.Count; i++) { sp[i] = S(P[i]); vc[i] = colour(i); }
            foreach (var (a, b, c) in tris)
            {
                var A = sp[a]; var B = sp[b]; var C = sp[c];
                var n = Vector3.Cross(P[b] - P[a], P[c] - P[a]);
                float nl = n.Length();
                if (nl < 1e-12f) continue;
                float shade = 0.38f + 0.62f * MathF.Abs(Vector3.Dot(n / nl, viewDir));
                float area = (B.x - A.x) * (C.y - A.y) - (B.y - A.y) * (C.x - A.x);
                if (MathF.Abs(area) < 1e-9f) continue;
                int x0 = Math.Max(0, (int)MathF.Floor(Math.Min(A.x, Math.Min(B.x, C.x))));
                int x1 = Math.Min(W2 - 1, (int)MathF.Ceiling(Math.Max(A.x, Math.Max(B.x, C.x))));
                int y0 = Math.Max(0, (int)MathF.Floor(Math.Min(A.y, Math.Min(B.y, C.y))));
                int y1 = Math.Min(H2 - 1, (int)MathF.Ceiling(Math.Max(A.y, Math.Max(B.y, C.y))));
                for (int y = y0; y <= y1; y++)
                {
                    float py = y + 0.5f;
                    for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f;
                        float w0 = ((B.x - px) * (C.y - py) - (B.y - py) * (C.x - px)) / area;
                        float w1 = ((C.x - px) * (A.y - py) - (C.y - py) * (A.x - px)) / area;
                        float w2 = 1 - w0 - w1;
                        if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;
                        float z = w0 * A.z + w1 * B.z + w2 * C.z + bias;
                        int k = y * W2 + x;
                        if (z <= depth[k]) continue;
                        var cl = (vc[a] * w0 + vc[b] * w1 + vc[c] * w2) * shade;
                        if (ghost > 0f)
                        {
                            // 0.2.35: the other parts, faded over what's behind them (not picked, nothing hidden behind them)
                            col[3 * k] += (cl.X - col[3 * k]) * ghost; col[3 * k + 1] += (cl.Y - col[3 * k + 1]) * ghost; col[3 * k + 2] += (cl.Z - col[3 * k + 2]) * ghost;
                            continue;
                        }
                        depth[k] = z;
                        col[3 * k] = cl.X; col[3 * k + 1] = cl.Y; col[3 * k + 2] = cl.Z;
                        int near = w0 >= w1 && w0 >= w2 ? a : (w1 >= w2 ? b : c);
                        pk[k] = isPiece ? -2 - near : (pickBase < 0 ? -1 : near);
                    }
                }
            }
        }

        if (drawBody) DrawMesh(body.P, body.Tris, BodyColour, 0f, 0, false);      // 0.2.50: the body can be hidden
        if (extras != null)
            foreach (var x in extras)
                if (!ReferenceEquals(x, body) && !x.Empty) DrawMesh(x.P, x.Tris, _ => dimBody ? new Vector3(0.42f) : new Vector3(0.72f), 0f, -1, false);
        if (piece != null && mode != ViewMode.BodyPhysics)
        {
            // 0.2.35: a part picked - only it as it is; the other parts faded (1) or left out (2), so it's easy to reach.
            // 0.2.74: locked parts (Shift-click) are always faded: not picked, so clicks go through to what's behind them
            bool focusOnly = others != 0 && selected >= 0;
            if (!focusOnly && (locked == null || locked.Count == 0)) DrawMesh(piece.P, piece.Tris, PieceColour, 0.003f, 0, true);
            else
            {
                var solid = new List<(int a, int b, int c)>(); var faded = new List<(int a, int b, int c)>();
                foreach (var t in piece.Tris)
                {
                    int pt = piece.Where[t.a].part;
                    if (locked != null && locked.Contains(pt)) faded.Add(t);
                    else if (focusOnly && !IsPicked(pt)) { if (others == 1) faded.Add(t); }
                    else solid.Add(t);
                }
                DrawMesh(piece.P, solid, PieceColour, 0.003f, 0, true);
                if (faded.Count > 0) DrawMesh(piece.P, faded, PieceColour, 0.003f, 0, true, 0.25f);
            }
        }

        // down-sample
        var img = new byte[w * h * 4];
        pick = new int[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Vector3 acc = Vector3.Zero; int cov = 0;
                for (int sy = 0; sy < ss; sy++)
                    for (int sx = 0; sx < ss; sx++)
                    {
                        int k = (y * ss + sy) * W2 + x * ss + sx;
                        if (float.IsNegativeInfinity(depth[k])) acc += bg;
                        else { acc += new Vector3(col[3 * k], col[3 * k + 1], col[3 * k + 2]); cov++; }
                    }
                acc /= ss * ss;
                int o = (y * w + x) * 4;
                img[o] = (byte)Math.Clamp(acc.X * 255f + 0.5f, 0, 255);
                img[o + 1] = (byte)Math.Clamp(acc.Y * 255f + 0.5f, 0, 255);
                img[o + 2] = (byte)Math.Clamp(acc.Z * 255f + 0.5f, 0, 255);
                img[o + 3] = 255;
                int ck = (y * ss + ss / 2) * W2 + x * ss + ss / 2;
                pick[y * w + x] = pk[ck];
            }
        return img;
    }

    /// <summary>0 = deep blue (still), through green and yellow, 1 = red (moves a lot).</summary>
    public static Vector3 Heat(float t)
    {
        t = Math.Clamp(t, 0, 1);
        var stops = new[]
        {
            new Vector3(0.16f, 0.20f, 0.45f), new Vector3(0.10f, 0.50f, 0.78f), new Vector3(0.20f, 0.75f, 0.45f),
            new Vector3(0.95f, 0.85f, 0.25f), new Vector3(0.95f, 0.45f, 0.15f), new Vector3(0.85f, 0.12f, 0.12f),
        };
        float f = t * (stops.Length - 1);
        int i = Math.Min((int)f, stops.Length - 2);
        return Vector3.Lerp(stops[i], stops[i + 1], f - i);
    }

    /// <summary>-1 = blue (less than the skin), 0 = white (same), +1 = red (more).</summary>
    public static Vector3 Diverging(float t)
    {
        t = Math.Clamp(t, -1, 1);
        var mid = new Vector3(0.92f, 0.92f, 0.92f);
        return t < 0 ? Vector3.Lerp(mid, new Vector3(0.15f, 0.35f, 0.95f), -t) : Vector3.Lerp(mid, new Vector3(0.95f, 0.18f, 0.12f), t);
    }
}

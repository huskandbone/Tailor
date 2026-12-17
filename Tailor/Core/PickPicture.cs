// 0.2.53: the picture of another mod's sections while picking them: the ticked ones, the one under the mouse in gold.
using System.Collections.Generic;
using System.Linq;

namespace Tailor.Core;

public static class PickPicture
{
    /// <summary>The picture: the ticked sections (and the hovered one, in gold) of model, from one side.</summary>
    public static byte[] Image(MdlFile model, PieceView full, IReadOnlyList<AccessoryMerge.Piece> pieces, IReadOnlySet<int> pk, int hovered, BodySurface? body,
                               ViewSide side, int W, int H)
    {
        var lod0 = model.LodMeshes(0).ToList();
        // which points each shown section has (by LOD 0 part and vertex)
        var shown = new HashSet<(int, int)>(); var gold = new HashSet<(int, int)>();
        for (int i = 0; i < pieces.Count; i++)
        {
            if (!pk.Contains(i) && i != hovered) continue;
            var pc = pieces[i]; int part = lod0.IndexOf(pc.Mesh); if (part < 0) continue;
            var idx = model.ReadIndices(pc.Mesh);
            IEnumerable<int> tris = pc.Tris ?? Enumerable.Range(0, idx.Length / 3);
            foreach (int t in tris)
                for (int c = 0; c < 3; c++)
                    if (t * 3 + c < idx.Length) { shown.Add((part, idx[t * 3 + c])); if (i == hovered) gold.Add((part, idx[t * 3 + c])); }
        }
        var view = new PieceView();
        var map = new int[full.P.Count];
        for (int i = 0; i < full.P.Count; i++)
        {
            map[i] = -1;
            if (!shown.Contains(full.Where[i])) continue;
            map[i] = view.P.Count;
            view.P.Add(full.P[i]);
            view.Where.Add((gold.Contains(full.Where[i]) ? 0 : 1, full.Where[i].vertex));
        }
        view.FillFor(map, full);
        foreach (var (a, b, c) in full.Tris)
            if (map[a] >= 0 && map[b] >= 0 && map[c] >= 0) view.Tris.Add((map[a], map[b], map[c]));
        var img = WeightView.Render(body ?? new BodySurface(), null, view, ViewMode.Place, ViewCam.Of(side), W, H, out _, out _, true, 2,
                        selected: gold.Count > 0 ? 0 : -1, drawBody: body != null && !body.Empty);
        return img;
    }

}

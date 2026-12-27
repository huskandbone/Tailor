// 0.2.53: a picture of another mod's sections while picking them (Mashup tab, Add pieces): the ticked ones, the one under
// the mouse in gold, the rest left out. Drawn in the background; one picture at a time.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Tailor.Core;

namespace Tailor;

public sealed class PickPreview : IDisposable
{
    IDalamudTextureWrap? _tex;
    string _shown = "", _want = "";
    bool _busy;
    ViewSide _side = ViewSide.Front;
    PieceView? _pv; MdlFile? _pvFor;

    bool _gone;
    public void Dispose() { _gone = true; _tex?.Dispose(); _tex = null; }

    /// <summary>Draws the picture (and its side buttons). hovered: the section under the mouse (-1 none).</summary>
    public void Draw(Plugin p, MdlFile model, IReadOnlyList<AccessoryMerge.Piece> pieces, IReadOnlySet<int> picked, int hovered, BodySurface? body)
    {
        foreach (var (sd, lab) in new[] { (ViewSide.Front, "Front"), (ViewSide.Left, "Left"), (ViewSide.Back, "Back"), (ViewSide.Right, "Right") })
        {
            if (ImGui.SmallButton(lab + "##ppv" + lab)) _side = sd;
            ImGui.SameLine();
        }
        ImGui.TextDisabled("ticked = shown, gold = under the mouse");
        const int W = 300, H = 300;
        string key = $"{model.GetHashCode()}|{string.Join(",", picked.OrderBy(i => i))}|{hovered}|{_side}|{body?.GetHashCode() ?? 0}";
        _want = key;
        if (!_busy && key != _shown)
        {
            _busy = true;
            var pk = picked.ToHashSet(); var side = _side;
            Task.Run(() =>
            {
                try
                {
                    if (!ReferenceEquals(_pvFor, model) || _pv == null) { _pv = PieceView.Build(model, null, new HashSet<string>(), null, 0.08f); _pvFor = model; }
                    var img = PickPicture.Image(model, _pv, pieces, pk, hovered, body, side, W, H);
                    p.Framework.RunOnFrameworkThread(() =>
                    {
                        if (_gone) return;
                        var old = _tex;
                        _tex = Plugin.Textures.CreateFromRaw(RawImageSpecification.Rgba32(W, H), img, "Tailor pick preview");
                        old?.Dispose();
                        _shown = key; _busy = false;
                    });
                }
                catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't draw the pick preview"); p.Framework.RunOnFrameworkThread(() => { _shown = key; _busy = false; }); }
            });
        }
        if (_tex != null) ImGui.Image(_tex.Handle, new Vector2(W, H) * ImGui.GetIO().FontGlobalScale);
        else ImGui.TextDisabled("Drawing...");
    }
}

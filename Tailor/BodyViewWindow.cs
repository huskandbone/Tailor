// Tailor - the body view in its own window (0.1.17): the picture fills the window, whatever its size.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Tailor;

public sealed class BodyViewWindow : Window
{
    readonly Plugin _p;
    /// <summary>Closed along with the main window: keep it remembered as open.</summary>
    public bool Quiet;
    bool _unfold = true;   // 0.2.72: also unfolded when it opens with the game (it came up folded over the main window)

    public BodyViewWindow(Plugin p) : base("Tailor - body view###TailorBodyView")
    {
        _p = p;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(260, 420), MaximumSize = new Vector2(4000, 4000) };
        Size = new Vector2(420, 760);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>0.1.19: opens it - unfolded, in front of the other windows - and remembers it's open.</summary>
    public void Show()
    {
        IsOpen = true;
        _unfold = true;
        BringToFront();
        if (!_p.Config.ShowBodyView) { _p.Config.ShowBodyView = true; _p.SaveConfig(); }
    }

    public override void PreDraw()
    {
        Theme.Push(_p);
        // unfolded for one frame (if it was folded up by its title bar); then folding it is up to you again
        if (_unfold) { Collapsed = false; CollapsedCondition = ImGuiCond.Always; _unfold = false; }
        else if (Collapsed != null) Collapsed = null;
        // dragging in the picture (turning, the gizmo, a brush) shouldn't drag the window along
        if (_p.View.WantsMouse) Flags |= ImGuiWindowFlags.NoMove; else Flags &= ~ImGuiWindowFlags.NoMove;
    }

    public override void PostDraw() => Theme.Pop();

    public override void Draw()
    {
        if (_p.Session.PickNext >= 0) { _p.Main.PickPart(_p.Session.PickNext); _p.Session.PickNext = -1; }
        // 0.2.90: Ctrl-click a part: it's moved along with the ones picked
        using var _ = _p.Cost.Time("body view");
        _p.View.Draw(part => { if (ImGui.GetIO().KeyCtrl) _p.Main.TickPart(part); else _p.Main.PickPart(part); }, _p.Main.SelectedPart);
    }

    public override void OnClose()
    {
        if (Quiet) { Quiet = false; return; }
        if (_p.Config.ShowBodyView) { _p.Config.ShowBodyView = false; _p.SaveConfig(); }
    }
}

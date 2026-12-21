// Tailor - the window: a starry banner, your outfit on the left, the piece you picked on the right (Jiggle / Refit /
// Edits / Hair / Hats), and tabs for your body, the physics, your size for other players and the backups.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Tailor.Core;
using FA = Dalamud.Interface.FontAwesomeIcon;

namespace Tailor;

public sealed class MainWindow : Window
{
    readonly Plugin _p;
    List<WornModel> _worn = new();
    readonly WornStatus _status = new();       // per piece: YAS already? saved with Tailor?
    string _wornNote = "";
    int _pieceNo = -1;                       // -1 = whole item
    int _piece { get => _pieceNo; set { _pieceNo = value; _ticks.Clear(); if (value >= 0) _ticks.Add(value); } }
    readonly SortedSet<int> _ticks = new();
    /// <summary>0.2.90: the parts ticked in Which part: two or more are moved, turned and sized together.</summary>
    public IReadOnlyCollection<int> TickedParts => _ticks;
    /// <summary>Ticks a part, or takes its tick away (the last one ticked is the one the rest of the settings show).</summary>
    public void TickPart(int part)
    {
        if (part < 0) { _piece = -1; return; }
        if (_ticks.Remove(part)) { if (_pieceNo == part) _pieceNo = _ticks.Count > 0 ? _ticks.Max : -1; }
        else { _ticks.Add(part); _pieceNo = part; }
    }
    /// <summary>The mashup lists' tick: this section's part moves along with the other ticked ones.</summary>
    void MoveTogetherTick(int part, string id)
    {
        ImGui.SameLine(); bool t = _ticks.Contains(part);
        if (ImGui.Checkbox("Move together##" + id, ref t)) { TickPart(part); if (t) { _p.View.Using = BodyView.Tool.Gizmo; _p.ViewWindow.Show(); } }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tick several: the gizmo (and the sliders on the Edits tab) move, turn and size them as one.");
    }
    /// <summary>Undo and Redo for moving, turning and sizing.</summary>
    public void MoveUndoButtons(Session s, string id)
    {
        bool u = s.Moves.CanUndo(s.Edit), r = s.Moves.CanRedo(s.Edit);
        ImGui.BeginDisabled(!u); if (ImGui.SmallButton("Undo##" + id)) s.UndoMove(); ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Takes back the last move, turn or size (gizmo or sliders). Ctrl+Z with the mouse on the body view.");
        ImGui.SameLine();
        ImGui.BeginDisabled(!r); if (ImGui.SmallButton("Redo##" + id)) s.RedoMove(); ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Puts it back. Ctrl+Y with the mouse on the body view.");
    }
    bool _uniform = true;
    /// <summary>The part picked in Which part (-1 = whole piece) - the gizmos move it.</summary>
    public int SelectedPart => _piece;
    /// <summary>A part clicked in the body view.</summary>
    public void PickPart(int part) => _piece = part;
    string _selectTab = "";                  // a tab to bring to the front next frame
    string _selectSub = "";                  // the same for the open piece's own tabs (a piece just opened)
    bool _confirmSave;
    /// <summary>Frame Move, scale and reweight was last drawn open (the gizmo on your character shows while it is).</summary>
    public int ShapeFrame = -10;

    static float S => ImGuiHelpers.GlobalScale;

    static readonly (string key, string label, Ico icon)[] HairTabs =
    {
        ("bones", "Bones", Ico.Bone), ("move", "Movement", Ico.Wind), ("weights", "Weights", Ico.Sliders), ("parts", "Parts", Ico.Puzzle), ("hats", "Hats", Ico.Hat2), ("races", "Races", Ico.Mannequin),
    };
    string _hairTab = "bones";
    bool _hairTabPending;                                 // 0.2.5: pick Movement or Bones once the opened hair's check is in
    bool All => _p.Config.AllOptions;                     // 0.2.5: Simple (default) hides the finer controls
    static readonly string[] AllOnlyHairTabs = { "parts", "races" };
    /// <summary>0.2.4: one line under the hair's tabs - what each is for, in plain words.</summary>
    static readonly Dictionary<string, string> HairTabWhat = new()
    {
        ["bones"] = "For hair that sits still like a helmet: give it bones and physics so it sways.",
        ["move"] = "How the hair moves: bounce, swing, weight, wind - and keeping it off your body.",
        ["weights"] = "How much of the hair sways, and how stiff it is near your head.",
        ["parts"] = "What each part of the hair moves with - and its own sway for one part (a bow, a clip).",
        ["hats"] = "Which parts of the hair hide when you wear a hat.",
        ["races"] = "Make this hairstyle for another race, or for men from women's.",
    };

    // my body tab
    string _modFilter = "";
    string _bodyMod = "";
    List<BodyCandidate> _cands = new();
    HashSet<string> _picked = new();
    string _scanNote = "";

    // backups tab
    BackupEntry? _confirmRestore;
    // piercing toggles that switch each other (Dress up > "Fix piercing toggles")
    bool _tgOpenRequest, _tgScanning, _tgScannedOnce;
    bool ShowToggleFix => !_tgScanning && _tgRows.Count > 0;
    string _tgStatus = "", _tgDone = "", _tgRoot = "";
    List<(ModToggleInfo mod, TogglePlan plan)> _tgRows = new();
    (ModToggleInfo mod, TogglePlan plan)? _tgConfirm;
    // 0.1.18: open a piece from any installed mod, worn or not
    bool _pickOpenRequest, _pickBusy;
    bool _pickForMerge;                 // 0.2.4: the picker chooses a model to take pieces from, not one to open
    string _pickFilter = "", _pickMod = "", _pickNote = "", _pickModFilter = "";
    List<(string dir, string name)> _pickMods = new();
    List<ModModel> _pickModels = new();

    const string ChestTip = "How much this piece follows the breasts (and pecs, if your body has them). 100% = like the skin.\n" +
                            "Lower = less bounce - but the breast bone also carries their size, so the cloth follows your bust size\n" +
                            "less too (a big bust can poke through a tight top). To stop a top bouncing and keep its size, use\n" +
                            "'Turn breast physics off' under the top's name instead.";

    static readonly (YasRegion r, string label, string tip)[] MainAreas =
    {
        (YasRegion.Butt, "Butt", "How much the piece bounces with your butt (ya_shiri / iv_shiri)."),
        (YasRegion.Chest, "Chest", ChestTip),
        (YasRegion.Belly, "Belly", "Tummy jiggle (ya_fukubu / iv_fukubu). Give a top and its bottoms the same Belly value so they meet at the waist."),
        (YasRegion.Thighs, "Thighs", "Thigh jiggle (ya_daitai / iv_daitai)."),
        (YasRegion.Arms, "Upper arms", "Upper-arm jiggle, for sleeves (iv_nitoukin)."),
    };

    static readonly (YasRegion r, string label, string tip)[] MoreAreas =
    {
        (YasRegion.Fingers, "Fingertips", "For gloves (iv_*_c)."),
        (YasRegion.Toes, "Toes", "For shoes and socks (iv_asi_*)."),
        (YasRegion.Groin, "Groin", "The genital bones - off (0%) to start; turn it up only for tight bottoms."),
        (YasRegion.Other, "Other YAS bones", "Anything else the body has."),
    };

    readonly SizeTab _size;

    /// <summary>Frees what the tabs hold (the Size tab's before and after pictures).</summary>
    public void Dispose() { _size.Dispose(); _pickPic.Dispose(); }

    public MainWindow(Plugin p) : base("Tailor###TailorMain")
    {
        _p = p;
        _size = new SizeTab(p);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(780, 540), MaximumSize = new Vector2(2400, 2000) };
        Size = new Vector2(1060, 800);
        SizeCondition = ImGuiCond.FirstUseEver;
        // 0.2.12: it always opens unfolded (a fold saved from an earlier session opened it as a bare title bar)
        Collapsed = false;
        CollapsedCondition = ImGuiCond.Appearing;
        // 0.1.19: the body view, one click away whatever tab is open
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FA.Eye,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => _p.ViewWindow.Show(),
            ShowTooltip = () => ImGui.SetTooltip("Open the body view"),
        });
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FA.Cog,
            IconOffset = new Vector2(1.5f, 1f),
            Click = _ => _openSettings = true,
            ShowTooltip = () => ImGui.SetTooltip("How Tailor looks"),
        });
    }

    public override void PreDraw() { using (_p.Cost.Time("fonts and colours")) Theme.Push(_p); }
    public override void PostDraw() => Theme.Pop();

    public override void OnClose()
    {
        // the body view goes with the main window (and comes back with it)
        if (_p.ViewWindow.IsOpen) { _p.ViewWindow.Quiet = true; _p.ViewWindow.IsOpen = false; }
    }

    public override void OnOpen()
    {
        _p.Cost.OpeningFrame = true;
        if (_p.Config.ShowBodyView) _p.ViewWindow.IsOpen = true;
        RefreshWorn();
        if (_bodyMod.Length == 0) _bodyMod = _p.Config.BodyModDir;
    }

    /// <summary>Straps above the waist (0.1.14): a legs piece that reaches onto the upper body follows it there; a top that
    /// reaches down over the hips follows the lower body there.</summary>
    void DrawFollowOtherBody(Session s)
    {
        string slot = s.Edit.Slot;
        if (slot != "Legs" && slot != "Chest") return;
        string label = slot == "Legs" ? "Above the waist, follow the upper body" : "Below the waist, follow the lower body";
        bool on = s.Edit.FollowOtherBody;
        if (Theme.Check(label + "##otherbody", ref on)) { s.Edit.FollowOtherBody = on; s.Changed(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip((slot == "Legs" ? "Straps, high waistbands, belts: wherever this piece lies on your upper body's skin"
                                                : "A long top's hem: wherever this piece lies on your lower body's skin") +
                             ", it takes that skin's weights exactly\n(eased in over 2 cm past the waist), so it moves with your " +
                             (slot == "Legs" ? "waist and back instead of your hips." : "hips and thighs instead of your waist.") +
                             "\nThe skin is the one you're wearing there - the " + (slot == "Legs" ? "top" : "bottoms") + "'s own, YAS and all - so this piece's sliders don't change it.\nNeeds the body you're wearing (My body tab).");
        if (!on) return;
        var other = slot == "Legs" ? "Chest" : "Legs";
        string otherName = other == "Chest" ? "chest" : "legs", ownName = slot == "Chest" ? "chest" : "legs", part = slot == "Legs" ? "upper" : "lower";
        if (_p.Body == null || !_p.Body.SourceSlot.ContainsValue(other) || !_p.Body.SourceSlot.ContainsValue(slot))
            ImGui.TextColored(Theme.Peach, $"Needs your body's {otherName} and {ownName} (My body tab: Use the body I'm wearing).");
        else if (s.Last is { } lr)
            ImGui.TextDisabled(lr.OtherBodyPoints == 0 ? "Nothing of this piece lies past the waist."
                : s.OtherSkinLabel.Length > 0 ? $"{lr.OtherBodyPoints:N0} points follow the {part} body - the skin of {s.OtherSkinLabel}, weights as they are in its mod."
                : $"{lr.OtherBodyPoints:N0} points follow the {part} body (your body's - no {otherName} piece from a mod on you).");
    }

    /// <summary>Pecs (iv_kyokin) on the open piece or the body: then the Chest row is a Pecs slider.</summary>
    bool HasPecs(Session s) => s.Model?.BoneNames.Any(b => b.StartsWith("iv_kyokin", StringComparison.Ordinal)) == true
                              || (_p.Body?.HasBone("iv_kyokin") ?? false);

    // ------------------------------------------------------------------ breast physics on a top (the game's switch, EQP)
    BreastPhysics.State? _bp; string _bpFor = "", _bpNote = ""; bool _bpBusy;

    void DrawBreastPhysics(WornModel item)
    {
        if (Eqp.TopSetId(item.GamePaths) < 0) return;
        if (_bpFor != item.FullPath && !_bpBusy)
        {
            _bpFor = item.FullPath; _bp = null; _bpBusy = true;
            string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
            Task.Run(() =>
            {
                try { var t = _p.EqpTable(); _bp = t == null ? null : BreastPhysics.Read(t, modRoot, item.RelPath, item.GamePaths); }
                catch (Exception e) { _bpNote = "Couldn't read the game's breast physics setting: " + e.Message; }
                finally { _bpBusy = false; }
            });
        }
        if (_bpNote.Length > 0) ImGui.TextColored(_bpNote.StartsWith("Breast physics is") ? Theme.Mint : Theme.Peach, _bpNote);
        if (_bp is not { } bp) return;
        if (!bp.Off)
        {
            // 0.1.15: the other way - a top that shouldn't bounce, at its full size
            bool busyOff = _bpBusy;      // read once: the click sets it before EndDisabled (0.1.19)
            if (busyOff) ImGui.BeginDisabled();
            if (ImGui.SmallButton("Turn breast physics off##bpoff")) SetBreastPhysics(item, false);
            if (busyOff) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("For a stiff top (corset, armour, a snug bra): the breasts don't bounce while you wear it, and keep their size -\n" +
                                 "unlike a low Chest slider, which also stops the top following your bust size.\n" +
                                 $"Adds an EQP edit to \"{bp.Option}\" in {item.ModName} (the game's switches for e{bp.SetId:D4}, 'Disable Breast Physics' on).\n" +
                                 "The file is backed up first (Backups tab). Every outfit using this item in your collection gets it.");
            return;
        }
        ImGui.TextColored(Theme.Peach, $"The game turns breast physics off for this top (item e{bp.SetId:D4}) - it won't bounce, whatever its weights.");
        bool busyOn = _bpBusy;
        if (busyOn) ImGui.BeginDisabled();
        if (ImGui.Button("Turn breast physics on##bp")) SetBreastPhysics(item, true);
        if (busyOn) ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"Adds an EQP edit to \"{bp.Option}\" in {item.ModName}: the game's switches for e{bp.SetId:D4} with\n" +
                             "'Disable Breast Physics' off (the same as doing it in Penumbra's Advanced Editing > Meta Manipulations).\n" +
                             "The file is backed up first (Backups tab). Every outfit using this item in your collection gets it.");
    }

    void SetBreastPhysics(WornModel item, bool on)
    {
        _bpBusy = true; _bpNote = "";
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        Task.Run(() =>
        {
            try
            {
                var t = _p.EqpTable() ?? throw new IOException("the game's equipment table couldn't be read");
                var fix = BreastPhysics.Set(t, modRoot, item.RelPath, item.GamePaths, on);
                string word = on ? "on" : "off";
                if (fix is { } f)
                {
                    if (f.before.Length > 0)
                        _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, new Dictionary<string, byte[]> { [f.file] = f.now },
                                           new Dictionary<string, string> { [f.file] = BackupStore.Sha(f.before) }, $"breast physics turned {word}");
                    else BackupStore.WriteAtomic(Path.Combine(modRoot, f.file), f.now);
                }
                _bp = BreastPhysics.Read(t, modRoot, item.RelPath, item.GamePaths);
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    _p.Penumbra.ReloadMod(item.ModDir);
                    _p.Penumbra.RedrawPlayer();
                    _bpNote = _bp is { } now && now.Off != on ? $"Breast physics is {word} for this top now (saved into {item.ModName})."
                                                              : $"It's still {(on ? "off" : "on")} - another mod may set this item's switches.";
                    _status.Refresh(_worn, _p.Backups, _p.EqpTable(), _p.Penumbra.ModDirectory());
                });
            }
            catch (Exception e) { _bpNote = $"Couldn't turn breast physics {(on ? "on" : "off")}: " + e.Message; }
            finally { _bpBusy = false; }
        });
    }

    /// <summary>The worn list's hover text: what the piece's weights and the backups say.</summary>
    static string StatusTip(WornStatus.Info? st)
    {
        if (st == null) return "\n\nReading the piece...";
        if (st.Yas == null) return "\n\nCouldn't read it: " + st.Error;
        string t = "\n\nYAS already: " + st.Yas.Detail + ".";
        if (st.BreastOff) t += "\nThe game turns breast physics off for this top - open it for the button that turns it on.";
        t += st.Saved is { } e ? $"\nSaved with Tailor {e.Saved:d MMM HH:mm}: {e.Note}"
                             : "\nNot saved with Tailor (or put back with Restore, or changed since).";
        return t;
    }

    /// <summary>0.2.88: closing a piece draws your character again without the preview; read before that's done, the piece is
    /// missing from the list. So it's read once more when your character is back.</summary>
    void RefreshWornSoon(string? openSlot = null) => _p.Framework.RunOnTick(() => { if (_p.Session.Item == null) RefreshWorn(openSlot); }, TimeSpan.FromSeconds(2));

    void RefreshWorn(string? openSlot = null)
    {
        _wornNote = "Looking...";
        var open = _p.Session.Item;
        // Penumbra reads the character from game memory: ask on the game's thread
        _p.Framework.RunOnFrameworkThread(() =>
        {
            if (!_p.Penumbra.Available) { _worn = new(); _wornNote = "Penumbra isn't running (or is too old)."; return; }
            using var _ = _p.Cost.Time("what you wear (Penumbra)");
            var list = _p.Penumbra.WornModels();
            // 0.2.2: while a preview is on, our own file stands in for the open piece - keep it in the list
            if (open != null && !list.Any(w => string.Equals(w.FullPath, open.FullPath, StringComparison.OrdinalIgnoreCase))) list.Add(open);
            _worn = list.OrderBy(w => SlotOrder(w.SlotName)).ThenBy(w => w.ModName, StringComparer.OrdinalIgnoreCase).ToList();
            _status.Refresh(_worn, _p.Backups, _p.EqpTable(), _p.Penumbra.ModDirectory());
            _wornNote = _worn.Count == 0 ? "Nothing from a mod on your character right now." : "";
            // after a change of clothes: the piece now in the slot that was open
            if (openSlot != null) _openNext = _worn.FirstOrDefault(w => w.SlotName == openSlot && _p.Outfit?.Wears(w) != false);
        });
    }

    // ------------------------------------------------------------------ 0.2.2: a change of clothes
    int _seenOutfit = -1, _seenChanges;
    WornModel? _openNext;
    bool _stranded;        // the open piece came off, with edits not saved yet

    void OnOutfitChanged()
    {
        var s = _p.Session;
        // 0.2.91: the game is still loading the new piece right now, so it can be missing from this first look: look once more
        _p.Framework.RunOnTick(() => RefreshWorn(), TimeSpan.FromSeconds(2));
        if (s.Item == null) { _stranded = false; RefreshWorn(); return; }
        if (_p.Outfit?.Wears(s.Item) != false) { _stranded = false; RefreshWorn(); return; }   // still on (or a slot can't tell)
        if (s.Unsaved) { _stranded = true; RefreshWorn(); return; }                           // keep the edits: DrawPiece asks
        MoveOn();
    }

    /// <summary>Closes the open piece and opens whatever is in its slot now.</summary>
    void MoveOn()
    {
        var s = _p.Session;
        string slot = s.Item?.SlotName ?? "";
        _stranded = false;
        s.Close();
        RefreshWorn(slot.Length > 0 ? slot : null);
        RefreshWornSoon(slot.Length > 0 ? slot : null);
    }

    void DrawStranded(Session s)
    {
        if (!_stranded || s.Item == null) return;
        if (_p.Outfit?.Wears(s.Item) != false) { _stranded = false; return; }   // put back on
        Theme.Wrapped(s.Unsaved ? "You're not wearing this anymore, and your changes to it aren't saved yet."
                                : "You're not wearing this anymore.", Theme.Peach);
        if (s.Unsaved)
        {
            if (Theme.SoftButton(Ico.Needle, "Save into mod##stranded")) _confirmSave = true;
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Close, "Drop my changes##stranded")) MoveOn();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Close this piece without saving, and open what you're wearing now in that slot.");
        }
        else if (Theme.SoftButton(Ico.Refresh, "Open what I'm wearing now##stranded")) MoveOn();
        ImGui.Spacing();
    }

    // ------------------------------------------------------------------ the window
    static readonly (string key, string label, Ico icon)[] MainTabs =
    {
        ("dress", "Dress up", Ico.Hanger), ("body", "My body", Ico.Mannequin), ("physics", "Physics", Ico.Jelly), ("size", "Size", Ico.Search), ("backups", "Backups", Ico.Clock),
    };
    string _main = "dress";
    bool _openSettings;

    public override void Draw()
    {
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);    // the folder picker stays inside the game's window
        _dialog.Draw();
        if (_seenOutfit != _p.OutfitVersion) { _seenOutfit = _p.OutfitVersion; OnOutfitChanged(); }
        // 0.2.91: the same item can look different: a mod turned on, swapped onto it, renamed
        if (_p.Changes.Settled is var ch && ch >= 0 && ch != _seenChanges) { _seenChanges = ch; RefreshWorn(); }
        if (_openNext is { } nx) { _openNext = null; if (_p.Session.Item == null) _p.Session.Open(nx, _worn); }
        if (_p.SettingsNote.Length > 0)
        {
            Theme.Wrapped(_p.SettingsNote, Theme.Peach);
            if (ImGui.SmallButton("OK##settingsnote")) _p.SettingsNote = "";
        }
        using (_p.Cost.Time("banner")) DrawBanner();
        using (_p.Cost.Time("body line")) DrawBodyChip();
        using (_p.Cost.Time("older switches")) DrawStrayNotice();
        ImGui.Spacing();
        // the outfit you're wearing is on Dress up; the piece you click is edited beside it, on its own tabs
        if (_selectTab.Length > 0) { _main = _selectTab; _selectTab = ""; }
        var mainTabs = All ? MainTabs : MainTabs.Where(t => t.key != "physics").ToArray();
        if (!mainTabs.Any(t => t.key == _main)) _main = "dress";
        float rowY = ImGui.GetCursorPosY();
        bool all = All;
        if (Theme.PairSwitch("opts", "Simple", "All options", ref all,
                "The everyday controls only.",
                "Also shows hair Parts and Races, fine-tuning for fresh weights, Jiggle extras and the Physics tab."))
        { _p.Config.AllOptions = all; _p.SaveConfig(); }
        ImGui.SetCursorPosY(rowY);
        Theme.Tabs("main", mainTabs, ref _main, Theme.PairSwitchWidth("Simple", "All options"));
        Tab(_main);
        using (_p.Cost.Time("tab " + _main))
            switch (_main)
            {
                case "body": DrawBody(); break;
                case "physics": DrawPhysics(); break;
                case "size": _size.Draw(); break;
                case "backups": DrawBackups(); break;
                default: DrawDressUp(); break;
            }
        // the body view shows the body's physics on the Physics tab and while no piece is open
        _p.View.PhysicsOnly = _tab == "physics" || _p.Session.Item == null;
        DrawSettings();
    }

    /// <summary>The little settings pop-up behind the cog at the top of the window: how Tailor looks.</summary>
    void DrawSettings()
    {
        if (_openSettings) { ImGui.OpenPopup("##tailorlook"); _openSettings = false; }
        if (!ImGui.BeginPopup("##tailorlook")) return;
        Theme.IconText(Ico.Cog, "How Tailor looks", null, Theme.Cream);
        ImGui.Spacing();
        bool font = _p.Config.CuteFont;
        if (Theme.Check("Rounded font", ref font)) { _p.Config.CuteFont = font; _p.SaveConfig(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tailor's own soft, rounded letters. Off: the font the rest of Dalamud uses.");
        bool tw = _p.Config.Twinkle;
        if (Theme.Check("Twinkling stars", ref tw)) { _p.Config.Twinkle = tw; _p.SaveConfig(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The stars in the banner and behind your outfit slowly twinkle. Off: they hold still.");
        ImGui.Spacing();
        ImGui.TextDisabled("Fonts: Nunito and Fredoka (SIL Open Font License).");
        ImGui.EndPopup();
    }

    /// <summary>Where a piece is edited first: clothes on Jiggle (YAS), hair and hats on Hair / Hats, the rest on Edits.</summary>
    static string TabFor(string slot) => slot switch
    {
        "Chest" or "Legs" or "Hands" or "Feet" or "Body" => "jiggle",
        "Hair" or "Head" => "hair",
        _ => "edits",
    };

    string _tab = "";
    void Tab(string t)
    {
        if (t == _tab) return;
        _tab = t;
    }

    /// <summary>The banner: a strip of night sky with a sleepy moon and a thread stitched from star to star (a picture from
    /// art/), stars that twinkle, and the name in big rounded letters.</summary>
    // ------------------------------------------------------------------ switches older builds saved in the wrong file (0.2.0)
    List<(string dir, string name, int n)> _stray = new();
    bool _strayBusy, _strayScanned;
    string _strayNote = "";

    /// <summary>Builds before 0.2.0 saved the chest's physics switch (and hat switches, hair skeleton edits) into a
    /// default_mod.json - a file a current Penumbra no longer opens, so they never counted. Finds the mods that have such
    /// edits waiting.</summary>
    void ScanStray()
    {
        _strayScanned = true;
        string modDir = _p.Penumbra.ModDirectory();
        if (modDir.Length == 0 || !Directory.Exists(modDir)) return;
        var names = _p.Penumbra.ModList();
        _strayBusy = true;
        Task.Run(() =>
        {
            var found = new List<(string, string, int)>();
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(modDir))
                {
                    if (!File.Exists(Path.Combine(dir, ModOptions.DefaultFile))) continue;
                    int n = StraySwitches.Waiting(dir).Count;
                    string d = Path.GetFileName(dir);
                    if (n > 0) found.Add((d, names.TryGetValue(d, out var nm) && nm.Length > 0 ? nm : d, n));
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't look for switches saved by older builds"); }
            _p.Framework.RunOnFrameworkThread(() => { _stray = found; _strayBusy = false; });
        });
    }

    void FixStray()
    {
        string modDir = _p.Penumbra.ModDirectory();
        var todo = _stray.ToList();
        _strayBusy = true; _strayNote = "";
        Task.Run(() =>
        {
            int done = 0; var failed = new List<string>(); var reload = new List<string>();
            foreach (var (dir, name, _) in todo)
            {
                try
                {
                    string root = Path.Combine(modDir, dir);
                    if (StraySwitches.Fix(root) is not { } f) continue;
                    _p.Backups.SaveSet(root, dir, name, new Dictionary<string, byte[]> { [ModOptions.MetaFile] = f.now },
                                       new Dictionary<string, string> { [ModOptions.MetaFile] = BackupStore.Sha(f.before) }, "switches an older build saved where Penumbra doesn't look, moved into the mod");
                    done++; reload.Add(dir);
                }
                catch (Exception e) { failed.Add(name); Plugin.Log.Warning(e, $"Tailor: couldn't move the switches of {name}"); }
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                foreach (var d in reload) _p.Penumbra.ReloadMod(d);
                if (reload.Count > 0) _p.Penumbra.RedrawPlayer();
                _strayNote = failed.Count == 0 ? $"Done - {done} mod{(done == 1 ? "" : "s")} put right (each has a backup on the Backups tab)."
                                               : $"{done} put right; couldn't change: {string.Join(", ", failed.Take(4))}.";
                _strayBusy = false;
                ScanStray();
            });
        });
    }

    void DrawStrayNotice()
    {
        if (!_strayScanned && _p.Penumbra.Available) ScanStray();
        if (_stray.Count == 0 && _strayNote.Length == 0) return;
        if (_stray.Count > 0)
        {
            Theme.Wrapped($"{_stray.Count} mod{(_stray.Count == 1 ? " has" : "s have")} switches an older Tailor saved where your Penumbra no longer looks (chest physics, hat switches) - " +
                          "so they never took effect: " + string.Join(", ", _stray.Take(3).Select(x => x.name)) + (_stray.Count > 3 ? $" and {_stray.Count - 3} more." : "."), Theme.Peach);
            if (_strayBusy) ImGui.TextDisabled("Working...");
            else if (Theme.SoftButton(Ico.Wand, "Put them right")) FixStray();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Moves those switches into each mod's own options (its meta.json), with a backup.\nNothing is deleted: the old file stays where it is, Penumbra ignores it.\n\n" + string.Join("\n", _stray.Take(20).Select(x => $"{x.name} ({x.n})")));
        }
        if (_strayNote.Length > 0) Theme.Wrapped(_strayNote, Theme.Mint);
    }

    void DrawBanner()
    {
        var dl = ImGui.GetWindowDrawList();
        var p0 = ImGui.GetCursorScreenPos();
        float w = ImGui.GetContentRegionAvail().X, h = 76 * S, round = 14 * S;
        var p1 = p0 + new Vector2(w, h);
        uint white = ImGui.GetColorU32(new Vector4(1, 1, 1, 1));
        // the picture keeps its shape on the right; the plain sky to its left stretches with the window
        float full = h * Art.BannerAspect * (1f - Art.BannerSplit), artW = MathF.Min(w, full);
        if (Art.Banner is { } art)
        {
            float x = MathF.Round(p1.X - artW);
            float u0 = 1f - artW / full * (1f - Art.BannerSplit);
            bool left = x > p0.X + 1;
            if (left) dl.AddImageRounded(art.Handle, p0, new Vector2(x, p1.Y), new Vector2(0, 0), new Vector2(Art.BannerSplit, 1), white, round, ImDrawFlags.RoundCornersLeft);
            dl.AddImageRounded(art.Handle, new Vector2(x, p0.Y), p1, new Vector2(u0, 0), new Vector2(1, 1), white, round, left ? ImDrawFlags.RoundCornersRight : ImDrawFlags.RoundCornersAll);
        }
        else dl.AddRectFilled(p0, p1, Theme.U(Theme.Rgb(0x35298A)), round);
        // stars over the plain part of the sky only (the picture has its own, kept clear of the seam)
        float plain = MathF.Min(p0.X + w * 0.58f, p1.X - artW - 6 * S);
        if (plain > p0.X + 190 * S)
        {
            dl.PushClipRect(p0 + new Vector2(4 * S, 2 * S), new Vector2(plain, p1.Y - 2 * S), true);
            Theme.Twinkles(dl, new Vector2(p0.X + 150 * S, p0.Y + 6 * S), new Vector2(plain - 8 * S, p1.Y - 8 * S), 9, 11, 13f, 0.95f, _p.Config.Twinkle);
            dl.PopClipRect();
        }
        // the name
        const string title = "Tailor";
        float pad = 18 * S;
        ImGui.SetCursorScreenPos(p0 + new Vector2(pad, 5 * S));
        using (_p.TitleFont.Push())
        {
            var tp = ImGui.GetCursorScreenPos();
            dl.AddText(tp + new Vector2(2, 3) * S, Theme.U(Theme.Rgb(0x120E3A, 0.6f)), title);
            ImGui.TextColored(Theme.Rgb(0xFFFFFF), title);
            var tmax = ImGui.GetItemRectMax();
            Art.DrawAt(dl, Ico.Star, new Vector2(tmax.X + 14 * S, tp.Y + 13 * S), 18 * S);
        }
        ImGui.SetCursorScreenPos(new Vector2(p0.X + pad, p1.Y - ImGui.GetTextLineHeight() - 9 * S));
        ImGui.TextColored(Theme.Rgb(0xE4DCFF), "fit, fix and style everything you wear");
        ImGui.SetCursorScreenPos(new Vector2(p0.X, p1.Y + 6 * S));
        ImGui.Dummy(new Vector2(w, 0));
    }

    /// <summary>The body the jiggle comes from: a green tick when it's ready, a nudge when it isn't.</summary>
    void DrawBodyChip()
    {
        if (_p.BodyLoading) { Theme.IconText(Ico.Refresh, "Finding your body...", null, Theme.Muted); return; }
        if (_p.Body != null)
        {
            Theme.IconText(Ico.Check, Theme.Fit("Body: " + _p.BodyStatus, ImGui.GetContentRegionAvail().X - 34 * S), null, Theme.Cream);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(_p.BodyStatus + "\nThe body YAS jiggle and copied weights come from (My body tab).");
            return;
        }
        Theme.IconText(Ico.Warn, "No body yet -", null, Theme.Peach);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(_p.BodyStatus);
        ImGui.SameLine(0, 6 * S);
        if (ImGui.SmallButton("Use the body I'm wearing##chip") && !_p.BodyLoading) UseWornBody();
        ImGui.SameLine(0, 8 * S);
        ImGui.TextDisabled("YAS and copying weights need one. Moving and scaling work without.");
    }

    void UseWornBody()
    {
        _p.Config.BodyWorn = true;
        _p.SaveConfig();
        _p.LoadBody(_p.Session.Item?.Race ?? "");
        _p.Physics.Load();
    }

    // ------------------------------------------------------------------ Dress up: your outfit + the piece
    void DrawDressUp()
    {
        float left = 256 * S;
        if (ImGui.BeginChild("##outfit", new Vector2(left, 0), true)) using (_p.Cost.Time("outfit list")) DrawOutfit();
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##editor", new Vector2(0, 0), false))
        {
            if (_p.Session.Item == null) DrawEmpty(); else using (_p.Cost.Time("open piece (all)")) DrawPiece();
        }
        ImGui.EndChild();
        DrawPicker();
        DrawToggles();
    }

    static int SlotOrder(string slot) => slot switch
    {
        "Chest" => 0, "Legs" => 1, "Hands" => 2, "Feet" => 3, "Body" => 4,
        "Hair" => 10, "Head" => 11,
        "Earrings" => 20, "Necklace" => 21, "Bracelets" => 22, "Ring" => 23,
        "Face" => 30, "Ears" => 31, "Tail" => 32, _ => 40,
    };

    static string GroupOf(string slot) => SlotOrder(slot) switch { < 10 => "Clothes", < 20 => "Hair & hats", < 30 => "Accessories", _ => "And the rest" };

    static Ico SlotIcon(string slot) => slot switch
    {
        "Chest" => Ico.Top, "Legs" => Ico.Bottoms, "Hands" => Ico.Gloves, "Feet" => Ico.Shoes, "Body" => Ico.Dress,
        "Head" => Ico.Hat, "Hair" => Ico.Hair,
        "Earrings" => Ico.Earring, "Necklace" => Ico.Necklace, "Bracelets" => Ico.Bracelet, "Ring" => Ico.Ring,
        "Face" => Ico.Face, "Ears" => Ico.Ears, "Tail" => Ico.Tail,
        _ => Ico.Misc,
    };

    void DrawOutfit()
    {
        // a few faint stars behind the list
        var wp = ImGui.GetWindowPos();
        Theme.Twinkles(ImGui.GetWindowDrawList(), wp + new Vector2(10 * S, 40 * S), wp + ImGui.GetWindowSize() - new Vector2(10 * S, 70 * S), 7, 5, 13f, 0.16f, _p.Config.Twinkle);
        ImGui.AlignTextToFramePadding();
        Theme.IconText(Ico.Hanger, "Your outfit", null, Theme.Cream);
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight()));
        if (Theme.IconOnly("refresh", Ico.Refresh)) { RefreshWorn(); StartToggleScan(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Refresh: look again at what you're wearing.");
        if (_wornNote.Length > 0) Theme.Wrapped(_wornNote, Theme.Muted);
        DrawProjects();
        // the pieces scroll; the two tools stay at the bottom
        float tools = ImGui.GetFrameHeightWithSpacing() * (ShowToggleFix ? 2 : 1) + 8 * S;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        if (ImGui.BeginChild("##cards", new Vector2(0, -tools), false))
        {
            string group = "";
            foreach (var w in _worn)
            {
                string g = GroupOf(w.SlotName);
                if (g != group)
                {
                    if (group.Length > 0) ImGui.Spacing();
                    ImGui.TextDisabled(g);
                    group = g;
                }
                DrawCard(w);
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.Separator();
        if (Theme.SoftButton(Ico.Folder, "Open from any mod")) { _pickOpenRequest = true; _pickForMerge = false; _pickNote = ""; LoadModList(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Any installed Penumbra mod, on or off - pick a mod, then one of its models.\n" +
                                                    "For mods you can't have on together (piercing packs that replace the same thing).\n" +
                                                    "It saves into that mod as usual. The live preview shows it on you only if you wear what it replaces.");
        // 0.2.5: the button shows only when the background look-through found mods whose toggles clash
        if (!_tgScannedOnce) { _tgScannedOnce = true; StartToggleScan(); }
        if (ShowToggleFix)
        {
            if (Theme.SoftButton(Ico.Toggle, "Fix piercing toggles")) { _tgOpenRequest = true; _tgDone = ""; _tgConfirm = null; StartToggleScan(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{_tgRows.Count} mod(s) have piercing toggles with the same names as another mod's,\nso ticking one switches the other. This gives them their own names.");
        }
    }

    /// <summary>One piece you're wearing, as a little patch: its sticker, its slot, its mod, and tags for YAS / saved / a top
    /// that can't bounce. The open one is sewn on with gold stitches.</summary>
    void DrawCard(WornModel w)
    {
        var s = _p.Session;
        var st = _status.Get(w);
        bool isOpen = s.Item != null && string.Equals(s.Item.FullPath, w.FullPath, StringComparison.OrdinalIgnoreCase);
        var pos = ImGui.GetCursorScreenPos();
        float cw = ImGui.GetContentRegionAvail().X;
        float line = ImGui.GetTextLineHeight();
        float ch = line * 2 + 16 * S;
        // the card draws its own background (rounded), so the selectable's square one is hidden
        ImGui.PushStyleColor(ImGuiCol.Header, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Vector4.Zero);
        if (ImGui.Selectable("##card" + w.FullPath, isOpen, ImGuiSelectableFlags.None, new Vector2(cw, ch)) && !isOpen) OpenPiece(w);
        ImGui.PopStyleColor(3);
        bool hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetTooltip(w.Label + "\n" + string.Join("\n", w.GamePaths) + "\n" + w.RelPath + StatusTip(st));
        var dl = ImGui.GetWindowDrawList();
        var max = pos + new Vector2(cw, ch);
        var bg = isOpen ? Theme.A(Theme.Accent, 0.42f) : hovered ? Theme.A(Theme.Bright, 0.17f) : Theme.A(Theme.Bright, 0.07f);
        dl.AddRectFilled(pos, max, Theme.U(bg), 11 * S);
        if (isOpen) Theme.StitchBox(dl, pos, max, Theme.U(Theme.Gold), 3.5f, 8f);
        // its sticker, on a soft round patch (a little bigger under the mouse)
        float isz = MathF.Round(ImGui.GetFontSize() * (hovered || isOpen ? 1.75f : 1.6f));
        var centre = new Vector2(pos.X + 10 * S + ImGui.GetFontSize() * 0.9f, pos.Y + ch / 2);
        dl.AddCircleFilled(centre, ImGui.GetFontSize() * 1.05f, Theme.U(Theme.A(Theme.Night, isOpen ? 0.55f : 0.45f)));
        Art.DrawAt(dl, SlotIcon(w.SlotName), centre, isz);
        float tx = 10 * S + ImGui.GetFontSize() * 1.95f + 10 * S;
        // tags on the right
        float right = pos.X + cw - 9 * S;
        void Tag(string text, Vector4 tagBg, Vector4 fg)
        {
            right -= Theme.PillWidth(text);
            Theme.Pill(dl, new Vector2(right, pos.Y + 8 * S), text, tagBg, fg);
            right -= 4 * S;
        }
        if (st?.Saved != null) Tag("saved", Theme.A(Theme.Bright, 0.35f), Theme.Cream);
        if (st?.Yas is { Has: true }) Tag("YAS", Theme.A(Theme.Mint, 0.9f), Theme.Night);
        if (st?.BreastOff == true) Tag("still", Theme.A(Theme.Peach, 0.9f), Theme.Night);
        float maxW = right - (pos.X + tx) - 2 * S;
        dl.AddText(pos + new Vector2(tx, 8 * S), Theme.U(Theme.Cream), Theme.Fit(w.SlotName, Math.Max(20, maxW)));
        dl.AddText(pos + new Vector2(tx, 8 * S + line + 2 * S), Theme.U(Theme.Muted), Theme.Fit(w.ModName, cw - tx - 10 * S));
        ImGui.Dummy(new Vector2(0, 3 * S));
    }

    void DrawEmpty()
    {
        if (_p.Session.Error.Length > 0) Theme.IconText(Ico.Warn, _p.Session.Error, null, Theme.Rose);
        ImGui.Dummy(new Vector2(0, 14 * S));
        float w = ImGui.GetContentRegionAvail().X;
        var dl = ImGui.GetWindowDrawList();
        // the little star tailor
        float art = MathF.Round(150 * S);
        var at = ImGui.GetCursorScreenPos() + new Vector2((w - art) / 2, 0);
        Theme.Twinkles(dl, at - new Vector2(110 * S, 0), at + new Vector2(art + 110 * S, art), 8, 23, 14f, 0.5f, _p.Config.Twinkle);
        if (Art.Mascot is { } mascot) dl.AddImage(mascot.Handle, at, at + new Vector2(art));
        else Art.DrawAt(dl, Ico.Scissors, at + new Vector2(art / 2), art * 0.5f);
        ImGui.Dummy(new Vector2(0, art + 8 * S));
        Centered("Pick a piece on the left to work on it.", Theme.Cream);
        Centered("It changes live on your character - nothing is saved until you press Save into mod.", Theme.Muted);
        ImGui.Dummy(new Vector2(0, 12 * S));
        float bw = Math.Min(540 * S, w - 20 * S);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (w - bw) / 2);
        if (ImGui.BeginChild("##steps", new Vector2(bw, 176 * S), true))
        {
            Step(1, "Wear the outfit in Penumbra (with your YAS body and skeleton, for jiggle).");
            Step(2, "Click a piece: clothes open on Jiggle, hair and hats on Hair / Hats, everything else on Edits.");
            Step(3, "Change it - move, resize, add YAS, refit, give hair its sway. You see it on you a moment later.");
            Step(4, "Happy? Save into mod. The file as it was goes to Backups first.");
        }
        ImGui.EndChild();
        ImGui.Dummy(new Vector2(0, 8 * S));
        float vw = Theme.ButtonWidth("Open body view");
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (w - vw) / 2));
        ViewButton();
    }

    static void Centered(string text, Vector4 color)
    {
        float w = ImGui.GetContentRegionAvail().X, tw = ImGui.CalcTextSize(text).X;
        if (tw > w) { Theme.Wrapped(text, color); return; }
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (w - tw) / 2));
        ImGui.TextColored(color, text);
    }

    /// <summary>A numbered step: its number on a little gold star.</summary>
    static void Step(int n, string text)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        float lh = ImGui.GetTextLineHeight(), sz = MathF.Round(lh * 1.5f);
        var c = p + new Vector2(sz / 2, lh / 2);
        Art.DrawAt(dl, Ico.Star, c, sz);
        var num = n.ToString();
        var ns = ImGui.CalcTextSize(num);
        dl.AddText(c - ns / 2 + new Vector2(0, 1 * S), Theme.U(Theme.Rgb(0x5A3B0A)), num);
        ImGui.SetCursorScreenPos(p + new Vector2(sz + 8 * S, 0));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        ImGui.TextWrapped(text);
        ImGui.PopTextWrapPos();
        ImGui.Dummy(new Vector2(0, 3 * S));
    }

    // ------------------------------------------------------------------ 0.2.41: active projects
    List<Core.Project> _projects = new();
    long _projectsAt = -10000;
    System.Threading.Tasks.Task<List<Core.Project>>? _projectsTask;     // 0.2.61: read off the game's frame
    readonly PickPreview _pickPic = new();
    bool _showPickPic = true;
    string _histFor = "";
    List<(DateTime when, string file, string note)> _hist = new();

    void DrawProjects()
    {
        var s = _p.Session;
        if (_projectsTask is { IsCompleted: true } pt) { if (pt.IsCompletedSuccessfully) _projects = pt.Result; _projectsTask = null; }
        if (_projectsTask == null && Environment.TickCount64 - _projectsAt > 3000)
        {
            var store = s.Projects;
            _projectsAt = Environment.TickCount64;
            _projectsTask = System.Threading.Tasks.Task.Run(() => store.All());
        }
        if (_projects.Count == 0) return;
        ImGui.SetNextItemOpen(true, ImGuiCond.Once);
        if (!ImGui.TreeNode($"Projects ({_projects.Count})###projs")) return;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Work on a piece is kept here a moment after each change - closing it, a new Tailor, or the game closing doesn't lose it.");
        Core.Project? open = null; string? drop = null;
        foreach (var pr in _projects.Take(8))
        {
            ImGui.PushID(pr.Id);
            bool isOpen = s.Item != null && Core.Project.KeyOf(s.Item.ModDir, s.Item.RelPath) == pr.Key;
            if (ImGui.SmallButton(isOpen ? "Open now" : "Open")) open = pr;
            ImGui.SameLine();
            ImGui.TextColored(isOpen ? Theme.Gold : Theme.Cream, pr.ModName.Length > 26 ? pr.ModName[..25] + "..." : pr.ModName);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{pr.Label}\n{pr.Summary}\nLast change {pr.Changed.ToLocalTime():d MMM HH:mm}" +
                                 (pr.SavedTo is { } st ? $"\nSaved as \"{pr.SavedWhere}\" {st.ToLocalTime():d MMM HH:mm}" : "\nNot saved into a mod yet"));
            ImGui.SameLine();
            ImGui.TextDisabled($"{pr.Changed.ToLocalTime():HH:mm}" + (pr.SavedTo != null ? " saved" : ""));
            ImGui.SameLine();
            bool showH = _histFor == pr.Id;
            if (ImGui.SmallButton(showH ? "earlier v" : "earlier >")) { _histFor = showH ? "" : pr.Id; _hist = showH ? new() : s.Projects.History(pr.Id); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Earlier copies of this work: one a minute while you work, and one right before Clear or Reset.");
            ImGui.SameLine();
            if (ImGui.SmallButton("x")) drop = pr.Id;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Forget this project (the mods aren't touched; its earlier copies stay a while).");
            if (showH)
            {
                ImGui.Indent();
                if (_hist.Count == 0) ImGui.TextDisabled("No earlier copies yet.");
                foreach (var (when, file, note) in _hist.Take(15))
                {
                    ImGui.PushID(file);
                    if (ImGui.SmallButton("Open this one") && s.Projects.ReadFile(file) is { } old) open = old;
                    ImGui.SameLine();
                    ImGui.TextDisabled($"{when.ToLocalTime():d MMM HH:mm:ss}  {note}");
                    ImGui.PopID();
                }
                ImGui.Unindent();
            }
            ImGui.PopID();
        }
        if (_projects.Count > 8) ImGui.TextDisabled($"and {_projects.Count - 8} older");
        if (s.ProjectNote.Length > 0 && s.Item == null) Theme.Wrapped(s.ProjectNote, Theme.Peach);
        ImGui.TreePop();
        if (drop != null) { s.Projects.Remove(drop); _projectsAt = -10000; }
        if (open != null && (open.FromHistory || !(s.Item != null && Core.Project.KeyOf(s.Item.ModDir, s.Item.RelPath) == open.Key && s.ProjectWaiting == null)))
        {
            s.OpenProject(open, _worn);
            _bp = null; _bpFor = ""; _bpNote = ""; _piece = -1;
        }
    }

    // 0.2.72: the file is read and taken apart off the game's frame (20-40 ms on a click before), then opened
    string _opening = "";
    void OpenPiece(WornModel w)
    {
        if (_opening == w.FullPath) return;
        _opening = w.FullPath;
        Task.Run(() =>
        {
            Session.PreRead? pre = null;
            try { pre = Session.Read(w.FullPath); } catch { }      // (Open reads it again and says what went wrong)
            _p.Framework.RunOnFrameworkThread(() => { if (_opening != w.FullPath) return; _opening = ""; OpenPieceNow(w, pre); });
        });
    }

    bool _exporting;
    string _exportNote = "";
    void ExportPmp(WornModel item)
    {
        string src = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        var bad = Path.GetInvalidFileNameChars();
        string name = new string(item.ModName.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        _dialog.SaveFileDialog("Export the mod as a .pmp", ".pmp", name.Length > 0 ? name : "mod", ".pmp", (ok, path) =>
        {
            if (!ok || string.IsNullOrEmpty(path)) return;
            if (!path.EndsWith(".pmp", StringComparison.OrdinalIgnoreCase)) path += ".pmp";
            _exporting = true; _exportNote = "";
            Task.Run(() =>
            {
                string note;
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    System.IO.Compression.ZipFile.CreateFromDirectory(src, path, System.IO.Compression.CompressionLevel.Optimal, false);
                    note = $"Packed {item.ModName} into {path} ({new FileInfo(path).Length / 1048576.0:0.0} MiB).";
                }
                catch (Exception e) { note = "Couldn't pack it: " + e.Message; }
                _p.Framework.RunOnFrameworkThread(() => { _exporting = false; _exportNote = note; });
            });
        }, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads", true);
    }

    void OpenPieceNow(WornModel w, Session.PreRead? pre)
    {
        var s = _p.Session;
        s.Open(w, _worn, pre);
        _bp = null; _bpFor = ""; _bpNote = "";
        _piece = -1;
        if (s.Item != null)
        {
            _selectSub = TabFor(s.Item.SlotName);
            _hairTabPending = s.Item.SlotName == "Hair";
            _p.View.PieceOpened(s.Item.SlotName);
            if (BodyView.CharSpaceSlot(s.Item.SlotName) && !_p.Donors.Loading) _p.Donors.Load();
        }
    }

    // ------------------------------------------------------------------ open from any mod (0.1.18; its button is in the outfit panel)
    void LoadModList()
    {
        var names = _p.Penumbra.ModList();
        _pickMods = names.Select(kv => (kv.Key, kv.Value.Length > 0 ? kv.Value : kv.Key)).OrderBy(x => x.Item2, StringComparer.OrdinalIgnoreCase).ToList();
        if (_pickMods.Count == 0) _pickNote = _p.Penumbra.Available ? "Penumbra lists no mods." : "Penumbra isn't running (or is too old).";
    }

    void LoadModModels(string dir)
    {
        _pickMod = dir; _pickModels = new(); _pickBusy = true; _pickNote = "";
        string root = Path.Combine(_p.Penumbra.ModDirectory(), dir);
        Task.Run(() =>
        {
            List<ModModel> list; string note = "";
            try { list = ModModels.List(root); if (list.Count == 0) note = "No models in this mod's options."; }
            catch (Exception e) { list = new(); note = "Couldn't read the mod: " + e.Message; }
            _p.Framework.RunOnFrameworkThread(() => { if (_pickMod != dir) return; _pickModels = list; _pickNote = note; _pickBusy = false; });
        });
    }

    void DrawPicker()
    {
        if (_pickOpenRequest) { ImGui.OpenPopup("Open from any mod"); _pickOpenRequest = false; }
        bool open = true;
        ImGui.SetNextWindowSize(new Vector2(760, 520), ImGuiCond.FirstUseEver);
        if (!ImGui.BeginPopupModal("Open from any mod", ref open, ImGuiWindowFlags.None)) return;
        ImGui.TextWrapped(_pickForMerge ? "Pick a mod (on or off), then the model whose pieces you want to add to the open piece."
                                        : "Pick a mod (on or off), then the model to open. Edits save into that mod, with a backup, as usual.");
        float h = ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 1.6f;
        if (ImGui.BeginTable("##pick", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV, new Vector2(0, Math.Max(200, h))))
        {
            ImGui.TableSetupColumn("Mods", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("Models", ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##pickf", "Search mods...", ref _pickFilter, 128);
            if (ImGui.BeginChild("##pickmods", new Vector2(0, 0), false))
            {
                foreach (var (dir, name) in _pickMods)
                {
                    if (_pickFilter.Length > 0 && name.IndexOf(_pickFilter, StringComparison.OrdinalIgnoreCase) < 0 && dir.IndexOf(_pickFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (ImGui.Selectable($"{name}##pm{dir}", _pickMod == dir)) LoadModModels(dir);
                    if (ImGui.IsItemHovered() && name != dir) ImGui.SetTooltip(dir);
                }
            }
            ImGui.EndChild();
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##pickmf", "Search models (file, option, slot)...", ref _pickModFilter, 128);
            if (ImGui.BeginChild("##pickmodels", new Vector2(0, 0), false))
            {
                if (_pickBusy) ImGui.TextDisabled("Reading the mod...");
                else if (_pickNote.Length > 0) ImGui.TextWrapped(_pickNote);
                foreach (var m in _pickModels)
                {
                    string label = $"{m.Slot} - {Path.GetFileName(m.RelPath)}";
                    string opts = string.Join(", ", m.Options.Take(3)) + (m.Options.Count > 3 ? $" +{m.Options.Count - 3}" : "");
                    if (_pickModFilter.Length > 0 && $"{label} {opts} {m.RelPath}".IndexOf(_pickModFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (ImGui.Selectable($"{label}  ({opts})##pmm{m.RelPath}"))
                    {
                        var dir = _pickMod;
                        if (_pickForMerge)
                        {
                            _p.Session.LoadMergeFrom(dir, _pickMods.FirstOrDefault(x => x.dir == dir).name ?? dir, m);
                            ImGui.CloseCurrentPopup();
                            continue;
                        }
                        var w = new WornModel
                        {
                            FullPath = Path.GetFullPath(Path.Combine(_p.Penumbra.ModDirectory(), dir, m.RelPath.Replace('/', Path.DirectorySeparatorChar))),
                            ModDir = dir, ModName = _pickMods.FirstOrDefault(x => x.dir == dir).name ?? dir,
                            RelPath = m.RelPath.Replace('/', '\\'), GamePaths = m.GamePaths.ToList(),
                        };
                        OpenPieceNow(w, null);
                        if (_p.Session.Item != null) ImGui.CloseCurrentPopup();
                        else _pickNote = _p.Session.Error;
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", m.GamePaths) + "\n" + m.RelPath + "\nIn: " + string.Join(", ", m.Options));
                }
            }
            ImGui.EndChild();
            ImGui.EndTable();
        }
        if (ImGui.Button("Close##pick")) ImGui.CloseCurrentPopup();
        ImGui.SameLine();
        if (ImGui.Button("Look again##pick")) { LoadModList(); if (_pickMod.Length > 0) LoadModModels(_pickMod); }
        ImGui.EndPopup();
    }

    // ------------------------------------------------------------------ the open piece
    DateTime? _seenSave;
    string _sub = "";
    (WornModel? item, string sub) _viewTab;                // the piece and tab the body view was last set for

    void DrawPiece()
    {
        var s = _p.Session;
        var item = s.Item!;
        if (s.SavedAt != _seenSave)
        {
            // just saved: the tags in the list (YAS, saved) read the file again
            _seenSave = s.SavedAt;
            if (s.SavedAt != null) _status.Refresh(_worn, _p.Backups, _p.EqpTable(), _p.Penumbra.ModDirectory());
        }
        string slot = item.SlotName;
        bool clothes = SlotOrder(slot) < 10, hairy = slot is "Hair" or "Head";
        // header: its sticker, slot, mod
        float isz = MathF.Round(ImGui.GetFontSize() * 2.3f);
        var dl = ImGui.GetWindowDrawList();
        var hp = ImGui.GetCursorScreenPos();
        dl.AddCircleFilled(hp + new Vector2(isz / 2 + 2 * S, isz / 2), isz * 0.62f, Theme.U(Theme.A(Theme.Accent, 0.28f)));
        Art.Draw(dl, SlotIcon(slot), hp + new Vector2(2 * S, 0), isz);
        ImGui.SetCursorScreenPos(hp + new Vector2(isz + 14 * S, 2 * S));
        ImGui.BeginGroup();
        ImGui.TextColored(Theme.Cream, slot);
        ImGui.SameLine();
        ImGui.TextColored(Theme.Gold, "from");
        ImGui.SameLine();
        ImGui.TextColored(Theme.Cream, item.ModName);
        if (slot != "Hair" && _status.Get(item) is { Yas: { } yi } sti)
        {
            string done = yi.Has ? "Already YAS: " + yi.AreaList + "." : "No YAS weights yet.";
            if (sti.Saved is { } se) done += $"  Saved with Tailor {se.Saved:d MMM HH:mm}.";
            ImGui.TextColored(yi.Has || sti.Saved != null ? Theme.Mint : Theme.Muted, done);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(StatusTip(sti).TrimStart('\n') + "\n(as the file was when you opened it)\n\n" + item.RelPath);
        }
        else ImGui.TextDisabled(item.RelPath);
        ImGui.EndGroup();
        ImGui.Dummy(new Vector2(0, 2 * S));
        // 0.2.41: work kept on this piece from before
        if (s.ProjectWaiting is { } pw)
        {
            Theme.Wrapped($"You have work on this piece from {pw.Changed.ToLocalTime():d MMM HH:mm}: {pw.Summary}." +
                          (pw.SavedTo != null ? $" (Saved as \"{pw.SavedWhere}\".)" : "") + " Changes aren't kept until you choose.", Theme.Gold);
            if (Theme.SoftButton(Ico.Star, "Pick it up##pjup")) s.PickUpWaiting(true);
            ImGui.SameLine();
            if (ImGui.SmallButton("Start fresh##pjnew")) s.PickUpWaiting(false);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your next change starts this piece's project again (the old one is replaced).");
        }
        if (s.ProjectNote.Length > 0) Theme.Wrapped(s.ProjectNote, s.ProjectNote.StartsWith("Picked") ? Theme.Mint : Theme.Peach);
        if (!hairy && _p.Body != null && !_p.BodyLoading && item.Race.Length > 0 && _p.BodyRaces.Count > 0 && !_p.BodyRaces.Contains(item.Race))
            Theme.Wrapped($"This piece is for {item.Race}; the body is {string.Join("/", _p.BodyRaces)} - weights may land off.", Theme.Peach);
        // live preview, compare, body view, close
        bool live = _p.Config.LivePreview;
        if (Theme.Check("Live preview", ref live)) { _p.Config.LivePreview = live; _p.SaveConfig(); if (live) s.Changed(); else { _p.Penumbra.StopPreview(); _p.Penumbra.RedrawPlayer(); } }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every change shows on your character a moment later (a temporary Penumbra mod - nothing is written).");
        Theme.Flow(Theme.ButtonWidth("Show original"));
        if (Theme.SoftButton(s.ShowingOriginal ? Ico.Eye : Ico.EyeOff, s.ShowingOriginal ? "Show edited" : "Show original")) s.ToggleOriginal();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Flip between the piece as it is in the mod and your edit, to compare.");
        Theme.Flow(Theme.ButtonWidth("Open body view"));
        ViewButton();
        Theme.Flow(Theme.ButtonWidth("Close piece"));
        if (Theme.SoftButton(Ico.Close, "Close piece")) { s.Close(); _stranded = false; RefreshWorn(); RefreshWornSoon(); return; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Close the piece. Anything not saved is thrown away.");
        DrawWearHair(s);
        ImGui.Spacing();
        DrawStranded(s);

        // its tabs: the one this kind of piece is usually edited on comes first
        var tabs = new List<(string key, string label, Ico icon)>();
        if (hairy) tabs.Add(("hair", "Hair / Hats", slot == "Hair" ? Ico.Hair : Ico.Hat));
        if (slot == "Hair" || s.IsGear) tabs.Add(("mashup", "Mashup", Ico.Scissors));      // 0.2.43: clothing too
        if (clothes) tabs.Add(("jiggle", "Jiggle", Ico.Jelly));
        if (slot is "Chest" or "Legs" || Session.AccessorySlots.Contains(slot)) tabs.Add(("refit", "Refit", Ico.Tape));      // 0.2.94: accessories too
        tabs.Add(("edits", "Edits", Ico.Move));
        if (!clothes && slot != "Hair") tabs.Add(("jiggle", "Jiggle", Ico.Jelly));
        if (_selectSub.Length > 0) { _sub = _selectSub; _selectSub = ""; }
        if (!tabs.Any(t => t.key == _sub)) _sub = tabs[0].key;
        Theme.Tabs("piece", tabs, ref _sub);
        if (!ReferenceEquals(_viewTab.item, item) || _viewTab.sub != _sub) { _viewTab = (item, _sub); _p.View.TabOpened(_sub, slot); }
        float footer = ImGui.GetFrameHeightWithSpacing() * 2.4f + ImGui.GetTextLineHeightWithSpacing() * 2f;
        if (ImGui.BeginChild("##sub" + _sub, new Vector2(0, -footer), false))
        {
            using (_p.Cost.Time("sub " + _sub))
            switch (_sub)
            {
                case "hair": DrawHairHats(s, item); break;
                case "jiggle": DrawBreastPhysics(item); DrawJiggle(s); break;
                case "refit": DrawRefit(s); break;
                case "mashup": DrawMashup(s); break;
                default:
                    using (_p.Cost.Time("edits: brushes")) DrawBrushes(s);
                    using (_p.Cost.Time("edits: move, size, weights")) DrawShape(s);
                    using (_p.Cost.Time("edits: piercings")) DrawPiercings(s);
                    using (_p.Cost.Time("edits: add pieces")) DrawAddPieces(s);
                    break;
            }
        }
        ImGui.EndChild();
        using (_p.Cost.Time("footer")) DrawFooter(s, item);
    }

    void DrawFooter(Session s, WornModel item)
    {
        ImGui.Separator();
        if (s.Error.Length > 0) Theme.Wrapped(s.Error, Theme.Rose);
        else if (s.Busy) Theme.IconText(Ico.Refresh, "Working...", Theme.Bright, Theme.Muted);
        else Theme.Wrapped(s.Status, s.Status.StartsWith("Saved") ? Theme.Mint : s.Status == s.RepairHint ? Theme.Peach : Theme.Muted);
        if (s.Model is { UnnamedBoneCount: > 0 } um)
        {
            Theme.Wrapped($"{um.UnnamedBoneCount} bone{(um.UnnamedBoneCount == 1 ? " has" : "s have")} no name in this piece. Parts weighted to them follow the wrong " +
                          "bone in game (a thigh or foot moving with the head, say). This happens when a piece saved by Tailor 0.2.1 or older goes " +
                          "through a Penumbra item swap or Advanced Editing. The lost names can't be read back from the file: put back the piece " +
                          "from before the swap, save it once in this Tailor, then swap it again.", Theme.Peach);
        }
        if (s.Last != null && s.Last.Report.Count > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", s.Last.Report));
        ImGui.Spacing();
        bool newBody = s.RefitCrosses && !s.IsMashup;       // 0.2.75: a refit to another body is a mod of its own
        if (s.OpenNext is { } made && !s.Busy) { string said = s.OpenNextNote; s.OpenNext = null; OpenPieceNow(made, null); if (s.Item == made) s.Status = said; return; }
        if (Theme.BigButton(Ico.Needle, newBody && !s.RefitIntoThis ? "Save as a new mod" : "Save into mod", !s.Busy)) { _confirmSave = true; _refitName = s.RefitModName; }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(newBody ? (s.RefitIntoThis ? $"Puts the refitted piece into {item.ModName}, the mod Tailor made for this body (backed up first)."
                                                        : $"A refit to another body: saves the whole outfit as a new mod for it. {item.ModName} stays as it is.")
                           : s.IsMashup ? $"A mashup: saves it as a new mod (the next version). {item.ModName} stays as it is."
                                        : $"Writes the edited piece into {item.ModName}. The file as it is now is backed up first (Backups tab).");
        ImGui.SameLine();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * S);
        if (Theme.SoftButton(Ico.Undo, "Reset all edits")) { s.KeepCopy("before Reset all edits"); s.Edit = new EditSettings { Slot = item.SlotName }; s.SwitchPiercingsAgain(); s.Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your work is kept first: Projects > earlier copies brings it back.");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every tab's edits back to none (the piece as it is in the mod).");
        // 0.2.73: the mod as a .pmp file to share (what's saved in it - press Save first for your edits)
        ImGui.SameLine();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * S);
        if (Theme.SoftButton(Ico.Folder, _exporting ? "Exporting..." : "Export .pmp") && !_exporting) ExportPmp(item);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Packs {item.ModName} as a .pmp file (Penumbra's mod pack) to share or keep.\nIt packs what's saved in the mod: press Save first for your edits.");
        if (_exportNote.Length > 0) Theme.Wrapped(_exportNote, _exportNote.StartsWith("Packed") ? Theme.Mint : Theme.Peach);
        if (s.IsMashup && s.MashNote.Length > 0) Theme.Wrapped(s.MashNote, s.MashNote.StartsWith("Made") ? Theme.Mint : Theme.Peach);
        if (_confirmSave) { ImGui.OpenPopup("Save?###savepop"); _confirmSave = false; }
        bool open = true;
        if (ImGui.BeginPopupModal("Save?###savepop", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (s.IsMashup)
            {
                // 0.2.40: a mashup goes into a new mod (the next version), never over the hair it was made from
                if (_mashName.Length == 0) { string bn = HairMashup.BaseName(item.ModName); _mashName = bn.EndsWith("mashup", StringComparison.OrdinalIgnoreCase) ? bn : bn + " mashup"; }
                RefreshNextVersion();
                var nv = _next;
                Theme.IconText(Ico.Star, $"Save this mashup as \"{nv.name}\"?", null, Theme.Cream);
                Theme.Wrapped($"A new mod{(nv.version > 1 ? ", the next version - the earlier ones stay" : "")}. {item.ModName} stays as it is.", Theme.Muted);
                Theme.Check($"Turn it on in place of {item.ModName}##svswap", ref _mashSwap);
                ImGui.Spacing();
                if (Theme.BigButton(Ico.Star, "Save as a new mod##svnew")) { s.SaveAsNewMod(_mashName, _mashSwap); ImGui.CloseCurrentPopup(); }
                ImGui.SameLine();
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * S);
                if (Theme.SoftButton(Ico.Close, "Cancel##svc")) ImGui.CloseCurrentPopup();
                ImGui.Spacing();
                if (!s.RefitCrosses && ImGui.TreeNode($"Write it into {item.ModName} instead##svover"))
                {
                    Theme.Wrapped($"This changes {item.ModName} itself (it's backed up first - Backups tab).", Theme.Peach);
                    if (ImGui.SmallButton($"Write into {item.ModName}##svwr")) { s.Save(); ImGui.CloseCurrentPopup(); }
                    ImGui.TreePop();
                }
                ImGui.EndPopup();
                return;
            }
            if (newBody)
            {
                if (s.RefitIntoThis)
                {
                    Theme.IconText(Ico.Needle, $"Put this piece into {item.ModName}?", null, Theme.Cream);
                    Theme.Wrapped($"It's the mod Tailor made for this body. The files as they are now are backed up first.", Theme.Muted);
                }
                else
                {
                    Theme.IconText(Ico.Star, $"Save this outfit for {s.RefitShape} as a new mod?", null, Theme.Cream);
                    ImGui.SetNextItemWidth(380 * ImGuiHelpers.GlobalScale);
                    ImGui.InputText("Name##rfname", ref _refitName, 120);
                    Theme.Wrapped($"{item.ModName} stays as it is. The new mod has its other pieces, colours and options too.", Theme.Muted);
                    Theme.Check($"Turn it on in place of {item.ModName}##rfswap", ref _mashSwap);
                }
                ImGui.Spacing();
                if (Theme.BigButton(s.RefitIntoThis ? Ico.Needle : Ico.Star, s.RefitIntoThis ? "Save##rfsv" : "Save as a new mod##rfsv")) { s.SaveRefit(_refitName, _mashSwap); ImGui.CloseCurrentPopup(); }
                ImGui.SameLine();
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * S);
                if (Theme.SoftButton(Ico.Close, "Cancel##rfc")) ImGui.CloseCurrentPopup();
                ImGui.EndPopup();
                return;
            }
            Theme.IconText(Ico.Needle, $"Write this into {item.ModName}?", null, Theme.Cream);
            ImGui.TextDisabled(item.RelPath);
            ImGui.Text("The file as it is now is backed up first - the Backups tab puts it back.");
            if (s.AsSaved || (!s.Edit.Any && s.Was == null && !(s.IsHair && s.BonesOn)))
                Theme.Wrapped(s.NeedsRepair ? s.RepairNote
                                            : "(You haven't changed anything yet - it would save the piece as it is.)", Theme.Peach);
            ImGui.Spacing();
            if (Theme.BigButton(Ico.Needle, "Save")) { s.Save(); ImGui.CloseCurrentPopup(); }
            ImGui.SameLine();
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 3 * S);
            if (Theme.SoftButton(Ico.Close, "Cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    // ------------------------------------------------------------------ Jiggle (YAS)
    void DrawJiggle(Session s)
    {
        if (s.IsHair) { Theme.Wrapped("Hair doesn't take YAS - its sway is on the Hair / Hats tab.", Theme.Muted); return; }
        var y = s.Edit.Yas;
        bool changed = false;
        Theme.Section(Ico.Jelly, "YAS jiggle");
        int mode = s.Edit.RemoveYas ? 2 : y.Enabled ? 1 : 0;
        if (Theme.Segmented("mode", new[] { "Leave as is", "Add YAS jiggle", "Take YAS off" }, ref mode,
                new[] { "The piece's weights as the mod made them.",
                        "Copy the jiggle weights from your body onto this piece. If it already had YAS, your body's replaces it.",
                        "Each YAS bone's weight goes back to the bone it hangs from - the piece moves like a non-YAS one." },
                new[] { Ico.Leaf, Ico.Jelly, Ico.Broom }))
        {
            y.Enabled = mode == 1;
            s.Edit.RemoveYas = mode == 2;
            changed = true;
        }
        if (mode == 0)
        {
            ImGui.Spacing();
            Theme.Wrapped("Pick \"Add YAS jiggle\" to copy the jiggle from the YAS body you're wearing onto this piece. Hats, earrings and other stiff pieces: leave it.", Theme.Muted);
        }
        else if (mode == 2)
        {
            ImGui.Spacing();
            Theme.Wrapped("The YAS jiggle comes off: each YAS bone's weight goes back to the bone it hangs from.", Theme.Muted);
        }
        else
        {
            if (_p.Body == null) Theme.Wrapped("Needs your body first - see the line under the banner (or the My body tab).", Theme.Peach);
            changed |= DrawFit(s);
            Theme.Section(Ico.Sliders, "How much jiggle");
            changed |= Slider("Overall jiggle", ref y.Master,
                "How much this whole piece follows the body's jiggle. 100% = like the skin (the most), 0% = not at all.\n" +
                "All areas but the breasts - their bone also carries their size, so they have the Chest slider only.\n" +
                "How bouncy the jiggle itself is (speed, swing, damping) comes from your skeleton / physics mod - these sliders set how much of it the gear takes.\n" +
                "Per part: Edits tab > Which part > Jiggle on this part.");
            ImGui.Spacing();
            bool pecs = HasPecs(s);
            changed |= AreaSliders(y, MainAreas, pecs);
            if (ImGui.TreeNode("More areas##more"))
            {
                changed |= AreaSliders(y, MoreAreas, pecs);
                ImGui.TreePop();
            }
            if (ImGui.TreeNode("Loose cloth##fade"))
            {
                Theme.Wrapped("Jiggle fades out as the cloth gets further from your skin - so loose skirts, coats and sleeves don't bounce like skin.", Theme.Muted);
                float a = y.FadeStart * 100, b = y.FadeEnd * 100;
                ImGui.SetNextItemWidth(220 * S);
                if (Theme.SliderFloat("Full jiggle up to (cm)", ref a, 0, 20, "%.1f")) { y.FadeStart = a / 100; if (y.FadeEnd < y.FadeStart) y.FadeEnd = y.FadeStart; changed = true; }
                ImGui.SetNextItemWidth(220 * S);
                if (Theme.SliderFloat("None past (cm)", ref b, 0, 30, "%.1f")) { y.FadeEnd = b / 100; if (y.FadeStart > y.FadeEnd) y.FadeStart = y.FadeEnd; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Loose bits still bouncing with the skin? Lower this.");
                ImGui.TreePop();
            }
            if (All && ImGui.TreeNode("Extras##extras"))
            {
                bool a8 = y.Allow8;
                if (Theme.Check("Up to 8 bones a point (fuller jiggle)", ref a8)) { y.Allow8 = a8; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Older pieces hold 4 bones per point; YAS often needs more. On: the piece is changed to 8 (the game supports it). Off: the 4 strongest are kept.");
                DrawFollowOtherBody(s);
                ImGui.TreePop();
            }
            ImGui.Spacing();
            if (ImGui.SmallButton("All sliders back to 100%"))
            {
                var d = new YasSettings();
                y.Strength = new Dictionary<YasRegion, float>(d.Strength);
                y.Master = d.Master;
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Every area at 100% (like the skin) - Groin back to 0%.");
        }
        if (changed) s.Changed();
    }

    /// <summary>A slider row: a little star (gold while it's on), the name, then the slider filling the line. Values are 0 - 1, shown as %.</summary>
    static bool Slider(string label, ref float value, string tip)
    {
        ImGui.AlignTextToFramePadding();
        Theme.Icon(value > 0.001f ? Ico.Star : Ico.StarOff);
        ImGui.SameLine(0, 6 * S);
        ImGui.TextUnformatted(label);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        ImGui.SameLine(170 * S);
        ImGui.SetNextItemWidth(Math.Max(120 * S, ImGui.GetContentRegionAvail().X - 8 * S));
        float v = Math.Min(1f, value) * 100f;
        bool ch = Theme.SliderFloat("##" + label, ref v, 0, 100, "%.0f%%");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip + "\nCtrl+click to type a number.");
        if (ch) value = Math.Clamp(v / 100f, 0f, 1f);
        return ch;
    }

    static bool AreaSliders(YasSettings y, (YasRegion r, string label, string tip)[] areas, bool pecs)
    {
        bool changed = false;
        foreach (var (r, label, tip) in areas)
        {
            float v = y.Strength.GetValueOrDefault(r, 1f);
            if (Slider(r == YasRegion.Chest && pecs ? "Chest / pecs" : label, ref v, tip)) { y.Strength[r] = v; changed = true; }
        }
        return changed;
    }

    /// <summary>0.1.16: the piece from the body shape it was made for to another of your body mod's shapes.
    /// 0.2.0: also to and from other body packs of the same family, and from the body the piece carries itself.</summary>
    void DrawRefit(Session s)
    {
        Theme.Section(Ico.Tape, "Refit to another body");
        Theme.Wrapped("Made for another size, or for another body of the same family? Refit moves the piece onto the new shape: its skin lands " +
                      "on it, and the cloth keeps its distance over it. Refit and jiggle work together - set both, then save once.", Theme.Muted);
        // 0.2.94: an accessory refits with the shapes of what it lies on (a jacket on the necklace slot: your chest)
        if (s.Item != null && Session.AccessorySlots.Contains(s.Item.SlotName))
        {
            if (s.RefitPart.Length == 0)
            {
                Theme.Wrapped("This piece hardly lies on your body (like an earring or a ring), so there's no body shape to refit it to. " +
                              "Accessories that are really clothes - a jacket or a top on this slot - refit here like any top.", Theme.Peach);
                return;
            }
            Theme.Wrapped($"This accessory lies on your {(s.RefitPart == "Chest" ? "upper body" : "legs")}, so it refits with your body's {(s.RefitPart == "Chest" ? "chest" : "legs")} shapes.", Theme.Muted);
        }
        ImGui.Spacing();
        if (Theme.IconOnly("bodiesagain", Ico.Refresh)) s.ReloadSizes();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Look for the installed bodies again, after you install one in Penumbra.");
        ImGui.SameLine(); ImGui.AlignTextToFramePadding();
        bool usable = s.Sizes.Count >= 2 || (s.Sizes.Count == 1 && s.OwnSkin);
        if (!usable)
        {
            Theme.Wrapped(s.SizesBusy ? "Reading the body shapes..." : s.SizesNote.Length > 0 ? s.SizesNote
                : "Refit works on tops, bottoms and accessories worn like clothes, with the shapes of the body mod you're wearing (My body tab: Use the body I'm wearing).", Theme.Peach);
            return;
        }
        var e = s.Edit;
        Theme.Wrapped("Bodies you have: " + string.Join(", ", s.Sizes.Select(o => o.Body).Distinct()) + "." + (s.YourSize >= 0 ? $" You wear {s.Sizes[s.YourSize].Body} {s.Sizes[s.YourSize].Shape}." : ""), Theme.Muted);
        if (PickBody(s, "rf", "Made for", "The body this piece was made on. Tailor works it out from the piece's own skin\n(or, a piece with no skin, how its cloth sits) - change it if you know better.\n\n" +
                                                    "\"The body inside this piece\" uses the skin the piece carries, for a body you don't have as a mod.",
                     e.RefitFrom, false, true, out var from)) s.SetRefit(from, e.RefitTo);
        if (s.SizesBusy) ImGui.TextDisabled($"Working out which shape it was made for... {s.SizesDone} / {s.Sizes.Count}");
        else if (e.RefitFrom == RefitField.Self)
            Theme.Wrapped("Using the skin this piece carries as the body it was made for - so it works for a body you don't own. Where the piece shows no skin, its cloth follows the nearest skin it does show.", Theme.Muted);
        else if (s.MadeFor.Count > 0)
        {
            var (bi, bsc, kind) = s.MadeFor[0];
            Theme.Wrapped($"Fits {s.Sizes[bi].Body} {s.Sizes[bi].Shape} best" + (kind == "skin" ? $" - its skin is {bsc * 1000:0.00} mm off that shape." : " (by how its cloth sits - it has no skin of its own)."), Theme.Muted);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Closest shapes:\n" + string.Join("\n", s.MadeFor.Take(6).Select(x => $"{s.Sizes[x.idx].Label}: {(x.kind == "skin" ? $"{x.score * 1000:0.00} mm" : $"{x.score * 1000:0.0}")}")));
        }
        if (PickBody(s, "rt", "Refit to", "The body to move the piece to. Every point moves the way the skin under it moves between the two shapes:\n" +
                                                    "the piece's own skin lands on the new shape, cloth keeps its distance over it.",
                     e.RefitTo, true, false, out var to)) s.SetRefit(e.RefitFrom, to);
        if (s.YourSize >= 0 && !string.Equals(e.RefitTo, s.Sizes[s.YourSize].Key, StringComparison.OrdinalIgnoreCase))
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Your body##rfyou")) s.SetRefit(e.RefitFrom, s.Sizes[s.YourSize].Key);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Refit to the shape you wear: {s.Sizes[s.YourSize].Label}.");
        }
        if (e.RefitTo.Length > 0 && string.Equals(e.RefitTo, e.RefitFrom, StringComparison.OrdinalIgnoreCase))
            ImGui.TextDisabled("It's made for that shape already - nothing to do.");
        else if (s.RefitLoading) ImGui.TextDisabled("Loading the two shapes...");
        else if (e.RefitOn && s.Refit is { } rf)
        {
            // how the two skins were matched - one body in two shapes pairs point for point, two bodies by their skin texture
            string how = rf.Mapped == 0 ? "point for point (one body in two shapes)"
                       : rf.Paired == 0 ? "by their skin texture (two different bodies)" : "point for point and by their skin texture";
            Dim($"Skin matched {how}: {rf.Matched:N0} of {rf.Points:N0} points" + (rf.Filled > 0 ? $", {rf.Filled:N0} more follow their neighbours" : "")
                               + (rf.Slipped > 0 ? $", {rf.Slipped:N0} follow the new body's surface where the two textures are drawn differently." : "."));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Bodies of one family wear the same skin texture (TBSE, TBSE-X, W25 and Q25; Bibo+, YAB, Rue and Neolithe),\nso Tailor can tell where every spot of one is on the other.\nPoints the new body has no skin for (under its underwear, past its waist seam) move like the skin around them.\nCloth that sat outside the old body is kept just outside the new one, smoothly, like an elastic brush.");
            if (e.RefitFrom == RefitField.Self && s.SelfCover < 0.6f)
                Theme.Wrapped($"Only {s.SelfCover * 100:0}% of this piece's cloth has skin of its own nearby, so much of the refit is a guess. For a better one, install the body it was made for in Penumbra, press the round arrow, and pick it under Made for.", Theme.Peach);
            if (s.Last is { } lr)
                Theme.Wrapped(lr.RefitPoints > 0 ? $"{lr.RefitPoints:N0} points moved, up to {lr.RefitMost * 100:0.0} cm. " + (s.RefitCrosses && !s.RefitIntoThis ? "Another body: Save makes a new mod for it." : "Save into mod to keep it.") : "The two shapes are the same where this piece is.", Theme.Mint);
        }
    }

    readonly Dictionary<string, string> _bodyTyped = new(), _shapeTyped = new();
    const string SelfLabel = "The body inside this piece";

    /// <summary>0.2.77: picks a body, then its shape. Bodies are looked up by name among the ones installed (never mods); one you
    /// don't have says so. A body starts on its shape nearest to yours.</summary>
    bool PickBody(Session s, string id, string label, string tip, string current, bool allowNone, bool allowSelf, out string picked)
    {
        picked = current; bool changed = false; float g = ImGuiHelpers.GlobalScale;
        var cur = s.Sizes.FirstOrDefault(o => string.Equals(o.Key, current, StringComparison.OrdinalIgnoreCase));
        var worn = s.YourSize >= 0 && s.YourSize < s.Sizes.Count ? s.Sizes[s.YourSize] : null;
        string shown = current == RefitField.Self ? SelfLabel : cur != null ? cur.Body : current.Length > 0 ? "(a body you don't have any more)" : allowNone ? "Don't refit" : "(pick a body)";
        bool hasShapes = cur != null && s.Sizes.Count(o => o.Body == cur.Body) > 1;
        ImGui.SetNextItemWidth((hasShapes ? 130 : 300) * g);
        if (ImGui.BeginCombo($"##{id}b", shown, ImGuiComboFlags.HeightLarge))
        {
            string typed = _bodyTyped.GetValueOrDefault(id, "");
            if (ImGui.IsWindowAppearing()) { typed = ""; ImGui.SetKeyboardFocusHere(); }
            ImGui.SetNextItemWidth(250 * g);
            ImGui.InputTextWithHint($"##{id}bs", "Look up a body: bibo, rue, tbse...", ref typed, 40);
            _bodyTyped[id] = typed; bool looking = typed.Trim().Length > 0;
            if (!looking && allowNone && ImGui.Selectable($"Don't refit##{id}none", current.Length == 0)) { picked = ""; changed = true; }
            if (!looking && allowSelf && s.OwnSkin && ImGui.Selectable($"{SelfLabel}##{id}self", current == RefitField.Self)) { picked = RefitField.Self; changed = true; }
            var bodies = s.Sizes.Select(o => o.Body).Distinct().ToList(); int hits = 0;
            foreach (var b in bodies)
            {
                if (!BodyFinder.Matches(b, typed)) continue;
                hits++;
                var of = s.Sizes.Where(o => o.Body == b).ToList();
                string tag = worn?.Body == b ? "   (you wear this)" : "";
                if (ImGui.Selectable($"{b}{tag}##{id}b{b}", cur?.Body == b))
                { picked = (worn?.Body == b ? worn : BodyFinder.Closest(of, cur ?? worn))!.Key; changed = true; }
                ImGui.SameLine(); ImGui.TextDisabled(of.Count == 1 ? "1 shape" : $"{of.Count} shapes");
            }
            if (looking)
            {
                foreach (var b in s.OtherSexBodies.Where(b => !bodies.Contains(b) && BodyFinder.Matches(b, typed)))
                { hits++; ImGui.TextDisabled($"{b}: a {(s.SizesWomens ? "men's" : "women's")} body, and this piece is {(s.SizesWomens ? "women's" : "men's")}."); }
                foreach (var k in BodyFinder.Known.Where(k => !bodies.Contains(k.name) && !s.OtherSexBodies.Contains(k.name) && BodyFinder.Matches(k.name, typed)))
                { hits++; ImGui.TextDisabled($"{k.name}: not installed. Install the body itself in Penumbra and it shows up here."); }
                if (hits == 0) ImGui.TextDisabled("No body by that name.");
            }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        if (hasShapes && !changed)
        {
            var of = s.Sizes.Where(o => o.Body == cur!.Body).ToList();
            ImGui.SameLine(0, 4 * g);
            ImGui.SetNextItemWidth(230 * g);
            if (ImGui.BeginCombo($"##{id}s", cur!.Shape, ImGuiComboFlags.HeightLarge))
            {
                string typed = _shapeTyped.GetValueOrDefault(id, "");
                if (ImGui.IsWindowAppearing()) typed = "";
                if (of.Count > 12) { ImGui.SetNextItemWidth(230 * g); ImGui.InputTextWithHint($"##{id}ss", "Look up a shape: almond l, sfw m...", ref typed, 40); }
                _shapeTyped[id] = typed; var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries); string section = "\0"; int n = 0;
                foreach (var o in of)
                {
                    var has = (o.Section + " " + o.Name).Split(new[] { ' ', '-', '(', ')', '+' }, StringSplitOptions.RemoveEmptyEntries);
                    if (!words.All(w => has.Any(h => w.Length < 2 ? h.Equals(w, StringComparison.OrdinalIgnoreCase) : h.StartsWith(w, StringComparison.OrdinalIgnoreCase)))) continue;
                    if (o.Section != section) { section = o.Section; if (section.Length > 0) ImGui.TextColored(Theme.Gold, section); }
                    bool best = s.MadeFor.Count > 0 && s.MadeFor[0].idx < s.Sizes.Count && ReferenceEquals(s.Sizes[s.MadeFor[0].idx], o);
                    if (ImGui.Selectable($"{o.Name}{(ReferenceEquals(o, worn) ? "   (you wear this)" : "")}{(best ? "   (made for)" : "")}##{id}s{n++}", ReferenceEquals(o, cur))) { picked = o.Key; changed = true; }
                }
                if (n == 0) ImGui.TextDisabled("No shape by that name.");
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Which shape of {cur.Body}.");
        }
        ImGui.SameLine(); ImGui.AlignTextToFramePadding(); ImGui.TextUnformatted(label);
        return changed;
    }

    // ------------------------------------------------------------------ Hair / Hats (0.1.17)
    void DrawHairHats(Session s, WornModel item)
    {
        if (item.SlotName == "Hair") { DrawHair(s); return; }
        if (item.SlotName == "Head") { DrawHat(s); return; }
        ImGui.TextWrapped("This tab is for hair and hats. Pick a hair or a hat on the left.");
    }

    /// <summary>0.2.92: Held (large breasts) - the front over the chest, and how.</summary>
    void DrawHeldChest(Session s)
    {
        var h = s.Edit.Hair;
        bool on = h.HeldChest;
        if (Theme.Check("Large breasts: lay the front over the chest##hbchest", ref on)) { h.HeldChest = on; s.Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The hair hanging in front swings forward from the side of your head, so it sits over your chest instead\n" +
                                                    "of going into it. Its shape stays the same. Fit to my chest uses your body as the game draws it: your bust\n" +
                                                    "slider and Customize+ count. Someone with another bust size gets the best fit by doing it on their own character.");
        if (!on) return;
        ImGui.Indent();
        bool fit = h.ChestTiltDeg < 0;
        if (Theme.Check("Fit to my chest##hbchestfit", ref fit)) { h.ChestTiltDeg = fit ? -1f : MathF.Round(s.Last?.ChestTiltDeg ?? 15f); s.Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Swings the front just far enough to clear your chest as the game draws it (your bust slider and Customize+ count).");
        float deg = fit ? s.Last?.ChestTiltDeg ?? 0f : h.ChestTiltDeg;
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (Theme.SliderFloat("Tilt forward##hbchesttilt", ref deg, 0f, 45f, "%.0f degrees")) { h.ChestTiltDeg = MathF.Round(deg); s.Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far the front swings forward from the side of your head. Its shape stays the same.");
        if (s.Last is { ChestNeedDeg: > 0 } nd && !fit) Theme.Wrapped($"Your chest needs about {nd.ChestNeedDeg:0} degrees.", Theme.Muted);
        if (s.Drape() == null || s.DrapeNote.Length > 0) Theme.Wrapped(s.DrapeNote, Theme.Muted);
        Theme.Wrapped("Changed your bust or Customize+? Read my hair bones again (the round arrow on the Hair tab).", Theme.Muted);
        ImGui.Unindent();
    }

    static readonly (HairSource src, string label, string tip)[] HairSources =
    {
        (HairSource.Own, "As made", "The mod's own weights (the Sway slider and the brushes still work on them)."),
        (HairSource.Moved, "Moved onto your bones", "As made, but weights on hair bones your character doesn't have (another hairstyle's) go\n" +
                                                    "onto ones you do: the same bone of your hairstyle, else the plain hair bone it stands for,\nelse the nearest hair bone that moves. For mashups that ride someone else's bones."),
        (HairSource.Fresh, "Made fresh", "New weights on the hair bones you have: each lock stays on your head at its root and rides its\n" +
                                         "bones more and more toward its ends. For stiff hair, or hair that sways in the wrong places."),
    };

    static readonly (HairSource src, string label, string tip) HeldSource =
        (HairSource.Held, "Held", "Long hair in front and behind is held by the game's long hair bones; the rest keeps the weights it was made with.\nShort hair: only its ends sway (Bones tab).");

    void DrawHair(Session s)
    {
        var rig = s.WorkRig;
        if (Theme.IconOnly("rereadrig", Ico.Refresh)) s.ReadRig();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Read my hair bones again - after changing hairstyle or physics, or if the hair wasn't drawn when you opened it.");
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        if (rig == null) { ImGui.TextWrapped(s.RigBusy ? "Reading your hair bones..." : s.RigNote.Length > 0 ? s.RigNote : "Not read yet."); return; }
        ImGui.TextWrapped("Your hair bones: " + rig.Describe() + ".");
        if (s.RigBusy) ImGui.TextDisabled("Reading the hair's physics...");
        else if (!rig.PhysicsKnown) ImGui.TextColored(Theme.Peach, "Couldn't read the hair's physics - every hair bone on you counts as one that moves.");
        else if (ImGui.IsItemHovered()) ImGui.SetTooltip("Physics read from: " + rig.PhysicsFile);
        if (rig.ToRig != null) Dim("(This hair is made for another race - Tailor bends it into your shape to find its bones.)");
        if (s.RigNote.Length > 0) Theme.Wrapped(s.RigNote, Theme.Peach);
        ImGui.Spacing();
        if (_hairTabPending && !s.RigBusy && s.HairCheckAsOpened is { } opened)
        {
            // 0.2.5: hair that already sways opens on Movement; hair with nothing that moves opens on Bones
            _hairTab = opened.Any(c => c.Swaying > 0) ? "move" : "bones";
            _hairTabPending = false;
        }
        var hairTabs = All ? HairTabs : HairTabs.Where(t => !AllOnlyHairTabs.Contains(t.key)).ToArray();
        if (!hairTabs.Any(t => t.key == _hairTab)) _hairTab = "bones";
        Theme.Tabs("hairtabs", hairTabs, ref _hairTab);
        if (HairTabWhat.TryGetValue(_hairTab, out var what)) Theme.Wrapped(what, Theme.Muted);
        if (_hairTab == "races") { DrawHairRaces(s); return; }
        var m = s.Model;
        var check = s.Last?.HairCheck ?? CheckOn(s) ?? s.HairCheckAsOpened;
        bool changed = false;
        var w = s.Edit.Whole;
        var whole = w.Source == HairSource.Same ? HairSource.Own : w.Source;
        if (_hairTab == "bones") DrawNewBones(s);
        if (_hairTab == "move") DrawMovement(s);
        if (_hairTab == "hats") DrawUnderHats(s, m, ref changed);
        // what each part rides
        if (_hairTab == "parts")
        {
        Theme.Section(Ico.List, "What each part moves with");
        if (m != null && check != null && ImGui.BeginTable("##haircheck", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Part", ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn("Sways", ImGuiTableColumnFlags.WidthStretch, 0.5f);
            ImGui.TableSetupColumn("Moves with", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableHeadersRow();
            var lod0 = m.LodMeshes(0).ToList();
            foreach (var c in check)
            {
                if (c.Points == 0) continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                string mat = c.Part < lod0.Count && m.Meshes[lod0[c.Part]].MaterialIndex < m.MaterialNames.Count ? Path.GetFileNameWithoutExtension(m.MaterialNames[m.Meshes[lod0[c.Part]].MaterialIndex]) : "?";
                if (ImGui.Selectable($"Part {c.Part + 1} - {mat} ({c.Points:N0})##hp{c.Part}", _piece == c.Part, ImGuiSelectableFlags.SpanAllColumns)) _piece = c.Part;
                ImGui.TableNextColumn();
                ImGui.TextColored(c.Rigid ? Theme.Rose : c.SwayShare < 0.3f ? Theme.Peach : Theme.Mint, $"{c.SwayShare:P0}");
                ImGui.TableNextColumn();
                var notes = new List<string>();
                if (c.Rigid) notes.Add("stiff - nothing rides a hair bone (Made fresh gives it sway)");
                var otherSets = c.Sets.Where(x => x != rig.ExSet).ToList();
                if (otherSets.Count > 0) notes.Add("another hairstyle's bones: " + string.Join(", ", otherSets.Select(x => "h" + x)) + (rig.ExSet.Length > 0 ? $" (yours: h{rig.ExSet})" : ""));
                var missing = c.Missing.Where(b => !HairRig.ExParts(b).HasValue).Take(4).ToList();
                if (c.Missing.Count > 0) notes.Add($"{c.Missing.Count} bone(s) you don't have - Moved onto your bones fixes it");
                if (c.Still.Count > 0) notes.Add("on hair bones your physics doesn't move: " + string.Join(", ", c.Still.Take(3)));
                if (notes.Count == 0) notes.Add(c.SwayShare >= 0.3f ? "fine" : "mostly on the head");
                ImGui.TextWrapped(string.Join("; ", notes));
            }
            ImGui.EndTable();
        }
        Dim("Sways = points with at least 10% on hair bones that move. Click a part to pick it.");
        }
        if (_hairTab == "weights")
        {
        Theme.Section(Ico.Sliders, "The whole hair");
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Weights:");
        ImGui.SameLine();
        var sources = s.BonesOn && s.Bones.OnHeld ? HairSources.Prepend(HeldSource).ToArray() : HairSources;
        int wi = Array.FindIndex(sources, x => x.src == whole);
        if (Theme.Segmented("hw", sources.Select(x => x.label).ToArray(), ref wi, sources.Select(x => x.tip).ToArray())) { w.Source = sources[wi].src; changed = true; }
        float sway = w.Sway * 100f;
        ImGui.SetNextItemWidth(260 * ImGuiHelpers.GlobalScale);
        if (Theme.SliderFloat("Sway##hsw", ref sway, 0, 200, "%.0f%%")) { w.Sway = Math.Clamp(sway / 100f, 0f, 2f); changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How much of the hair rides its hair bones: 100% = as the weights are, less = stiffer (onto your head),\n" +
                                                    "more = swings more (taken from the head). Too much sway: lower it. A bit stiff: raise it.\nStiff all over (nothing sways): Made fresh.");
        // made fresh: its settings
        bool fresh = whole == HairSource.Fresh || s.Edit.Meshes.Values.Any(x => x.Source == HairSource.Fresh);
        if (fresh && All && ImGui.TreeNode("Fine-tune the fresh weights##hfine"))
        {
            var h = s.Edit.Hair;
            ImGui.TextDisabled("Made fresh:");
            ImGui.SameLine();
            if (ImGui.RadioButton("Along the locks##hband0", !h.Bands)) { h.Bands = false; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Each point rides the bones nearest it.");
            ImGui.SameLine();
            if (ImGui.RadioButton("By height##hband1", h.Bands)) { h.Bands = true; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Each lock's bones share the hair in bands across it: every point the same way down the lock gets the\n" +
                                                        "same mix, blended into the next bone's band - smooth, even bends (how many hair mods are weighted).");
            if (h.Bands)
            {
                float bl = h.BlendMm / 10f;
                ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
                if (Theme.SliderFloat("Blend (cm)##hbl", ref bl, 0, 20, "%.1f")) { h.BlendMm = bl * 10f; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far each bone's band reaches into its neighbours' - more = softer bends between bones.");
            }
            // 0.2.23: starting points from measured examples
            ImGui.TextDisabled("Start from:");
            ImGui.SameLine();
            if (ImGui.RadioButton("Long hair##hlong", !h.IsShort)) { h.UseLong(); changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Each lock loosens soon below where its bones start, the ends riding them completely.");
            ImGui.SameLine();
            if (ImGui.RadioButton("Short hair##hshort", h.IsShort)) { h.UseShort(); changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Like short hair that moves well: the crown stays with your head, only the ends from the chin to the\n" +
                                                        "neck sway - about 60% at the back, less in front. Tailor starts short hair here.");
            float st = h.StiffMm / 10f, lo = h.LoosenMm / 10f, ends = h.EndsFree * 100f, cv = h.Curve; int sm = h.Smooth;
            ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("Stiff at the root (cm)##hst", ref st, 0, 15, "%.1f")) { h.StiffMm = st * 10f; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Each lock stays on your head this far down from where its bones start.");
            ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("Loosens over (cm)##hlo", ref lo, 1, 40, "%.1f")) { h.LoosenMm = lo * 10f; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Then it eases onto its bones over this far - short = a hinge, long = a gentle bend.");
            ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("Hold the top##hcv", ref cv, 0.5f, 3f, "%.2f")) { h.Curve = cv; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Over 1: the top of each lock stays still longer, then the ends swing. Under 1: it loosens early.");
            ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("Ends free##hef", ref ends, 20, 100, "%.0f%%")) { h.EndsFree = ends / 100f; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How freely the very ends ride their bones (100% = completely).");
            float ff = h.FrontFree * 100f;
            ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("Front free##hff", ref ff, 20, 100, "%.0f%%")) { h.FrontFree = ff / 100f; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The hair in front of your face and chest, against the rest (100% = as free as the back).");
            ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderInt("Smoothing##hsm", ref sm, 0, 8)) { h.Smooth = sm; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Passes evening each point out with its neighbours - more = softer changes, fewer kinks.");
            DrawBoneHair(s, h, m, ref changed);
            ImGui.TreePop();
        }
        ImGui.Spacing();
        Dim("Spots: the body view's Stiffen, Loosen and Paint brushes (pick Hair: sway to see where it sways).");
        }
        // one part
        if (_hairTab == "parts")
        {
        Theme.Section(Ico.Puzzle, "One part");
        var lod = m?.LodMeshes(0).ToList() ?? new List<int>();
        string PartName(int k) => k < 0 || m == null || k >= lod.Count ? "Whole hair" : $"Part {k + 1} - {(m.Meshes[lod[k]].MaterialIndex < m.MaterialNames.Count ? Path.GetFileNameWithoutExtension(m.MaterialNames[m.Meshes[lod[k]].MaterialIndex]) : "?")}";
        ImGui.SetNextItemWidth(320 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("One part##hpart", PartName(_piece)))
        {
            for (int k = -1; k < lod.Count; k++) if (ImGui.Selectable(PartName(k), k == _piece)) _piece = k;
            ImGui.EndCombo();
        }
        if (_piece >= 0)
        {
            if (!s.Edit.Meshes.TryGetValue(_piece, out var e)) { e = new MeshEdit(); s.Edit.Meshes[_piece] = e; }
            ImGui.TextUnformatted("Weights:");
            ImGui.SameLine();
            if (ImGui.RadioButton("Like the whole hair##hpw", e.Source == HairSource.Same)) { e.Source = HairSource.Same; changed = true; }
            foreach (var (src, label, tip) in HairSources)
            {
                ImGui.SameLine();
                if (ImGui.RadioButton(label + "##hpw" + label, e.Source == src)) { e.Source = src; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
            }
            float ps = e.Sway * 100f;
            ImGui.SetNextItemWidth(260 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("Sway on this part##hpsw", ref ps, 0, 200, "%.0f%%")) { e.Sway = Math.Clamp(ps / 100f, 0f, 2f); changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("On top of the whole hair's Sway. 0% = this part stays on your head (bows, clips, the scalp).");
        }
        }
        if (changed) s.Changed();
    }

    /// <summary>0.1.18: new hair bones with their own physics, for hair that has none. 0.1.19: placed by hand too. 0.1.28: a game
    /// hairstyle's own skeleton and physics come first, and the one that fits this hair best is picked for you.</summary>
    // 0.2.1: this hairstyle on another race
    void DrawHairRaces(Session s)
    {
        Theme.Section(Ico.Mannequin, "This hairstyle on another race");
        var src = s.HairMadeFor();
        if (src == null || s.Item == null) { Theme.Wrapped("Open a hairstyle from a mod to use this.", Theme.Muted); return; }
        var (race, hair) = src.Value;
        Theme.Wrapped($"This is hairstyle {hair} for {HairSwap.RaceName(race)}. Tailor reshapes it for another race, fits it to that race's head, keeps its sway, " +
                      "and adds it to the same mod. Nothing the mod came with is changed.", Theme.Muted);
        ImGui.Spacing();
        ImGui.SetNextItemWidth(240 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("Race##swaprace", s.SwapRace.Length > 0 ? HairSwap.RaceName(s.SwapRace) : "Pick a race"))
        {
            foreach (var r in HairSwap.Races)
            {
                if (r == race) continue;
                if (ImGui.Selectable(HairSwap.RaceName(r), r == s.SwapRace)) s.SetSwapRace(r);
            }
            ImGui.EndCombo();
        }
        if (s.SwapRace.Length == 0) return;
        if (s.SwapHairs.Count == 0) { Theme.Wrapped("Couldn't find that race's hairstyles in the game files.", Theme.Peach); return; }
        ImGui.SetNextItemWidth(240 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("Hairstyle it takes##swaphair", s.SwapHair > 0 ? $"Hairstyle {s.SwapHair}" : "Pick one"))
        {
            foreach (int h in s.SwapHairs)
                if (ImGui.Selectable($"Hairstyle {h}" + (h == hair ? "  (the same number)" : ""), h == s.SwapHair)) s.SwapHair = h;
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The hairstyle of that race this one takes the place of.\nA character of that race picks it at the aesthetician or in character creation, with this mod on.");
        bool fit = s.SwapFit;
        if (Theme.Check("Fit it to the new head", ref fit)) s.SwapFit = fit;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off: only the game's own reshaping between races (what other tools do).\nOn: every part near the head also goes back to the gap it had from the old head,\nso the scalp doesn't show through and the hairline doesn't lift off.");
        if (HairSwap.IsCat(s.SwapRace) && !HairSwap.IsCat(race))
        {
            bool ears = s.SwapEars;
            if (Theme.Check("Add the game's own ears", ref ears)) s.SwapEars = ears;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Cat ears are part of the hair in this game, and other races' hair has none.\nOff: earless, for use with an ears mod.\nOn: the game's ears are added. They take your hair colour and hats hide them like the game's own.");
        }
        if (HairSwap.IsCat(race) && HairSwap.IsCat(s.SwapRace) && !HairSwap.SameSex(race, s.SwapRace))
        {
            bool ears = s.SwapEars;
            if (Theme.Check($"Use the game's own ears for {HairSwap.RaceName(s.SwapRace)}", ref ears)) s.SwapEars = ears;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Men's and women's cat ears are different in the game.\nOn: this hair's ears are swapped for the game's own ears for the new race.\nOff: this hair's own ears are reshaped instead (they may not sit right).");
        }
        if (HairSwap.IsCat(race) && !HairSwap.IsCat(s.SwapRace))
        {
            bool keep = s.SwapKeepEars;
            if (Theme.Check("Keep the cat ears", ref keep)) s.SwapKeepEars = keep;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: the cat ears in this hair are taken out.\nOn: they stay, but they don't sit right on other races.");
        }
        if (!HairSwap.SameSex(race, s.SwapRace))
            Theme.Wrapped("Men's and women's hair bones differ in the game, so this swap brings its own copy of the hairstyle's bones and physics.", Theme.Muted);
        if (s.SwapRace is "c1501" or "c1601")
            Theme.Wrapped("Hrothgar hairstyles are tied to their faces, so this is the one swap that may not sit right.", Theme.Peach);
        if (s.Edit.Any) Theme.Wrapped("The swap uses the hair as it is saved in the mod. Save your other changes first if you want them in it.", Theme.Peach);
        ImGui.Spacing();
        ImGui.BeginDisabled(s.SwapBusy || s.SwapHair <= 0);
        if (Theme.SoftButton(Ico.Wand, s.SwapBusy ? "Working on it..." : $"Make it for {HairSwap.RaceName(s.SwapRace)}")) s.MakeSwap();
        ImGui.EndDisabled();
        if (s.SwapNote.Length > 0) { ImGui.Spacing(); Theme.Wrapped(s.SwapNote, s.SwapOk ? Theme.Mint : Theme.Peach); }
    }

    /// <summary>0.2.25: pick a skeleton - the ways that suit this hair, best first, each with why - then clean up its weights.</summary>
    void DrawAdvice(Session s)
    {
        s.LookAtHair();
        if (s.Advice is not { } a) { ImGui.TextDisabled("Looking at this hair..."); return; }
        if (!ImGui.TreeNodeEx("Suggested for this hair##hadv", ImGuiTreeNodeFlags.DefaultOpen)) return;
        var b = s.Bones;
        string Pct(float x) => $"{MathF.Round(x * 100):0}%";
        string own = a.OwnSkels.Count > 0 ? string.Join(", ", a.OwnSkels.Select(n => $"h{n:D4}")) : "";
        var rows = new List<(Session.Pick k, int skel, string label, string why, bool on)>();
        // rule: hair whose bones already move well stays as it is
        if (a.MovesWell)
            rows.Add((Session.Pick.AsIs, 0, "Leave it as it is", $"Its front and back already ride bones that move ({own}), and its mod loads them.", !s.BonesOn));
        if (a.Long && a.BackRidesOwn)
            rows.Add((Session.Pick.HeldFront, 0, "Held, only the front",
                $"Its back already swings on its own bones ({own}){(a.OwnLoaded ? "" : ", which its mod doesn't load yet - this loads them")}. " +
                (a.FrontSway >= 0 ? $"Its front sways {Pct(a.FrontSway)} from the chin down" + (a.FrontOnBody > 0.3f ? ", much of it on the body's front hair bones, which barely swing." : ".") : "") +
                " The front goes on the side hair bones, like a held twintail; the back stays exactly as made.",
                s.BonesOn && b.OnHeld && s.Edit.Hair.HeldFrontOnly));
        if (a.Long)
        {
            rows.Add((Session.Pick.Held, 0, "Held", "Long hair: every lock that hangs down goes on the game's long hair bones and keeps its curve; the crown stays on your head.",
                s.BonesOn && b.OnHeld && !s.Edit.Hair.HeldFrontOnly && !s.Edit.Hair.HeldChest));
            rows.Add((Session.Pick.HeldChest, 0, "Held (large breasts)", "Held, and the hair hanging in front swings forward from the side of your head to sit over your chest - " +
                "as far as your chest needs as the game draws it (bust slider and Customize+ included), or by Tilt forward.", s.BonesOn && b.OnHeld && !s.Edit.Hair.HeldFrontOnly && s.Edit.Hair.HeldChest));
        }
        else
            rows.Add((Session.Pick.Held, 0, "Held", "Shorter hair: if nothing hangs down it goes on the game's short hair bones and only its ends sway (ear length, bobs). Strands that do hang are held as long hair.",
                s.BonesOn && b.OnHeld && !s.Edit.Hair.HeldFrontOnly));
        var fits = s.GameFits;
        foreach (var g in s.RankedGameSkels().Where(g => g.skel != HeldHair.Skel).Take(2))
        {
            string fit = fits != null && fits.TryGetValue(g.skel, out var f) ? $"Its locks reach {Pct(f.Cover)} of the hair that should sway. " : "";
            rows.Add((Session.Pick.Game, g.skel, $"Hairstyle {g.sets.FirstOrDefault()}'s skeleton (h{g.skel:D4})",
                fit + (a.Long ? "The game's own bones and physics, as they are." : "Short hair: only the ends below the chin sway, like your short examples."),
                s.BonesOn && b.Game && !b.Held && b.GameSkel == g.skel));
        }
        rows.Add((Session.Pick.Auto, 0, "New bones down each lock", "For hair shaped unlike any game hairstyle: Tailor finds its locks and makes bones and physics for them.",
            s.BonesOn && !b.Game && !b.Manual));
        // the first is the suggestion (a short hair: its best game skeleton)
        int best = a.Long ? 0 : rows.FindIndex(r => r.k == Session.Pick.Game) is var gi && gi >= 0 ? gi : 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            ImGui.PushID($"adv{i}");
            if (r.on) Theme.IconText(Ico.Check, r.label + (i == best ? "  (suggested)" : ""), Theme.Mint, Theme.Cream);
            else if (Theme.SoftButton(i == best ? Ico.Star : r.k switch { Session.Pick.Game => Ico.Game, Session.Pick.Auto => Ico.Wand, Session.Pick.AsIs => Ico.Check, _ => Ico.Star },
                         r.label + (i == best ? "  (suggested)" : "")))
            { s.UsePick(r.k, r.skel); if (r.k != Session.Pick.AsIs) ShowBones(); }
            ImGui.Indent();
            Theme.Wrapped(r.why, Theme.Muted);
            ImGui.Unindent();
            ImGui.PopID();
        }
        DrawCleanup(s, a);
        ImGui.TreePop();
        ImGui.Spacing();
    }

    /// <summary>0.2.25: the clean-up rules, and how much of the hair sways where, before and after.</summary>
    void DrawCleanup(Session s, HairAdvice a)
    {
        ImGui.Spacing();
        var c = s.Edit.Hair.Clean ??= new HairClean();
        bool changed = false;
        if (!c.Any)
        {
            if (Theme.SoftButton(Ico.Broom, "Clean up the weights##hclean")) { s.Edit.Hair.Clean = a.Needs(); if (!s.Edit.Hair.Clean.Any) s.Edit.Hair.Clean.Sides = true; changed = true; }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Puts the rules your good hairs follow on this hair's weights, only where it's off:\n" +
                                 "long hair - the front free of your head by the upper chest, the back's tips riding their bones completely,\n" +
                                 "each strand on its own side; short hair - the crown stays on your head, only the ends sway.");
        }
        else
        {
            Theme.IconText(Ico.Broom, "Cleaning up the weights:", Theme.Mint, Theme.Cream);
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop##hcleanoff")) { s.Edit.Hair.Clean = new HairClean(); changed = true; }
            void Rule(string label, ref bool v, string tip) { bool x = v; if (Theme.Check(label, ref x)) { v = x; changed = true; } if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip); }
            if (!c.Short)
            {
                Rule("Front free of the head##hcf", ref c.Front, "Below the chin, the front leaves your head onto the bones it rides - all of it by the upper chest.");
                ImGui.SameLine();
                Rule("Back's tips free##hcb", ref c.Back, "The back leaves your head as it hangs - its tips riding their bones completely.");
                ImGui.SameLine();
                Rule("Own side##hcs", ref c.Sides, "Each hanging strand rides only the bones on its own side of your head.");
            }
            Rule("Short hair##hch", ref c.Short, "The crown stays with your head; only the ends from the chin to the neck sway - about 60% at the back, 40% in front.");
            if (s.Last?.HairClean is { } st)
            {
                string[] areas = { "Front", "Sides", "Back" }, bands = { "crown", "chin to chest", "below" };
                for (int ar = 0; ar < 3; ar++)
                {
                    var parts = new List<string>();
                    for (int bd = 0; bd < 3; bd++)
                        if (st.Share(ar, bd) is { } sh)
                            parts.Add(MathF.Abs(sh.after - sh.before) < 0.005f ? $"{bands[bd]} {sh.before * 100:0}%" : $"{bands[bd]} {sh.before * 100:0}% -> {sh.after * 100:0}%");
                    if (parts.Count > 0) ImGui.TextDisabled($"{areas[ar]} sways: {string.Join(", ", parts)}");
                }
                ImGui.TextDisabled($"{st.Changed:N0} points changed.");
            }
        }
        if (changed) { s.Changed(); if (s.BonesOn) s.UpdateBones(); }
    }

    void DrawNewBones(Session s)
    {
        Theme.Section(Ico.Bone, "Bones and physics");
        DrawRidesOther(s);
        DrawAdvice(s);
        bool on = s.BonesOn;
        if (Theme.Check("Add hair bones##hbon", ref on))
        {
            if (on) { s.StartBones(); ShowBones(); }
            else s.StopBones();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("For hair with no bones or physics of its own (it sits still like a helmet).\n" +
                             "Best: put it on a game hairstyle's skeleton - the game's own bones and physics, as they are. Tailor picks the\n" +
                             "one that fits this hair best and adds only the EST edit that makes the game load it (as many hair mods do).\n" +
                             "Or new bones down each lock (Auto, or placed by you): Tailor then makes a skeleton and a physics file too.\n" +
                             "Either way the hair's weights are made fresh on the bones. The live preview shows it; Save puts it all in the\n" +
                             "hair's mod (every file backed up - Backups tab puts it back).");
        ImGui.SameLine();
        if (!on)
        {
            ImGui.TextDisabled("- for hair with no bones or physics");
            if (s.OldBones is { } ob)
                Theme.Wrapped($"Tailor gave this hair bones on {ob.When:d MMM}, before it kept the settings. Tick to set them again: it starts from the hair without them, so nothing doubles up. " +
                              (ob.Was.Model != null ? "Brush work on the hair since then has to be done again." : "Your other changes to the hair stay."), Theme.Muted);
            else if (s.Was != null && !s.AsSaved)
                Theme.Wrapped("Save takes Tailor's bones off this hair: it goes back to what it had before.", Theme.Peach);
            return;
        }
        if (ImGui.SmallButton("See them in the body view##hbview")) ShowBones();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens the body view on Hair: sway, with the bones drawn over the hair.");
        if (s.BonesFrom is { } from)
        {
            if (s.AsSaved) Theme.IconText(Ico.Check, $"The bones you gave this hair on {from:d MMM}, as you left them. Saving changes replaces them.", Theme.Mint, Theme.Cream);
            else Theme.Wrapped($"Changed from the bones you gave this hair on {from:d MMM}: saving replaces them (nothing doubles up).", Theme.Muted);
        }
        var b = s.Bones;
        bool changed = false;
        // sliders work the bones out again once let go (not on every step of a drag)
        void Done() { if (ImGui.IsItemDeactivatedAfterEdit()) changed = true; }
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Place them:");
        ImGui.SameLine();
        int way = b.OnHeld ? 0 : b.Game ? 1 : b.Manual ? 3 : 2;
        if (Theme.Segmented("hbway", new[] { "Held", "A game skeleton", "Auto", "Myself" }, ref way,
                new[] { "For long hair: twintails, hair down the front, hair down the back. It goes on the game's own long hair bones: it\n" +
                        "keeps the curve it was made with, each lock swings as one piece, and shapes on your chest, shoulders, arms and\n" +
                        "back keep it off you. The rest of the hair stays as it was made. Works for every race.\n" +
                        "Short hair (ear length, bobs) gets a short version: the top stays with your head and only the ends sway.",
                        "Recommended for other hair. The hair goes on the bones of one of the game's hairstyles, with that hairstyle's own physics -\n" +
                        "the collision with your head, shoulders and back, and the way each lock swings, exactly as the game made\n" +
                        "them. No new skeleton or physics file: just the EST edit that loads it (as some hair mods do).\n" +
                        "Tailor picks the hairstyle whose bones fit this hair best. The weights are made fresh on its bones\n" +
                        "(By height suits it), and you can paint them in the body view.",
                        "New bones of the hair's own: Tailor finds the locks from the hair's shape and makes a skeleton and a physics file.",
                        "New bones of the hair's own, where you put them in the body view: how many bones each lock has, how much of\n" +
                        "the hair rides it and how far round it, and how loose it swings." },
                new[] { Ico.Star, Ico.Game, Ico.Wand, Ico.Hand }))
        {
            if (way == 1) s.UseGameBest();
            else if (way == 0) s.UseHeld();
            else { b.Game = false; b.Held = false; b.Manual = way == 3; }
            s.KeepHairWeights = false;
            if (way != 3) s.Placing = false;
            changed = true;
            if (way != 2) ShowBones();
        }
        if (b.OnHeld)
        {
            DrawHeld(s);
            if (changed) s.UpdateBones();
            DrawBoneStatus(s, b);
            return;
        }
        if (b.Game)
        {
            DrawGameSkel(s, b, ref changed);
            if (changed) s.UpdateBones();
            DrawBoneStatus(s, b);
            return;
        }
        if (b.Manual) DrawLocks(s);
        else
        {
            // 0.2.3: Auto's locks as your own, to move, shorten or remove one by one (Place them: Myself)
            ImGui.BeginDisabled(s.AutoBusy);
            if (Theme.SoftButton(Ico.Hand, s.AutoBusy ? "Copying..." : "Edit these locks##hbedit")) { b.Manual = true; s.Placing = false; s.StartFromAuto(); ShowBones(); changed = true; }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("The locks Auto found become your own (Place them: Myself): drag any bone in the body view, shorten a lock,\n" +
                                 "change how many bones it has, how much of the hair rides it and how loose it swings - or remove it.");
            int locks = b.Chains, per = b.Bones;
            ImGui.SetNextItemWidth(200 * S);
            if (Theme.SliderInt("Locks##hbl", ref locks, 0, 12, locks == 0 ? "Auto" : "%d")) b.Chains = locks;
            Done();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How many chains of bones, spread round where the hair hangs (more where there's more hair).\nAuto: one every ~40 degrees round your head.");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160 * S);
            if (Theme.SliderInt("Bones each##hbb", ref per, 0, 10, per == 0 ? "Auto" : "%d")) b.Bones = per;
            Done();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Bones down each lock. Auto: about one every 8 cm. More = bends more smoothly.");
            float st = b.StartCm;
            ImGui.SetNextItemWidth(200 * S);
            if (Theme.SliderFloat("Start (cm)##hbs", ref st, -6f, 10f, "%.1f")) b.StartCm = MathF.Round(st * 2f) / 2f;
            Done();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Where the locks start to swing: 0 = level with the back of your head where it meets the neck.\nHigher: more of the hair swings. Lower: it stays on your head further down.");
            if (b.Like <= 0)
            {
                float sw = b.Swing * 100f;
                ImGui.SetNextItemWidth(200 * S);
                if (Theme.SliderFloat("Swing##hbsw", ref sw, 0f, 100f, "%.0f%%")) b.Swing = MathF.Round(sw) / 100f;
                Done();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How loose: more = bouncier, and each bone may swing further (20 - 60 degrees).");
                ImGui.SameLine();
            }
        }
        // 0.1.27: whose physics the new bones get
        DrawLike(s, b, ref changed);
        if (b.Like > 0)
        {
            ChestCheck(s, b, ref changed, "hbl");
            if (changed) s.UpdateBones();
            DrawBoneStatus(s, b);
            return;
        }
        float hd = b.Hold * 100f, wt = b.Weight * 100f;
        ImGui.SetNextItemWidth(160 * S);
        if (Theme.SliderFloat("Hold shape##hbh", ref hd, 0f, 100f, "%.0f%%")) b.Hold = MathF.Round(hd) / 100f;
        Done();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How much it springs back to the shape it was made in. 0% = hangs straight down.");
        if (b.Manual) ImGui.SameLine();
        ImGui.SetNextItemWidth((b.Manual ? 160 : 200) * S);
        if (Theme.SliderFloat("Heavy##hbw", ref wt, 10f, 100f, "%.0f%%")) b.Weight = MathF.Round(wt) / 100f;
        Done();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How heavy it hangs (the physics' gravity): more = falls back down faster after a swing.");
        ImGui.SameLine();
        bool col = b.Collide;
        if (Theme.Check("Keep off head & shoulders##hbc", ref col)) { b.Collide = col; changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The locks collide with your head - and with the neck and shoulders a game hair's physics uses -\nso they don't swing through you.");
        ImGui.SameLine();
        ChestCheck(s, b, ref changed, "hb");
        if (changed) s.UpdateBones();
        DrawBoneStatus(s, b);
    }

    /// <summary>0.2.15: long hair held: how much of the hair that is, and where to put right what was sorted wrong.</summary>
    void DrawHeld(Session s)
    {
        if (s.HeldIsShort) { DrawHeldShort(s); return; }
        // 0.2.79: what it does, and how, for someone who hasn't used it
        Theme.Wrapped("For long hair. The hair that hangs down swings in whole locks, keeps the curve it was made with, and is kept off your body. " +
                      "Strands that don't hang down stay as they were made.", Theme.Muted);
        if (ImGui.TreeNodeEx("How Held works##hbheldhow"))
        {
            void Say(string what) { ImGui.Bullet(); Theme.Wrapped(what, Theme.Muted); }
            Say("Tailor looks at each loose strand: does it hang in front, hang behind, or neither?");
            Say("Strands that hang go on the game's own long hair bones: three on each side in front, three down the back. The top of a strand stays with your head, and it swings more toward the ends.");
            Say("The physics on those bones keep the front off your chest and shoulders, and the back off your shoulders, arms and back.");
            Say("A ponytail or pigtails tied up high bend from where they're tied.");
            Say("Only the front: for hair whose back already moves well. Just the front is held, and the back keeps the weights and physics it came with.");
            Say("A strand that swings with the wrong part: See the groups, then put it right with the Groups brush.");
            Say("It works for every race and needs no other hair mod. How much it swings is on the Movement tab.");
            Say("Short hair, where nothing hangs down, gets a short version by itself: only its ends sway.");
            ImGui.TreePop();
        }
        if (s.Last is { } r && r.HairGroups.Count > 0)
        {
            int all = Math.Max(1, r.HairGroups.Values.Sum(g => g.group.Length));
            string Share(HairGroup g) => $"{100f * r.HairGroups.Values.Sum(x => x.group.Count(y => y == g)) / all:0}%";
            int held = r.HairHeld;
            if (held == 0)
            {
                // 0.2.23: said plainly, with the way out. 0.2.80: short hair has its own way (DrawHeldShort), so this is hair whose
                // strands hang only behind (with Only the front on), or that was sorted by hand
                Theme.Wrapped(s.Edit.Hair.HeldFrontOnly ? "Nothing hangs down in front on this hair, so Only the front holds nothing. Untick it to hold the back."
                                                        : "No strand of this hair is held, so saving changes nothing.", Theme.Peach);
                if (Theme.SoftButton(Ico.Game, "Use a game skeleton##hbheldgame")) { s.UseGameBest(); s.Edit.Hair.UseShort(); s.Changed(); s.UpdateBones(); }
            }
            else ImGui.TextWrapped($"Held in front: {Share(HairGroup.Front)} of the hair. Held behind: {Share(HairGroup.Back)}. The rest is as it was made.");
        }
        bool fo = s.Edit.Hair.HeldFrontOnly;
        if (Theme.Check("Only the front##hbfront", ref fo)) { s.Edit.Hair.HeldFrontOnly = fo; s.Changed(); s.UpdateBones(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Only the hair hanging in front goes on the game's side hair bones. The back and the rest keep\n" +
                                                    "exactly the weights and physics the hair came with. For hair whose back already moves well.");
        DrawHeldChest(s);
        bool bg = s.Edit.Hair.HeldBangs > 0f;
        if (Theme.Check("Bangs sway too##hbbangs", ref bg)) { s.Edit.Hair.HeldBangs = bg ? 1f : 0f; s.Changed(); s.UpdateBones(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("For bangs that stay stiff on your head. Their ends sway like short hair's, on the front bone of one\n" +
                                                    "of the game's short hairstyles, and the rest stays put. Bangs that already move keep their own movement.");
        if (bg)
        {
            float bm = s.Edit.Hair.HeldBangs * 100f;
            ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("How much##hbbangsmuch", ref bm, 30f, 200f, "%.0f%%")) { s.Edit.Hair.HeldBangs = Math.Clamp(MathF.Round(bm) / 100f, 0.3f, 2f); s.Changed(); }
        }
        if (Theme.SoftButton(Ico.Eye, "See the groups##hbheld"))
        {
            _p.ViewWindow.Show();
            _p.View.Mode = ViewMode.HairGroups; _p.View.Using = BodyView.Tool.Group;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens the body view with each group in its own colour. Pull apart spreads them out, and the Groups\n" +
                                                    "brush puts right anything that's in the wrong one (bangs that swing with a tail, for example).");
    }

    /// <summary>0.2.80: short hair held: what it does, the bones to pick from, and how much the ends sway.</summary>
    void DrawHeldShort(Session s)
    {
        var b = s.Bones;
        Theme.Wrapped("This hair is short (nothing hangs down), so it gets the short version: the top stays with your head and only the ends sway. " +
                      "It suits ear length hair, bobs and anything down to the neck.", Theme.Muted);
        if (ImGui.TreeNodeEx("How it works##hbshorthow"))
        {
            void Say(string what) { ImGui.Bullet(); Theme.Wrapped(what, Theme.Muted); }
            Say("The hair goes on the bones of one of the game's own short hairstyles: one in front, one on each side, one behind.");
            Say("Tailor finds where the hair ends all the way round your head. The closer to the ends, the more it sways: most behind, less at the sides, least in front.");
            Say("How much was measured on short hairs that move well.");
            Say("Each set of bones swings its own way, so try a few. Tailor starts with the set the hair was made on, if that's a good one.");
            Say("It works for every race and needs no other hair mod.");
            ImGui.TreePop();
        }
        int cur = s.BoneFiles!.GameSkel;
        string Name(int n) => $"h{n:D4}" + (Array.IndexOf(ShortHeld.Good, n) >= 0 ? "  (good short hairs use it)" : "");
        ImGui.SetNextItemWidth(Math.Min(360 * S, ImGui.GetContentRegionAvail().X - 80 * S));
        if (ImGui.BeginCombo("Bones##hbshort", Name(cur) + (b.ShortSkel == 0 ? "  - picked for you" : ""), ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable("Pick for me##hbshort0", b.ShortSkel == 0)) { b.ShortSkel = 0; s.UpdateBones(); }
            foreach (int n in s.ShortSkels)
                if (ImGui.Selectable($"{Name(n)}##hbshort{n}", b.ShortSkel == n)) { b.ShortSkel = n; s.UpdateBones(); }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The game's short hair bones for your race: the ones good short hairs use first, then the rest.\nOnly how it swings changes, not the hair's shape.");
        float much = s.Edit.Hair.ShortSway * 100f;
        ImGui.SetNextItemWidth(260 * S);
        if (Theme.SliderFloat("Ends sway##hbshortmuch", ref much, 30f, 130f, "%.0f%%")) { s.Edit.Hair.ShortSway = Math.Clamp(MathF.Round(much) / 100f, 0.3f, 1.3f); s.Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How much the ends let go of your head. 100% = like the good short hairs. Less = calmer, more = looser.");
        if (Theme.SoftButton(Ico.Eye, "See the sway##hbshortsee")) ShowBones();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens the body view, coloured by how much each part of the hair sways.");
    }

    List<HairPartCheck>? _ownCheck; HairRig? _ownCheckRig; MdlFile? _ownCheckModel;
    /// <summary>0.1.28: what each part rides on the bones the hair will have - a game skeleton loaded for it, its own weights kept
    /// (worked out once per skeleton).</summary>
    List<HairPartCheck>? CheckOn(Session s)
    {
        if (!s.KeepHairWeights || s.Model == null || s.WorkRig is not { } rig || ReferenceEquals(rig, s.Rig)) return null;
        if (!ReferenceEquals(rig, _ownCheckRig) || !ReferenceEquals(s.Model, _ownCheckModel))
        {
            _ownCheckRig = rig; _ownCheckModel = s.Model;
            try { _ownCheck = Hair.Check(s.Model, rig); } catch { _ownCheck = null; }
        }
        return _ownCheck;
    }

    /// <summary>0.1.28: a hair whose weights already ride another hairstyle's bones (a port, a mashup): the plain fix is to load
    /// that hairstyle's skeleton with it - the EST edit alone - and keep its weights.</summary>
    void DrawRidesOther(Session s)
    {
        var rig = s.Rig; var check = s.HairCheckAsOpened;
        if (rig == null || check == null) return;
        var by = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in check)
            foreach (var set in c.Sets)
                if (set != rig.ExSet) by[set] = by.GetValueOrDefault(set) + c.Points;
        if (by.Count == 0) return;
        s.LoadGameSkels();
        var list = s.GameSkels;
        if (list == null) return;
        int skel = by.OrderByDescending(kv => kv.Value).Select(kv => int.TryParse(kv.Key, out int n) ? n : -1).FirstOrDefault(n => n > 0 && list.Any(g => g.skel == n));
        if (skel <= 0) return;
        if (s.BonesOn && s.Bones.OnHeld) return;        // 0.2.81: Held loads its own bones and makes the weights for them
        if (s.BonesOn && s.Bones.Game && s.Bones.GameSkel == skel && s.KeepHairWeights)
        {
            Theme.IconText(Ico.Check, $"This hair loads hairstyle h{skel:D4}'s skeleton now, and keeps its own weights.", Theme.Mint, Theme.Cream);
            return;
        }
        Theme.Starred($"This hair's weights are on hairstyle h{skel:D4}'s bones - and your character isn't loading them.");
        Theme.Wrapped("The plain fix: load that skeleton with this hair. Its weights then work the way they were made, with the game's own physics - " +
                      "only an EST edit is saved." + (by.Count > 1 ? " Weights on other hairstyles' bones move onto the nearest of its bones." : ""), Theme.Muted);
        if (Theme.SoftButton(Ico.Star, $"Load h{skel:D4}'s skeleton##hbrides")) { s.UseGameSkelKeeping(skel, by.Count > 1); ShowBones(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Turns on Add hair bones > A game skeleton with that skeleton, and leaves the weights as made\n(or Moved onto your bones, when some ride another hairstyle's too).");
        ImGui.Spacing();
    }

    /// <summary>One line of the game-skeleton lists: its number, how much of the open hair its bones reach (once worked out), how
    /// many bones it moves and the hairstyles that load it, and a tag for the best match / the one the hair loads now.</summary>
    static string SkelLabel(Session s, (int skel, List<int> sets, int moving) g, int best)
    {
        string fit = s.GameFitsReady && s.GameFits!.TryGetValue(g.skel, out var f) ? $"reaches {f.Cover * 100:0}% of the hair, " : "";
        string tag = g.skel == best ? "   (best match)" : g.skel == s.OwnHairSkel ? "   (this hair loads it now)" : "";
        return $"h{g.skel:D4} - {fit}{g.moving} moving bone{(g.moving == 1 ? "" : "s")} (hairstyle{(g.sets.Count == 1 ? "" : "s")} {string.Join(", ", g.sets.Take(4))}{(g.sets.Count > 4 ? "..." : "")}){tag}";
    }

    /// <summary>0.1.27: the new bones' physics - Tailor's sliders, or like a game hairstyle's (its collision shapes, each lock's settings).</summary>
    void DrawLike(Session s, HairBoneSettings b, ref bool changed)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Physics:");
        ImGui.SameLine();
        int like = b.Like != 0 ? 0 : 1;
        if (Theme.Segmented("hblk", new[] { "Like a game hairstyle", "Tailor's sliders" }, ref like,
                new[] { "Recommended. Your bones get the physics of one of the game's hairstyles: its collision shapes (what keeps its\n" +
                        "hair moving round your head, shoulders and back instead of through them), how loose, heavy and springy each\n" +
                        "of its locks is, and the springs and links between its locks. Each of your locks takes after the game lock\n" +
                        "nearest it (or the one it was copied from: Copy its locks).",
                        "Swing, Hold shape, Heavy and Keep off head & shoulders below - a simple physics of Tailor's own." },
                new[] { Ico.Game, Ico.Sliders }))
        {
            if (like == 1) { if (b.Like > 0) changed = true; b.Like = 0; }
            else if (b.Like == 0) b.Like = -1;
        }
        if (b.Like == 0) return;
        s.LoadGameSkels();
        if (s.GameSkels == null) { ImGui.TextDisabled("Reading the game's hair skeletons..."); return; }
        if (s.GameSkels.Count == 0) { Theme.Wrapped("No game hair skeletons with physics found for your race.", Theme.Peach); b.Like = 0; return; }
        s.LoadGameFits();
        var list = s.RankedGameSkels();
        int best = s.GameFitsReady ? list[0].skel : 0;
        if (b.Like <= 0 || list.All(g => g.skel != b.Like))
        {
            // first time: the one that fits this hair best (once that's known)
            if (!s.GameFitsReady && s.GameFitsBusy) { Theme.IconText(Ico.Refresh, Session.FindingNote, Theme.Bright, Theme.Muted); return; }
            b.Like = list[0].skel;
            changed = true;
        }
        var cur = list.First(g => g.skel == b.Like);
        ImGui.SetNextItemWidth(Math.Min(520 * S, ImGui.GetContentRegionAvail().X - 60 * S));
        if (ImGui.BeginCombo("Like##hblks", SkelLabel(s, cur, best), ImGuiComboFlags.HeightLarge))
        {
            foreach (var g in list)
                if (ImGui.Selectable(SkelLabel(s, g, best) + "##hblk" + g.skel, g.skel == b.Like)) { b.Like = g.skel; changed = true; }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The game hairstyle whose physics your bones get - the ones whose locks lie closest to this hair come first.\n" +
                                                    "A long hairstyle's suits long hair (its shapes reach down your back and shoulders).");
        ImGui.BeginDisabled(s.AutoBusy);
        if (ImGui.SmallButton("Copy its locks##hblkcopy")) { s.StartFromGame(b.Like); ShowBones(); }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Replace your locks with this skeleton's (Place them: Myself), each with its own lock's physics -\n" +
                                                    "then move their bones into your hair in the body view. Undo puts yours back.");
        ImGui.SameLine();
        Dim("Swing / Hold / Heavy: as the game has them.");
    }

    /// <summary>0.1.25: which of the game's hair skeletons the hair goes on. 0.1.28: best fit first, picked for you until you pick.</summary>
    void DrawGameSkel(Session s, HairBoneSettings b, ref bool changed)
    {
        s.LoadGameSkels();
        if (s.GameSkels == null) { ImGui.TextDisabled("Reading the game's hair skeletons..."); return; }
        if (s.GameSkels.Count == 0) { Theme.Wrapped("No game hair skeletons with physics found for your race.", Theme.Peach); return; }
        s.LoadGameFits();
        var list = s.RankedGameSkels();
        bool ready = s.GameFitsReady;
        int best = ready ? list[0].skel : 0;
        // a pick that isn't in the list (another race's, an older one): back to the best match
        if (!s.GameSkelAuto && (b.GameSkel <= 0 || list.All(g => g.skel != b.GameSkel))) { s.GameSkelAuto = true; changed = true; }
        if (s.GameSkelAuto)
        {
            if (!ready) { Theme.IconText(Ico.Refresh, Session.FindingNote, Theme.Bright, Theme.Muted); return; }
            if (b.GameSkel != best) { changed = true; return; }       // the session takes the best match (UpdateBones)
        }
        var cur = list.First(g => g.skel == b.GameSkel);
        ImGui.SetNextItemWidth(Math.Min(520 * S, ImGui.GetContentRegionAvail().X - 80 * S));
        if (ImGui.BeginCombo("Skeleton##hbgs", SkelLabel(s, cur, best), ImGuiComboFlags.HeightLarge))
        {
            foreach (var g in list)
                if (ImGui.Selectable(SkelLabel(s, g, best) + "##hbg" + g.skel, g.skel == b.GameSkel)) { b.GameSkel = g.skel; s.GameSkelAuto = false; s.KeepHairWeights = false; changed = true; }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The game's hair skeletons for your race that have physics - the ones whose bones lie closest to this hair first.\n" +
                                                    "\"Reaches\" = how much of the hair that hangs is within 7 cm of one of its locks. More moving bones = more\n" +
                                                    "places for the hair to bend. Look at its bones in the body view (Hair: sway).");
        if (ready && s.GameFits!.TryGetValue(cur.skel, out var f))
        {
            if (cur.skel == best) Theme.Starred(s.GameSkelAuto ? "Best match, picked for you." : "Best match.");
            else
            {
                if (ImGui.SmallButton("Best match##hbgbest")) { s.UseGameBest(); changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Back to the game hairstyle whose bones fit this hair best.");
            }
            ImGui.SameLine();
            Dim($"Its bones reach {f.Cover * 100:0}% of {(f.Short ? "the hair" : "the hair that hangs")}; {f.Used * 100:0}% of them have hair by them.");
            if (f.Cover < 0.6f)
                Theme.Wrapped("A fair bit of this hair is out of its bones' reach - those parts would stay still. \"Copy it to edit\" gives you its locks to drag into the hair, and they keep its physics.", Theme.Peach);
        }
        if (Theme.SoftButton(Ico.Eye, "See them##hbgsee")) ShowBones();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens the body view on Hair: sway, with this skeleton's bones drawn over the hair.");
        ImGui.SameLine();
        // 0.1.27: your own copy of it, to edit
        ImGui.BeginDisabled(s.AutoBusy);
        if (Theme.SoftButton(Ico.Copy, "Copy it to edit##hbgcopy")) { s.StartFromGame(b.GameSkel); ShowBones(); }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("For hair shaped unlike any game hairstyle: your own copy of this skeleton's locks (Place them: Myself) -\n" +
                             "move their bones into your hair, pose them, add, mirror or remove locks - with its physics (its collision\n" +
                             "with your head and body, how each lock swings, the springs between its locks). Saved as the hair's own\n" +
                             "skeleton + physics files.");
        ImGui.SameLine();
        ImGui.TextDisabled(s.AutoBusy ? "copying..." : "- its locks as yours, with its physics");
    }

    // ------------------------------------------------------------------ hair: how it moves (0.1.29)
    static readonly (string name, float bounce, float swing, float heavy, float wind, float shape, string tip)[] MovePresets =
    {
        ("As it is", 1f, 1f, 1f, 1f, 1f, "Exactly as its physics has it."),
        ("Floaty", 1.4f, 1.2f, 0.8f, 1.4f, 0.8f, "Light and airy: swings a little longer and further, catches more wind."),
        ("Bouncy", 1.8f, 1.3f, 1f, 1f, 0.7f, "Lively: keeps bouncing after you stop."),
        ("Heavy", 0.7f, 0.9f, 1.5f, 0.6f, 1f, "Thick, weighty hair: falls back fast and settles quickly."),
        ("Calm", 0.5f, 0.6f, 1f, 0.5f, 1.6f, "Moves only a little and keeps its shape."),
    };

    /// <summary>How the hair moves: changes on top of the physics its bones have - a game hairstyle's (then the hair gets its
    /// own copy), the one your new bones take after, or the hair's own physics file.</summary>
    void DrawMovement(Session s)
    {
        Theme.Section(Ico.Wind, "How it moves");
        var b = s.Bones;
        if (s.BonesOn && !b.Game && b.Like == 0)
        {
            Theme.Wrapped("These bones use Tailor's own simple physics: its Swing, Hold shape and Heavy sliders are on the Bones tab. " +
                          "Pick \"Like a game hairstyle\" there and these sliders work on that physics instead.", Theme.Muted);
            return;
        }
        string what = !s.BonesOn ? (s.OwnHairSkel > 0 ? $"the physics this hair has now (hair skeleton h{s.OwnHairSkel:D4})" : "")
                    : s.HeldIsShort ? $"the physics of game hairstyle skeleton h{s.BoneFiles!.GameSkel:D4}"
                    : b.Game ? (b.GameSkel > 0 ? $"the physics of game hairstyle skeleton h{b.GameSkel:D4}" : "the game hairstyle's physics")
                    : $"the game physics your bones take after (h{Math.Max(0, b.Like):D4})";
        if (what.Length == 0)
        {
            Theme.Wrapped(s.Rig is { HairSkel: > 0 } ? "Wear this hair to change how it moves - its physics is read from your character."
                                                      : "This hair has no bones of its own that move, so there's nothing to change yet. Give it bones first: the Bones tab.", Theme.Peach);
            return;
        }
        Theme.Wrapped($"Changes on top of {what}. 100% = as it is. Every lock keeps its own shapes and limits - only how lively it is changes.", Theme.Muted);
        ImGui.Spacing();
        bool changed = false;
        // 0.2.22: which hair the sliders change - all of it, or only the locks in front / behind (on top of "All of it")
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Which hair");
        ImGui.SameLine(170 * S);
        string[] areaTips = { "Every lock.", "Only the locks that hang in front of you, on top of All of it.", "Only the locks that hang behind you, on top of All of it." };
        string[] areaNames = { "All of it", b.Front.Any ? "Front *" : "Front", b.Back.Any ? "Back *" : "Back" };
        Theme.Segmented("mva", areaNames, ref _moveArea, areaTips);
        var area = _moveArea == 1 ? b.Front : _moveArea == 2 ? b.Back : null;
        float tb = area?.Bounce ?? b.TuneBounce, ts = area?.Swing ?? b.TuneSwing, th = area?.Heavy ?? b.TuneHeavy, tw = area?.Wind ?? b.TuneWind, tsh = area?.Shape ?? b.TuneShape;
        if (b.OnHeld && s.Edit.Hair.HeldFrontOnly)
            Dim("Only the front is held: these change the game's bones it hangs on. The bones it came with keep their physics as they are.");
        if (area != null) Dim(_moveArea == 1 ? "The locks in front of you, on top of All of it (100% = as All of it makes them)."
                                                           : "The locks behind you, on top of All of it (100% = as All of it makes them).");
        ImGui.Spacing();
        static bool Near(float a, float c) => MathF.Abs(a - c) < 0.005f;
        int pick = Array.FindIndex(MovePresets, p => Near(p.bounce, tb) && Near(p.swing, ts) && Near(p.heavy, th) && Near(p.wind, tw) && Near(p.shape, tsh));
        if (Theme.Segmented("mvp", MovePresets.Select(p => p.name).ToArray(), ref pick, MovePresets.Select(p => p.tip).ToArray()))
        {
            var p = MovePresets[pick];
            tb = p.bounce; ts = p.swing; th = p.heavy; tw = p.wind; tsh = p.shape;
            changed = true;
        }
        ImGui.Spacing();
        // a row: sticker, name, slider (the files are made again when it's let go, not on every step of a drag)
        bool Row(Ico icon, string label, ref float value, string tip)
        {
            ImGui.AlignTextToFramePadding();
            Theme.Icon(icon);
            ImGui.SameLine(0, 6 * S);
            ImGui.TextUnformatted(label);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
            ImGui.SameLine(170 * S);
            ImGui.SetNextItemWidth(Math.Max(140 * S, Math.Min(420 * S, ImGui.GetContentRegionAvail().X - 8 * S)));
            float v = value * 100f;
            if (Theme.SliderFloat("##mv" + label, ref v, 25, 200, "%.0f%%")) value = MathF.Round(v / 5f) * 5f / 100f;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip + "\nCtrl+click to type a number.");
            return ImGui.IsItemDeactivatedAfterEdit();
        }
        changed |= Row(Ico.Jelly, "Bounce", ref tb, "How long it keeps swinging after you stop. More = bouncier (its damping is divided by this).");
        changed |= Row(Ico.Move, "Swing", ref ts, "How far each bone may swing from where it was made. Less = it stays closer to its shape.");
        changed |= Row(Ico.Leaf, "Heavy", ref th, "How hard it's pulled down. More = it falls back faster and hangs straighter.");
        changed |= Row(Ico.Wind, "Wind", ref tw, "How much the wind (and running) blows it about.");
        changed |= Row(Ico.Bow, "Keeps its shape", ref tsh, "How strongly each bone springs back to the shape the hair was made in.");
        if (area != null) { area.Bounce = tb; area.Swing = ts; area.Heavy = th; area.Wind = tw; area.Shape = tsh; }
        else { b.TuneBounce = tb; b.TuneSwing = ts; b.TuneHeavy = th; b.TuneWind = tw; b.TuneShape = tsh; }
        ChestCheck(s, b, ref changed, "mv");
        if (changed) s.UpdateBones();
        ImGui.Spacing();
        if (!b.Tuned) Dim("As it is - nothing is added to the mod for how it moves.");
        else
        {
            Theme.Wrapped(!s.BonesOn ? "Save puts a copy of the hair's physics file, changed this way, in its mod (the file as it was goes to Backups)."
                          : b.Game ? $"Save gives the hair its own copy of skeleton h{b.GameSkel:D4} and a physics file changed this way - the game's own hairstyle stays as it is."
                          : "The changes go into the physics file made for your bones.", Theme.Mint);
            if (Theme.SoftButton(Ico.Undo, "Back to as it is##mvreset")) { b.ResetTune(); s.UpdateBones(); }
        }
        if (s.BoneNote.Length > 0 && s.BoneNote != Session.FindingNote) Theme.Wrapped(s.BoneNote, Theme.Peach);
        ImGui.Spacing();
        Dim("Watch it on your character: run and stop, jump, turn on the spot.");
    }

    int _moveArea;       // 0.2.22: Movement's sliders change 0 all the hair, 1 the front locks, 2 the back ones

    // ------------------------------------------------------------------ hair: which parts hide under hats (0.1.29)
    void DrawUnderHats(Session s, MdlFile? m, ref bool changed)
    {
        Theme.Section(Ico.Hat2, "Under hats");
        Theme.Wrapped("A hat that hides the top of the hair hides the parts ticked here and leaves the rest showing. Tick the hair that sits on top of your head " +
                      "(the crown, a fringe that pokes through) and leave what hangs below a hat. With nothing ticked, such hats hide none of this hair.", Theme.Muted);
        if (m == null) return;
        var lod0 = m.LodMeshes(0).ToList();
        ImGui.Spacing();
        if (ImGui.BeginTable("##underhats", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Part", ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn("Under a hat", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableHeadersRow();
            for (int k = 0; k < lod0.Count; k++)
            {
                int mi = lod0[k];
                var me = m.Meshes[mi];
                string mat = me.MaterialIndex < m.MaterialNames.Count ? Path.GetFileNameWithoutExtension(m.MaterialNames[me.MaterialIndex]) : "?";
                bool was = m.MeshHasAttribute(mi, GearEditor.HatAttribute);
                bool now = s.Edit.HatHide.TryGetValue(k, out var o) ? o : was;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                if (ImGui.Selectable($"Part {k + 1} - {mat} ({me.VertexCount:N0})##uh{k}", _piece == k)) _piece = _piece == k ? -1 : k;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click to pick this part - the body view shows it in yellow (Piece: placing).");
                ImGui.TableNextColumn();
                if (!m.MeshTakesAttributes(mi)) ImGui.TextDisabled("can't be marked");
                else if (Theme.Check($"Hides##uhc{k}", ref now))
                {
                    if (now == was) s.Edit.HatHide.Remove(k); else s.Edit.HatHide[k] = now;
                    changed = true;
                }
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                if (now != was) ImGui.TextColored(Theme.Gold, now ? "will hide (not saved yet)" : "will show (not saved yet)");
                else ImGui.TextDisabled(was ? "hides now" : "shows now");
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
        Dim("To check: wear a hat. Nothing hides? The hat's own switch is on the hat: open it > Hair / Hats > This hat and your hair.");
    }

    // ------------------------------------------------------------------ hats: the hat's own switches (the game's EQP table, 0.1.29)
    HatSwitches.State? _hs; string _hsFor = "", _hsNote = ""; bool _hsBusy;

    static readonly (ulong flag, string label, string tip)[] HatFlags =
    {
        (Eqp.HeadHideScalp, "Hides the top of the hair", "While this hat is on, the hair's parts marked to hide under hats disappear (Penumbra: Hide Scalp).\nWhich parts those are is set on the hair: open the hair > Hair / Hats > Hats."),
        (Eqp.HeadHideHair, "Hides all the hair", "While this hat is on, all of the hair disappears (Penumbra: Hide Hair) - for helmets and hoods."),
        (Eqp.HeadShowVieraHat, "Shows on Viera", "Most hats don't show on Viera at all. On: this one does (Penumbra: Show on Viera)."),
        (Eqp.HeadShowHrothgarHat, "Shows on Hrothgar", "Most hats don't show on Hrothgar at all. On: this one does (Penumbra: Show on Hrothgar)."),
        (Eqp.HeadShowEarViera, "Viera ears stay", "Off: the hat hides Viera ears (Penumbra: Show Ears (Viera))."),
        (Eqp.HeadShowEarMiqote, "Miqo'te ears stay", "Off: the hat hides Miqo'te ears (Penumbra: Show Ears (Miqo'te))."),
        (Eqp.HeadShowEarAuRa, "Au Ra horns stay", "Off: the hat hides Au Ra horns (Penumbra: Show Ears (Au Ra))."),
        (Eqp.HeadShowEarHuman, "Other ears stay", "Hyur, Elezen, Lalafell, Roegadyn (Penumbra: Show Ears (Human))."),
        (Eqp.HeadDisableBangsPhysics, "Fringe holds still", "The fringe stops swinging while this hat is on (Penumbra: Disable Hair Physics (Bangs)) - so it doesn't swing through the brim."),
        (Eqp.HeadDisableHairPhysics, "Sides and back hold still", "The rest of the hair stops swinging while this hat is on (Penumbra: Disable Hair Physics (Sides, Back))."),
    };

    void DrawHatSwitches(WornModel item)
    {
        if (Eqp.HatSetId(item.GamePaths) < 0) return;
        Theme.Section(Ico.Hat2, "This hat and your hair");
        if (_hsFor != item.FullPath && !_hsBusy)
        {
            _hsFor = item.FullPath; _hs = null; _hsBusy = true; _hsNote = "";
            string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
            Task.Run(() =>
            {
                try { var t = _p.EqpTable(); _hs = t == null ? null : HatSwitches.Read(t, modRoot, item.RelPath, item.GamePaths); }
                catch (Exception e) { _hsNote = "Couldn't read this hat's switches: " + e.Message; }
                finally { _hsBusy = false; }
            });
        }
        if (_hs is not { } hs) { Theme.Wrapped(_hsNote.Length > 0 ? _hsNote : "Reading this hat's switches...", Theme.Muted); return; }
        Theme.Wrapped($"The game's switches for this hat (item e{hs.SetId:D4}). A tick changes one right away: an EQP edit in \"{hs.Option}\" of {item.ModName}, " +
                      "backed up first. Every outfit using this hat in your collection gets it.", Theme.Muted);
        bool busy = _hsBusy;
        if (busy) ImGui.BeginDisabled();
        float colW = 250 * S;
        int cols = Math.Max(1, (int)(ImGui.GetContentRegionAvail().X / colW));
        for (int i = 0; i < HatFlags.Length; i++)
        {
            var (flag, label, tip) = HatFlags[i];
            if (i % cols != 0) ImGui.SameLine(i % cols * colW);
            bool on = hs.Has(flag);
            if (Theme.Check(label + "##hsw" + i, ref on)) SetHatSwitch(item, flag, on, label);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tip);
        }
        if (busy) ImGui.EndDisabled();
        if (_hsNote.Length > 0) Theme.Wrapped(_hsNote, _hsNote.StartsWith("Done") ? Theme.Mint : Theme.Peach);
    }

    void SetHatSwitch(WornModel item, ulong flag, bool on, string label)
    {
        _hsBusy = true; _hsNote = "";
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        Task.Run(() =>
        {
            try
            {
                var t = _p.EqpTable() ?? throw new IOException("the game's equipment table couldn't be read");
                var fix = HatSwitches.Set(t, modRoot, item.RelPath, item.GamePaths, flag, on);
                if (fix is { } f)
                {
                    if (f.before.Length > 0)
                        _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, new Dictionary<string, byte[]> { [f.file] = f.now },
                                           new Dictionary<string, string> { [f.file] = BackupStore.Sha(f.before) }, $"hat: \"{label}\" turned {(on ? "on" : "off")}");
                    else BackupStore.WriteAtomic(Path.Combine(modRoot, f.file), f.now);
                }
                _hs = HatSwitches.Read(t, modRoot, item.RelPath, item.GamePaths);
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    _p.Penumbra.ReloadMod(item.ModDir);
                    _p.Penumbra.RedrawPlayer();
                    _hsNote = _hs is { } now && now.Has(flag) == on ? $"Done - \"{label}\" is {(on ? "on" : "off")} for this hat now (saved into {item.ModName})."
                                                                    : "It didn't change - another mod may set this hat's switches.";
                });
            }
            catch (Exception e) { _hsNote = "Couldn't change the switch: " + e.Message; }
            finally { _hsBusy = false; }
        });
    }

    /// <summary>What the new bones came to (or why not).</summary>
    void DrawBoneStatus(Session s, HairBoneSettings b)
    {
        var warn = Theme.Peach;
        if (s.BoneBusy) ImGui.TextDisabled(b.Game ? "Reading the game's skeleton..." : "Working out the bones...");
        else if (b.OnHeld && s.BoneNote.Length == 0 && s.BoneFiles is { HeldFor: not null })
        {
            if (s.LastBones is not { HeldShort.Length: > 0 } lb) return;
            Dim("The hair is " + lb.HeldShort + (b.Tuned ? ", its movement changed (Movement tab)." : ". How it swings can be changed on the Movement tab."));
            Dim(lb.EstOnly ? "Save adds only the EST edit to the hair's mod: the game loads that skeleton and its physics with this hairstyle."
                                          : "Save adds the hair's own skeleton, its physics and the EST edit that loads them.");
        }
        else if (b.Game && s.BoneNote.Length == 0 && s.BoneFiles is { GameSkel: > 0 } gf && s.WorkRig is { } gr)
        {
            var names = Est.Names(gf.Race);
            var moving = gr.Moving().Select(x => x.Name).ToList();
            ImGui.TextWrapped($"On the game's hair skeleton h{gf.GameSkel:D4} for {(names is { } n ? n.race + " " + n.gender : gf.Race)} hairstyle {gf.HairSet}: " +
                              $"{moving.Count} bones the hair can ride ({string.Join(", ", moving.Select(Short))}).");
            Theme.Wrapped(!gf.EstOnly ? "Its movement is changed (Movement tab): Save adds the hair's own copy of that skeleton, a physics file with the changes, and the EST edit that loads them."
                               : gf.Skel == s.OwnHairSkel ? "This hair loads that skeleton already - nothing but the hair's weights changes."
                               : "Save adds only the EST edit to the hair's mod - the game loads that skeleton and its physics with this hairstyle.", Theme.Muted);
            Theme.Wrapped(s.KeepHairWeights ? "The hair keeps the weights it was made with (The whole hair > Weights, below, changes that)."
                                                 : "The weights below are made fresh on its bones. Paint them in the body view (Hair: sway, Paint brush).", Theme.Muted);
        }
        else if (s.BoneNote.Length > 0) { if (!(b.Manual && s.Locks.Count == 0) && s.BoneNote != Session.FindingNote) Theme.Wrapped(s.BoneNote, warn); }
        else if (s.BonePlan is { } pl && s.BoneFiles is { } f)
        {
            var names = Est.Names(f.Race);
            ImGui.TextWrapped($"{pl.Chains.Count} lock{(pl.Chains.Count == 1 ? "" : "s")}, {pl.BoneCount} bones ({string.Join(", ", pl.Chains.Select(c => $"{c.Zone} {c.Names.Count}"))}) - " +
                              $"skeleton h{f.Skel:D4} for {(names is { } n ? n.race + " " + n.gender : f.Race)} hairstyle {f.HairSet}: {f.Made}.");
            Dim(f.Added ? $"Your hair already loads skeleton h{f.Skel:D4} - the new bones join it (its EST entry stays)."
                                       : "Save adds the skeleton, its physics and an EST edit to the hair's mod - the game loads them with this hairstyle.");
            if (pl.BoneCount > 56) ImGui.TextColored(warn, $"{pl.BoneCount} bones is a lot: a part of the hair can use 64 bones at most (the report says if any point lost one).");
            foreach (var n2 in f.Notes)
                if (n2.StartsWith("Physics like", StringComparison.Ordinal)) ImGui.TextDisabled(n2); else ImGui.TextColored(warn, n2);
            Dim(pl.Manual ? "The weights below are made fresh on your locks; hair out of every lock's reach keeps the weights it had."
                                         : "The weights below are made fresh on the new bones.");
        }
    }

    /// <summary>A hair bone's name without its hairstyle part (j_ex_h0160_ke_a -> ke_a, j_kami_f_l -> kami_f_l).</summary>
    public static string Short(string n)
    {
        var m = System.Text.RegularExpressions.Regex.Match(n, @"^j_ex_h\d{4}_(.+)$");
        return m.Success ? m.Groups[1].Value : n.StartsWith("j_", StringComparison.Ordinal) ? n.Substring(2) : n;
    }

    /// <summary>0.1.26: the bones the hair can ride, in order down each lock, and which hair each one carries (any near it, a side
    /// of your head, or a part of the piece) - e.g. one lock's bones for the left pigtail, another's for the right.</summary>
    void DrawBoneHair(Session s, HairSettings h, MdlFile? m, ref bool changed)
    {
        var rig = s.WorkRig;
        if (rig == null) return;
        var moving = rig.Moving().Select(b => b.Name).ToList();
        if (moving.Count == 0) return;
        var order = rig.InOrder(moving);
        var lod = m?.LodMeshes(0).ToList() ?? new List<int>();
        string PartLabel(int k) => m == null || k < 0 || k >= lod.Count ? $"Part {k + 1}"
            : $"Part {k + 1} - {(m.Meshes[lod[k]].MaterialIndex < m.MaterialNames.Count ? Path.GetFileNameWithoutExtension(m.MaterialNames[m.Meshes[lod[k]].MaterialIndex]) : "?")}";
        int set = moving.Count(n => h.BoneHair.TryGetValue(n, out var a) && a.Length > 0);
        if (!ImGui.TreeNode($"Which hair each bone carries ({(set == 0 ? "each takes the hair nearest it" : $"{set} of {moving.Count} set")})###hbh")) return;
        ImGui.TextDisabled("Top to bottom down each lock. Set a bone (it sets the ones below it too; Shift: just that one):\n" +
                           "hair you give some bone rides only those bones, the rest rides the bones left on Any.");
        var opts = new List<string> { "", "L", "R", "F", "B" };
        for (int k = 0; k < lod.Count; k++) opts.Add("p" + k);
        if (ImGui.BeginTable("##hbhair", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 24);
            ImGui.TableSetupColumn("Bone", ImGuiTableColumnFlags.WidthFixed, 170);
            ImGui.TableSetupColumn("Carries", ImGuiTableColumnFlags.WidthFixed, 230);
            ImGui.TableHeadersRow();
            int lastLock = -1;
            for (int i = 0; i < order.Count; i++)
            {
                var (name, depth, lockNo) = order[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextDisabled(lockNo != lastLock ? $"{lockNo + 1}" : "");
                lastLock = lockNo;
                ImGui.TableNextColumn();
                if (depth > 0) ImGui.Indent(depth * 10f);
                bool shown = _p.View.ShowBone == name;
                if (ImGui.Selectable(Short(name) + "##hbs" + name, shown))
                {
                    _p.View.ShowBone = shown ? "" : name;
                    if (!shown) { _p.ViewWindow.Show(); _p.View.Mode = ViewMode.HairSway; }
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(name + "\nClick: see it on the hair in the body view (red = rides it).");
                if (depth > 0) ImGui.Unindent(depth * 10f);
                ImGui.TableNextColumn();
                string cur = h.BoneHair.GetValueOrDefault(name, "");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##hbc" + name, HairSettings.HairLabel(cur, PartLabel)))
                {
                    foreach (var o in opts)
                        if (ImGui.Selectable(HairSettings.HairLabel(o, PartLabel) + "##hbo" + name + o, o == cur))
                        {
                            var to = ImGui.GetIO().KeyShift ? new List<string> { name } : rig.Below(moving, name);
                            foreach (var b in to) { if (o.Length == 0) h.BoneHair.Remove(b); else h.BoneHair[b] = o; }
                            changed = true;
                        }
                    ImGui.EndCombo();
                }
            }
            ImGui.EndTable();
        }
        if (set > 0 && ImGui.SmallButton("All back to Any##hbclr"))
        {
            foreach (var n in moving) h.BoneHair.Remove(n);
            changed = true;
        }
        ImGui.TreePop();
    }

    /// <summary>Opens the body view on Hair: sway (with the Bones tool, for locks placed by hand).</summary>
    void ShowBones()
    {
        _p.ViewWindow.Show();
        _p.View.Mode = ViewMode.HairSway;
        if (_p.Session.Bones.Manual) _p.View.Using = BodyView.Tool.Bones;
    }

    List<Vector3>? _resampleFrom;                // a lock's points as they were when its Bones slider was grabbed

    /// <summary>The locks placed by hand: add (then click the hair in the body view), mirror, remove, start from Auto, undo; per lock
    /// its bones, how much of the hair rides it, how far round, and how loose it swings.</summary>
    /// <summary>0.2.3: a lock's full shape from before its Length slider first cut it, and what the cut left - kept after you let go,
    /// so it can be lengthened again; dropped once the lock is changed any other way (moved, re-boned, undone, removed).</summary>
    sealed class LockShape
    {
        public readonly List<Vector3> Points; public readonly List<Vector3>? Pose; public List<Vector3> Cut;
        public LockShape(IReadOnlyList<Vector3> p, IReadOnlyList<Vector3>? q) { Points = new(p); Pose = q == null ? null : new(q); Cut = new(p); }
    }
    readonly Dictionary<int, LockShape> _trimFrom = new();

    /// <summary>0.2.3 / 0.2.4: "Keep off my body" - shapes fitted to your body (chest, upper chest, upper back, butt, arms), for every lock.</summary>
    void ChestCheck(Session s, HairBoneSettings b, ref bool changed, string id)
    {
        bool on = b.Chest;
        bool noBody = _p.Body == null || _p.Body.Empty;
        ImGui.BeginDisabled(noBody && !on);
        if (Theme.Check($"Keep off my body##{id}chest", ref on)) { b.Chest = on; changed = true; if (on) s.ChestShapes(); }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(noBody ? "Needs your body (My body tab): the shapes are fitted to it."
                                    : "Long hair rests on your body instead of passing through it.\n" +
                                      "Tailor fits shapes to your body - your chest, the top of your chest, your upper back, your butt and your arms -\n" +
                                      "and hangs them on the bones that move those parts, so they move with your bounce.\n" +
                                      "Every lock of this hair keeps out of them. Saved in the hair's physics file.");
        if (b.Chest && s.ChestNote.Length > 0) { ImGui.SameLine(); ImGui.TextDisabled(s.ChestNote); }
    }

    void DrawLocks(Session s)
    {
        var warn = Theme.Peach;
        if (s.Placing)
        {
            if (ImGui.Button("Cancel##hlcancel")) s.Placing = false;
            ImGui.SameLine();
            ImGui.TextColored(warn, "Click the hair in the body view where the new lock starts.");
        }
        else
        {
            bool full = s.Locks.Count >= HairLock.MaxLocks;
            if (full) ImGui.BeginDisabled();
            if (ImGui.Button("Add a lock##hladd")) { s.Placing = true; ShowBones(); }
            if (full) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(full ? $"{HairLock.MaxLocks} locks at most." : "Then click the hair in the body view where the lock starts: it runs down the middle of the hair\nfrom there, a bone about every 8 cm. Drag its dots to move its bones.");
            ImGui.SameLine();
            bool picked = s.LockSel >= 0 && s.LockSel < s.Locks.Count;
            if (!picked || full) ImGui.BeginDisabled();
            if (ImGui.Button("Mirror##hlmir")) s.MirrorLock();
            if (!picked || full) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("A copy of the picked lock on the other side of your head.");
            ImGui.SameLine();
            if (!picked) ImGui.BeginDisabled();
            if (ImGui.Button("Remove##hlrem")) s.RemoveLock(s.LockSel);
            if (!picked) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Removes the picked lock.");
            ImGui.SameLine();
            bool posed = s.LockSel >= 0 && s.LockSel < s.Locks.Count && s.Locks[s.LockSel].Posed;
            if (!posed) ImGui.BeginDisabled();
            if (ImGui.Button("Reset pose##hlrp")) s.ResetPose();
            if (!posed) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("The picked lock back where the hair was made (Bones tool > Pose in the body view poses it).");
            ImGui.SameLine();
            // (each disabled state read once: a click changes it before the matching EndDisabled)
            bool busy = s.AutoBusy;
            if (busy) ImGui.BeginDisabled();
            if (ImGui.Button(busy ? "Finding them...##hlauto" : "Start from Auto##hlauto")) s.StartFromAuto();
            if (busy) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Your locks become the ones Auto finds - to move about from there (Undo brings yours back).");
            ImGui.SameLine();
            bool noUndo = !s.CanUndoLocks;
            if (noUndo) ImGui.BeginDisabled();
            if (ImGui.Button("Undo##hlundo")) s.UndoLocks();
            if (noUndo) ImGui.EndDisabled();
            ImGui.SameLine();
            bool none = s.Locks.Count == 0;
            if (none) ImGui.BeginDisabled();
            if (ImGui.Button("Clear##hlclear")) s.ClearLocks();
            if (none) ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Removes every lock (Undo brings them back).");
        }
        if (s.Locks.Count == 0) { ImGui.TextDisabled("No locks yet: Add a lock (or Start from Auto)."); return; }

        // one row per lock: pick it, and its own bones / follow / reach / swing. Undo goes back to the lock as it was before the
        // slider was grabbed (a slider can change on the very frame it's grabbed); the bones are made again once it's let go.
        void Track(int i, HairLock prior)
        {
            if (ImGui.IsItemActivated()) s.LocksBefore(i, prior);
            if (ImGui.IsItemDeactivatedAfterEdit()) s.LocksChanged();
            else if (ImGui.IsItemDeactivated()) s.LocksUnchanged();
        }
        if (ImGui.BeginTable("##hlocks", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Lock", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Bones", ImGuiTableColumnFlags.WidthFixed, 90);
            ImGui.TableSetupColumn("Length", ImGuiTableColumnFlags.WidthFixed, 110);
            ImGui.TableSetupColumn("Follows", ImGuiTableColumnFlags.WidthFixed, 110);
            ImGui.TableSetupColumn("Reach", ImGuiTableColumnFlags.WidthFixed, 110);
            ImGui.TableSetupColumn("Swing", ImGuiTableColumnFlags.WidthFixed, 110);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 24);
            ImGui.TableHeadersRow();
            int remove = -1;
            for (int i = 0; i < s.Locks.Count; i++)
            {
                var l = s.Locks[i];
                var prior = l.Clone();
                string zone = s.BonePlan is { Manual: true } bp ? bp.Chains.FirstOrDefault(c => c.Lock == i)?.Zone ?? "" : "";
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{i + 1}  {zone}  {l.Length * 100:0} cm{(l.Posed ? "  posed" : "")}##hlsel{i}", s.LockSel == i)) s.LockSel = s.LockSel == i ? -1 : i;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pick this lock: the body view colours how much of the hair rides it (red all, blue none).\nIts line and dots in the body view turn blue - drag a dot to move a bone.");
                ImGui.TableNextColumn();
                int n = l.Bones;
                ImGui.SetNextItemWidth(-1);
                if (Theme.SliderInt($"##hlb{i}", ref n, 1, HairLock.MaxBones))
                {
                    // always from the lock as it was when grabbed, so sliding back and forth doesn't wear its shape down
                    _resampleFrom ??= new List<Vector3>(l.Points);
                    l.Points = new List<Vector3>(_resampleFrom);
                    l.Resample(n);
                }
                Track(i, prior);
                if (ImGui.IsItemDeactivated()) _resampleFrom = null;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Bones down this lock, evenly spaced from its root to its end. More = bends more smoothly.");
                // 0.2.3: shorten the lock from its end (each bone keeps its share of the way down)
                ImGui.TableNextColumn();
                if (_trimFrom.TryGetValue(i, out var full) && !l.Points.SequenceEqual(full.Cut)) { _trimFrom.Remove(i); full = null; }
                float lenCm = l.Length * 100f;
                float fullCm = (full != null ? HairLock.LengthOf(full.Points) : l.Length) * 100f;
                ImGui.SetNextItemWidth(-1);
                if (Theme.SliderFloat($"##hlt{i}", ref lenCm, MathF.Min(2f, fullCm), MathF.Max(fullCm, 2f), "%.0f cm"))
                {
                    if (full == null) _trimFrom[i] = full = new LockShape(l.Points, l.Pose);
                    l.TrimFrom(full.Points, full.Pose, lenCm / 100f);
                    full.Cut = new List<Vector3>(l.Points);
                }
                Track(i, prior);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How long this lock is: drag left to shorten it from its end, right to grow it back (up to how long it was).\n" +
                                                            "Its bones keep their places along it. The hair below its end swings with its last bone.");
                ImGui.TableNextColumn();
                float fo = l.Follow * 100f;
                ImGui.SetNextItemWidth(-1);
                if (Theme.SliderFloat($"##hlf{i}", ref fo, 0f, 100f, "%.0f%%")) l.Follow = MathF.Round(fo) / 100f;
                Track(i, prior);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How much the hair near this lock rides it (its weights): 100% = as made fresh -\nstill on your head at the root, riding it fully toward the end. Less = stiffer, the rest stays on your head.");
                ImGui.TableNextColumn();
                float re = l.ReachCm;
                ImGui.SetNextItemWidth(-1);
                if (Theme.SliderFloat($"##hlr{i}", ref re, 1f, 20f, "%.1f cm")) l.ReachCm = MathF.Round(re * 2f) / 2f;
                Track(i, prior);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far round the lock the hair rides it. Hair further from every lock keeps the weights it had\n(on your head, for hair with no bones). Softly faded over the outer part.");
                ImGui.TableNextColumn();
                if (s.Bones.Like > 0)
                {
                    ImGui.TextDisabled(l.Like >= 0 ? $"game lock {l.Like + 1}" : "game's");
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(l.Like >= 0 ? $"Its physics: as the game skeleton's lock {l.Like + 1} (it was copied from it)."
                                                                            : "Its physics: as the game skeleton's lock that starts nearest it.");
                }
                else
                {
                    float sw = l.Swing * 100f;
                    ImGui.SetNextItemWidth(-1);
                    if (Theme.SliderFloat($"##hls{i}", ref sw, 0f, 100f, "%.0f%%")) l.Swing = MathF.Round(sw) / 100f;
                    Track(i, prior);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("How loose this lock swings: more = bouncier, and each bone may swing further (20 - 60 degrees).");
                }
                ImGui.TableNextColumn();
                if (ImGui.SmallButton($"x##hlx{i}")) remove = i;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove this lock");
            }
            ImGui.EndTable();
            if (remove >= 0) s.RemoveLock(remove);
        }
        ImGui.TextDisabled("Body view, Bones tool: Place - drag a dot to move a bone in the hair. Pose - drag a dot to move where that point of the lock\n" +
                           "sits in game (the hair is reshaped to match). Shift: the rest of the lock below comes too. Click a line to pick its lock.");
    }

    void DrawHat(Session s)
    {
        Theme.Section(Ico.Hat, "Your hat");
        ImGui.TextWrapped("Your hat on your head: move, turn and size it here (or with the gizmo - body view on Piece: placing, or on your character from the Edits tab).");
        var e = s.Edit.Whole;
        bool changed = false;
        var mv = e.Move * 100f;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (ImGui.DragFloat3("Move (cm)  left / up / forward##hat", ref mv, 0.02f, -20, 20, "%.2f")) { e.Move = mv / 100f; changed = true; }
        var rt = e.Rotate;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (ImGui.DragFloat3("Turn (degrees)  tip / turn / tilt##hat", ref rt, 0.1f, -90, 90, "%.1f")) { e.Rotate = rt; changed = true; }
        float u = e.Scale.X * 100f;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (ImGui.DragFloat("Size (%)##hat", ref u, 0.1f, 50, 200, "%.1f")) { e.Scale = new Vector3(u / 100f); changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The same size on all sides. Different per side: Edits tab.");
        if (changed) s.Changed();
        ImGui.Separator();
        ImGui.TextDisabled("Moves with:");
        DrawFollows(s, e);
        ImGui.Separator();
        if (s.Item != null) DrawHatSwitches(s.Item);
        ImGui.Spacing();
        DrawHatOverHair(s);
    }

    /// <summary>0.2.1: how the hat sits over the hair you're wearing - how much pokes through, and growing the hat to fit.</summary>
    void DrawHatOverHair(Session s)
    {
        Theme.Section(Ico.Hair, "Over your hair");
        if (s.HatHair == null)
        {
            Theme.Wrapped("Wear a hair from a mod with this hat and Tailor shows here how much of it pokes through, and can grow the hat to fit. " +
                          "(Or make the hat a touch bigger with Size, or tick \"Hides the top of the hair\" above.)", Theme.Muted);
            return;
        }
        if (s.HatOverHair() is not { } f) { ImGui.TextDisabled("Couldn't measure this hat over your hair."); return; }
        ImGui.TextDisabled($"Your hair: {s.HatHairLabel}");
        if (f.Under == 0) { Theme.Wrapped("None of your hair is under this hat.", Theme.Muted); return; }
        if (f.Poking == 0 && !s.TuckOn)
        {
            Theme.IconText(Ico.Check, "No hair pokes through this hat.", Theme.Mint, Theme.Mint);
            if (s.TuckNote.Length > 0) Theme.Wrapped(s.TuckNote, s.TuckOk ? Theme.Mint : Theme.Peach);
            return;
        }
        Theme.Wrapped($"{f.Poking:N0} of the {f.Under:N0} hair points under this hat poke through it, by up to {f.WorstMm / 10f:0.0} cm.", Theme.Peach);
        float pct = (f.Scale - 1) * 100f;
        if (Theme.SoftButton(Ico.Hat, $"Grow the hat {pct:0.#}% to fit")) s.GrowHat();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Makes the hat bigger from the middle of your head, just enough for the hair to be inside it.\nA few stray points are left alone - a hat grown for three hairs looks worse than three hairs.\nUndo: Size back to 100% above, or Reset all edits.");
        if (pct > 8.5f)
        {
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Hat2, "Only 8%")) s.GrowHat(1.08f);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Grows the hat a little and leaves the rest of the hair poking through - for hiding or tucking that hair instead.");
            Theme.Wrapped($"That is a lot of hat: this hair is much fuller than the hat was made for. It often looks better to grow the hat a little and hide the hair parts that still poke through (open the hair, Hats tab: \"Hides\").", Theme.Muted);
        }
        Dim("Hair parts marked to hide under hats aren't counted.");
        DrawTuck(s);
    }

    /// <summary>0.2.4: tuck the hair you're wearing under this hat - shown live, saved into the hair's own mod as an option.</summary>
    void DrawTuck(Session s)
    {
        var w = s.TuckHairItem;
        if (w == null) return;
        ImGui.Spacing();
        Theme.Wrapped("Or keep the hat as it is and tuck your hair under it instead:", Theme.Muted);
        if (!s.TuckOn)
        {
            if (Theme.SoftButton(Ico.Wand, "Tuck my hair under it")) s.TuckHair();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Presses the hair that pokes through in towards your head until it sits just inside the hat.\n" +
                                 "The hair hanging out below the hat stays as it is, and no hair goes into your scalp.\n" +
                                 "You see it on your character right away. Nothing is saved until you press Save.");
        }
        else
        {
            if (s.TuckBusy) ImGui.TextDisabled("Tucking your hair under the hat...");
            else if (s.Tucked != null)
            {
                if (Theme.SoftButton(Ico.Needle, $"Save into {w.ModName}")) s.SaveTuck();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Adds the tucked hair to {w.ModName} as a new option, \"Under {(s.Item?.ModName ?? "this hat")}\"\n" +
                                     $"(in a new group, \"{HatTuck.Group}\"), and turns it on for you. The hair's own files stay as they are.\n" +
                                     "Take the hat off? Pick \"No hat\" in that group in Penumbra. Everything is backed up first.");
                ImGui.SameLine();
            }
            if (Theme.SoftButton(Ico.Undo, "Stop tucking")) s.StopTuck();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Shows your hair as it is again. Nothing was saved.");
        }
        if (s.TuckNote.Length > 0) Theme.Wrapped(s.TuckNote, s.TuckOk ? Theme.Mint : Theme.Peach);
    }

    static readonly (ClothFit fit, string label, Ico icon, string blurb, string tip)[] Fits =
    {
        (ClothFit.AsMade, "As made", Ico.Top,
            "Keeps the mod's own weights and adds the body's jiggle on top.",
            "Keeps the mod's own weights and adds the body's jiggle on top (how Tailor always did it)."),
        (ClothFit.Tight, "Tight", Ico.Tight,
            "Near the skin, the cloth copies the skin under it exactly - nothing pokes through when it jiggles.",
            "Shorts, leggings, bodysuits, straps: near the skin, every point copies the weights of the skin that's\n" +
            "actually drawn under it - this piece's own skin, or the top / bottoms you're wearing - so cloth and\n" +
            "skin move as one and the skin can't poke through when it jiggles. Where the mod cut the skin away\n" +
            "under the cloth it copies the body's. Cloth further out eases back to As made (Loose cloth)."),
        (ClothFit.Soft, "Soft", Ico.Cloud,
            "Each spot takes the jiggle of the skin around it, so it hangs instead of hugging every curve.",
            "Dresses, skirts, baggy pants: each spot takes the jiggle of the skin around it, not just the spot under\n" +
            "it, so the cloth hangs over the butt and between the legs instead of hugging every curve.\n" +
            "Softness = how wide it spreads (100% = 12 cm). Less movement overall: lower Butt / Thighs."),
    };

    /// <summary>The piece's fit (0.1.15): As made / Tight / Soft, and how soft. Returns true when it changed.</summary>
    bool DrawFit(Session s)
    {
        var y = s.Edit.Yas;
        bool changed = false;
        Theme.Section(Ico.Bow, "Fit");
        int pick = Math.Max(0, Array.FindIndex(Fits, f => f.fit == (y.Fit == ClothFit.Same ? ClothFit.AsMade : y.Fit)));
        if (Theme.Segmented("fit", Fits.Select(f => f.label).ToArray(), ref pick, Fits.Select(f => f.tip).ToArray(), Fits.Select(f => f.icon).ToArray()))
        {
            y.Fit = Fits[pick].fit;
            changed = true;
        }
        Theme.Wrapped(Fits[pick].blurb, Theme.Muted);
        if (y.Fit == ClothFit.Soft)
        {
            float sv = y.Softness * 100f;
            ImGui.SetNextItemWidth(220 * S);
            if (Theme.SliderFloat("Softness##soft", ref sv, 10, 100, "%.0f%%"))
            {
                y.Softness = Math.Clamp(MathF.Round(sv / 10f) / 10f, 0.1f, 1f);
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"How wide each spot's jiggle is spread over the skin around it: {GearEditor.SoftRadius(y.Softness) * 100:0} cm now (100% = 12 cm).\nThe first time a width is used it takes a second or so to work out.");
        }
        if (s.Last is { } lr)
        {
            if (y.Fit == ClothFit.Tight || s.Edit.AnyTight)
                ImGui.TextDisabled(lr.TightPoints > 0
                    ? $"{lr.TightPoints:N0} points copy the skin under them" + (s.OtherSkinLabel.Length > 0 && lr.OtherSkinPoints > 0 ? $" ({lr.OtherSkinPoints:N0} on {s.OtherSkinLabel})." : ".")
                    : "Nothing of this piece is close to the skin.");
            else if (y.Fit == ClothFit.Soft && lr.SoftPoints > 0)
                ImGui.TextDisabled($"{lr.SoftPoints:N0} points with soft jiggle.");
        }
        return changed;
    }

    /// <summary>0.2.78: Neolithe's piercings, ticked onto any women's top or legs.</summary>
    void DrawPiercings(Session s)
    {
        if (!s.TakesPiercings) return;
        ImGui.Spacing();
        Theme.Section(Ico.Earring, "Neolithe piercings");
        if (s.SizesBusy) { ImGui.TextDisabled("Finding the body this piece fits..."); return; }
        if (s.FitsShape is not { } fits) { Theme.Wrapped(s.SizesNote.Length > 0 ? s.SizesNote : "No body mod to take them from.", Theme.Muted); return; }
        s.WantPiercings();
        if (s.Piercing is not { } list) { ImGui.TextDisabled("Looking for the piercings..."); return; }
        if (list.Count == 0)
        {
            Theme.Wrapped(s.PiercingNote.Length > 0 ? s.PiercingNote : "Neolithe isn't in your mods. They're taken from its body shapes, so install it in Penumbra and open this piece again.", Theme.Peach);
            return;
        }
        Theme.Wrapped($"Tick the ones you want. They sit where they belong on {fits.Label}, the body this piece fits, and go along when you refit it. Each gets its own tick in Penumbra, under Show parts.", Theme.Muted);
        ImGui.BeginDisabled(s.MergeBusy || s.PiercingBusy);
        bool second = false;
        foreach (var o in list)
        {
            // the other half's ones (hips on a long top) under their own line
            if (o.Kind.Legs == (s.Item?.SlotName == "Chest") && !second) { second = true; ImGui.TextDisabled("On the skin this piece also shows:"); }
            var added = s.PiercingOn(o.Kind);
            bool on = added != null || o.Has;
            ImGui.BeginDisabled(o.Has && added == null);
            if (Theme.Check($"{o.Kind.Name}##prc{o.Kind.Key}", ref on)) s.SetPiercing(o, on);
            ImGui.EndDisabled();
            if (o.Has && added == null) { ImGui.SameLine(); ImGui.TextDisabled("(already on this piece)"); }
            else if (o.Hidden) { ImGui.SameLine(); ImGui.TextDisabled("(under the cloth, won't show)"); }
            else if (o.Partly) { ImGui.SameLine(); ImGui.TextDisabled("(partly under the cloth)"); }
            if (added is { Part: >= 0 })
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Move it##prm{o.Kind.Key}")) { _piece = added.Part; _p.View.Using = BodyView.Tool.Gizmo; _p.ViewWindow.Show(); }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Picks it, to move, turn or size it with the gizmo in the body view.");
            }
        }
        ImGui.EndDisabled();
        if (s.PiercingCount > 0)
            Theme.Wrapped(s.PiercingLookOn ? "They wear the colour picked in Neolithe's own options. Keep that mod on."
                                           : "Neolithe isn't on, so their look" + (s.PiercingColour.Length > 0 ? $" ({s.PiercingColour}, as picked in it)" : "") + " is saved with this piece.", Theme.Muted);
        if (s.PiercingNote.Length > 0) Theme.Wrapped(s.PiercingNote, Theme.Peach);
    }

    /// <summary>0.2.4: pieces from other mods added to this one (piercings and earrings that can't be on together).</summary>
    void DrawAddPieces(Session s)
    {
        if (!s.CanMerge || s.IsHair || s.IsGear) return;     // hair and clothing: the Mashup tab
        ImGui.Spacing();
        Theme.Section(Ico.Plus, "Add pieces from another mod");
        Theme.Wrapped("Piercings or earrings from mods that can't be on at the same time? Add their pieces to this one. Each becomes a part " +
                      "you can move above, or make follow your ears or face. Their look comes along (the other mod can stay off).", Theme.Muted);
        if (Theme.SoftButton(Ico.Folder, "Pick a mod's pieces...")) { _pickForMerge = true; _pickOpenRequest = true; _pickNote = ""; _pickModFilter = ""; LoadModList(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pick a mod (on or off) and one of its models, then tick the pieces to add.");
        var c = s.MergeFrom;
        if (c != null)
        {
            ImGui.TextDisabled($"{c.ModName} - {Path.GetFileName(c.RelPath)}");
            if (c.Note.Length > 0) Theme.Wrapped(c.Note, Theme.Peach);
            int hov = -1;
            for (int i = 0; i < c.Pieces.Count; i++)
            {
                bool on = c.Picked.Contains(i);
                if (ImGui.Checkbox($"{c.Pieces[i].Label}##mp{i}", ref on)) { if (on) c.Picked.Add(i); else c.Picked.Remove(i); }
                if (ImGui.IsItemHovered()) hov = i;
            }
            // 0.2.53: see what's ticked before adding it
            if (c.Model != null && _showPickPic) _pickPic.Draw(_p, c.Model, c.Pieces, c.Picked, hov, _p.Body);
            if (ImGui.SmallButton((_showPickPic ? "Hide the picture" : "Show a picture") + "##ppicmp")) _showPickPic = !_showPickPic;
            ImGui.BeginDisabled(c.Picked.Count == 0 || s.MergeBusy);
            if (Theme.SoftButton(Ico.Plus, s.MergeBusy ? "Adding..." : $"Add {c.Picked.Count} piece(s)")) s.AddPieces();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Shown on your character right away. Save into mod puts them in this piece's mod (backed up first).");
            ImGui.SameLine();
            if (ImGui.SmallButton("Done picking##mpdone")) s.MergeFrom = null;
        }
        if (s.MergedLabels.Count > 0)
        {
            Dim("Added: " + string.Join(", ", s.MergedLabels));
            ImGui.SameLine();
            if (ImGui.SmallButton("Take them out again##mpout")) { s.RemoveAddedPieces(); _piece = -1; }
        }
        if (s.MergeNote.Length > 0) Theme.Wrapped(s.MergeNote, s.MergeNote.StartsWith("Added") || s.MergeNote.StartsWith("The added") ? Theme.Mint : Theme.Peach);
    }

    string _mashName = "";
    (string folder, string name, int version) _next; string _nextFor = "\0"; long _nextAt;
    System.Threading.Tasks.Task<(string folder, string name, int version)>? _nextTask;
    /// <summary>0.2.62: the next free mashup name. The mod folder (thousands of folders) is looked at off the game's frame:
    /// when the name changes, else every 10 s. Until it's back, the last answer shows.</summary>
    void RefreshNextVersion()
    {
        if (_nextTask is { IsCompleted: true } nt) { if (nt.IsCompletedSuccessfully) _next = nt.Result; _nextTask = null; }
        if (_nextTask != null || (_mashName == _nextFor && Environment.TickCount64 - _nextAt <= 10000)) return;
        string dir = _p.Penumbra.ModDirectory(), nm = _mashName;
        _nextFor = nm; _nextAt = Environment.TickCount64;
        if (_next.name == null || _next.name.Length == 0) _next = ("", nm, 1);
        _nextTask = System.Threading.Tasks.Task.Run(() => HairMashup.NextVersion(dir, nm));
    }
    bool _mashSwap = true;
    string _refitName = "";

    /// <summary>A grey line that wraps inside the window (ImGui's own runs off its edge).</summary>
    static void Dim(string text) => Theme.Wrapped(text, Theme.Muted);

    /// <summary>0.2.29, hair mashups: this hair cut into sections (keep or leave out each), sections of other hairs added,
    /// and the result saved as a new mod of its own.</summary>
    /// <summary>0.2.34: a hair your character isn't wearing (opened from any mod, or the base of a mashup) - wear its hairstyle
    /// for now, through Glamourer, to see it and its edits on you.</summary>
    void DrawWearHair(Session s)
    {
        int h = s.HairSet;
        if (h < 0) return;
        if (Environment.TickCount64 - _wornHairAt > 1500) { _wornHair = _p.Glamourer.Hairstyle(out _); _wornHairAt = Environment.TickCount64; }
        bool wearing = _p.Glamourer.WearingFor == h;
        if (_wornHair != h && !wearing)
        {
            Theme.Wrapped($"Your character wears hairstyle {_wornHair}, not this one ({h}), so it doesn't show on you.", Theme.Peach);
            if (Theme.SoftButton(Ico.Hair, $"Wear hairstyle {h} while it's open")) { s.WearOpenHair(); _wornHairAt = 0; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Through Glamourer, for now: closing the piece (or the button that appears) puts your hair back.");
        }
        else if (wearing)
        {
            if (Theme.SoftButton(Ico.Undo, "Put my hair back")) { s.PutHairBack(); _wornHairAt = 0; }
        }
        if (s.WearNote.Length > 0) Theme.Wrapped(s.WearNote, s.WearNote.StartsWith("Wearing") || s.WearNote.StartsWith("Your hair is back") ? Theme.Mint : Theme.Peach);
    }
    int _wornHair = -1; long _wornHairAt;

    void DrawMashup(Session s)
    {
        var item = s.Item;
        if (item == null || s.Model == null) return;
        bool hairM = s.IsHair;
        var tm = _p.Cost.Time("mashup: own sections");      // 0.2.62: each part of the tab timed
        Theme.Section(Ico.Scissors, hairM ? "This hair's sections" : "This piece's sections");
        Theme.Wrapped(hairM ? "Untick a section to leave it out. Shown on your character a moment later."
                            : "Cut by the part of the body each bit follows (sleeves, cuffs, collar, chest, back, waist, skirt, legs...). " +
                              "Untick a section to leave it out. Shown on your character a moment later.", Theme.Muted);
        // 0.2.37: cut away single strands (of any hair in the mashup) in the body view
        if (Theme.SoftButton(Ico.Scissors, hairM ? "Cut away strands" : "Cut away bits"))
        { _p.View.Using = BodyView.Tool.Cut; _p.View.Mode = ViewMode.Place; _p.ViewWindow.Show(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens the body view with the Cut away brush: click a strand to take it away,\n" +
                                                    "only that strand, not the whole section. Mirror left/right does both sides.");
        if (s.MashCuts.Count > 0)
        {
            ImGui.SameLine(); ImGui.TextDisabled($"{s.MashCuts.Count} cut(s)");
            ImGui.SameLine(); if (ImGui.SmallButton("Undo cut##mxcu")) s.UndoCut();
            ImGui.SameLine(); if (ImGui.SmallButton("Clear cuts##mxcc")) s.ClearCuts();
        }
        if (!s.TryMashSections(out var secs)) ImGui.TextDisabled(hairM ? "Cutting the hair into sections..." : "Cutting the piece into sections...");
        else if (secs.Count == 0) ImGui.TextDisabled("No sections found.");
        ImGui.BeginDisabled(s.MergeBusy);
        for (int i = 0; i < secs.Count; i++)
        {
            bool keep = !s.MashOff.Contains(i);
            if (ImGui.Checkbox($"{secs[i].Label}##ms{i}", ref keep)) s.SetSectionKept(i, keep);
            if (!keep) continue;
            // 0.2.35: a section made a part of its own: moved, turned and sized with the gizmo like any part (Blender's edit mode)
            ImGui.SameLine();
            bool own = s.SectionOnItsOwn(i);
            if (ImGui.Checkbox($"Move on its own##mso{i}", ref own)) s.SetSectionOnItsOwn(i, own);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Makes this section a part of its own, so you can move, turn and size it with the gizmo\n" +
                                                        "(Edits tab, or click it in the body view). Untick to put it back as it was.");
            int sp = s.SectionPart(i);
            if (own && sp >= 0)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Pick it##msp{i}")) { _piece = sp; _p.View.Using = BodyView.Tool.Gizmo; _p.ViewWindow.Show(); }
                MoveTogetherTick(sp, $"mst{i}");
            }
        }
        ImGui.EndDisabled();

        tm.Dispose(); tm = _p.Cost.Time("mashup: add from a mod");
        ImGui.Spacing();
        Theme.Section(Ico.Plus, hairM ? "Add sections from another hair" : "Add sections from another mod");
        Theme.Wrapped(hairM ? "Pick a hair mod (on or off) and tick its sections. They hang on this hair's bones."
                            : "Pick any clothing or accessory mod (on or off, any slot) and tick its sections. They keep their own weights, so they move with your body.", Theme.Muted);
        if (Theme.SoftButton(Ico.Folder, hairM ? "Pick a hair..." : "Pick a mod...")) { _pickForMerge = true; _pickOpenRequest = true; _pickNote = ""; _pickModFilter = hairM ? "Hair" : ""; LoadModList(); }
        var c = s.MergeFrom;
        if (c != null)
        {
            ImGui.TextDisabled($"{c.ModName} - {Path.GetFileName(c.RelPath)}");
            if (c.Note.Length > 0) Theme.Wrapped(c.Note, Theme.Peach);
            if (hairM && !c.Hair && c.Model != null) Theme.Wrapped("That isn't a hair: its parts are listed whole.", Theme.Peach);
            if (!hairM && c.Hair) Theme.Wrapped("That's a hair: it follows head and hair bones, not the body's.", Theme.Peach);
            if (!hairM && c.BodyNote.Length > 0) Theme.Wrapped(c.BodyNote, Theme.Peach);
            int hov = -1;
            for (int i = 0; i < c.Pieces.Count; i++)
            {
                bool on = c.Picked.Contains(i);
                if (ImGui.Checkbox($"{c.Pieces[i].Label}##mx{i}", ref on)) { if (on) c.Picked.Add(i); else c.Picked.Remove(i); }
                if (ImGui.IsItemHovered()) hov = i;
            }
            // 0.2.53: see what's ticked before adding it
            if (c.Model != null && _showPickPic) _pickPic.Draw(_p, c.Model, c.Pieces, c.Picked, hov, _p.Body);
            if (ImGui.SmallButton((_showPickPic ? "Hide the picture" : "Show a picture") + "##ppicmx")) _showPickPic = !_showPickPic;
            ImGui.BeginDisabled(c.Picked.Count == 0 || s.MergeBusy);
            if (Theme.SoftButton(Ico.Plus, s.MergeBusy ? "Adding..." : $"Add {c.Picked.Count} section(s)")) s.AddPieces();
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.SmallButton("Done picking##mxdone")) s.MergeFrom = null;
        }
        tm.Dispose(); tm = _p.Cost.Time("mashup: added");
        if (s.MashAdded.Count > 0)
        {
            ImGui.Spacing();
            Theme.Section(Ico.Scissors, "Added");
            // 0.2.66, hair: the added sections rest over the rest of the hair (no strands poking through)
            if (s.IsHair && s.Model != null)
            {
                var addedParts = s.MashAddedList.Where(a => !a.Own && a.Part >= 0).Select(a => a.Part).ToList();
                if (addedParts.Count > 0)
                {
                    bool on = addedParts.Any(pk => s.Edit.Meshes.TryGetValue(pk, out var fe) && fe.FitOnto == Follow.HairBase);
                    Theme.IconText(Ico.Hanger, "Fit them over the hair:", null, Theme.Cream);
                    ImGui.SameLine();
                    if (ImGui.RadioButton("Off##mxh0", !on) && on)
                    {
                        s.KeepCopy("before taking the fit off");
                        foreach (var (_, pe) in s.Edit.Meshes) if (pe.FitOnto == Follow.HairBase) pe.FitOnto = "";
                        s.Changed();
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("The added sections where they came, as they are.");
                    ImGui.SameLine();
                    if (ImGui.RadioButton("Over it##mxh1", on) && !on)
                    {
                        s.KeepCopy("before Fit over the hair");
                        foreach (int pk in addedParts)
                        {
                            if (!s.Edit.Meshes.TryGetValue(pk, out var pe)) s.Edit.Meshes[pk] = pe = new MeshEdit();
                            pe.FitOnto = Follow.HairBase; pe.FitInto = false; pe.FitGap = 0.0015f;
                        }
                        s.Changed();
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Each added strand comes out over the rest of the hair where it dips under it, moving smoothly as a whole\n" +
                        "(no crumpling). Strands far under the other hair stay hidden.");
                }
            }
            // 0.2.52: one press - every added part sits on this piece as its mod made it, and moves with it
            if (s.IsGear && s.Model != null)
            {
                int own = s.OwnPartCount, all = s.Model.LodMeshes(0).Count();
                if (all - s.PiercingCount > own)
                {
                    void FitAll(bool into)
                    {
                        s.KeepCopy("before Fit onto");
                        for (int pk = 0; pk < all; pk++)
                        {
                            if (s.IsPiercingPart(pk)) continue;         // piercings stay on the skin
                            if (!s.Edit.Meshes.TryGetValue(pk, out var pe)) s.Edit.Meshes[pk] = pe = new MeshEdit();
                            // 0.2.58: and what lies on it moves with it (its weights near it, own weights up the leg)
                            if (pk >= own) { pe.FitOnto = Follow.Piece; pe.FitInto = into; pe.FitCover = 0.30f; pe.Follow = Follow.Piece; pe.FollowBends = true; pe.FollowNear = 0.015f; }
                            // 0.2.57, over: the piece's own bits that poke out through what was added (laces, a heel) tuck in under it
                            else if (!into) { pe.FitOnto = Follow.Added; pe.FitInto = true; pe.FitCover = 0.015f; }
                            else if (pe.FitOnto == Follow.Added) pe.FitOnto = "";
                        }
                        s.Changed();
                    }
                    // 0.2.60: and off again (each part's own weights and shape back)
                    void FitOff()
                    {
                        s.KeepCopy("before taking the fit off");
                        foreach (var (pk, pe) in s.Edit.Meshes)
                        {
                            if (pe.FitOnto.Length == 0) continue;
                            pe.FitOnto = "";
                            if (pk >= own && pe.Follow == Follow.Piece) { pe.Follow = ""; pe.FollowBends = false; pe.FollowNear = 0f; }
                        }
                        s.Changed();
                    }
                    // 0.2.64: one choice - Off / Over it / Into it - with the one that's on marked
                    int fitNow = 0;
                    for (int pk = own; pk < all; pk++)
                        if (s.Edit.Meshes.TryGetValue(pk, out var fe) && fe.FitOnto.Length > 0) { fitNow = fe.FitInto ? 2 : 1; break; }
                    Theme.IconText(Ico.Hanger, $"Fit them onto the {s.Item?.SlotName.ToLowerInvariant() ?? "piece"}:", null, Theme.Cream);
                    ImGui.SameLine();
                    if (ImGui.RadioButton("Off##mxf0", fitNow == 0) && fitNow != 0) FitOff();
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("The added parts as they came, with their own shape and weights\n" +
                        "(a copy of the fit is kept first: Projects > earlier).");
                    ImGui.SameLine();
                    if (ImGui.RadioButton("Over it##mxf1", fitNow == 1) && fitNow != 1) FitAll(false);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Bunched over the top of it, like leg warmers over boots: the added parts come out over it\n" +
                        "where they cross, its own laces and buckles tuck under them, and they move with it.");
                    ImGui.SameLine();
                    if (ImGui.RadioButton("Into it##mxf2", fitNow == 2) && fitNow != 2) FitAll(true);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tucked inside it, like socks inside shoes: the added parts go in where they poke out of it.");
                    if (fitNow != 0)
                        Theme.Wrapped("The first fit takes up to half a minute; after that, edits are quick. Fine-tune per part on the Edits tab: Fit onto.", Theme.Muted);
                }
            }
            if (s.MashAddedList.Any(x => !x.Own && x.Hair))
                Theme.Wrapped("Front only: keeps the strands that hang in front whole, and cuts off what runs back behind the ear (to that hair's own ponytail or bun) "
                    + "or sits beside the head. Short pieces only: leaves out strands that hang past the neck.", Theme.Muted);
            ImGui.BeginDisabled(s.MergeBusy);
            int k = 0;
            foreach (var a in s.MashAddedList.Where(x => !x.Own && !x.IsPiercing).ToList())
            {
                k++;
                ImGui.TextUnformatted(a.Name);
                if (a.Kept >= 0 && a.All > 0 && a.Kept < a.All)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled(a.Kept == 0 ? "(all trimmed off)" : $"({100 * a.Kept / a.All}% kept)");
                }
                if (a.Hair)
                {
                    bool fo = a.FrontOnly, so = a.ShortOnly, ns = a.NoScalp, sd = a.SideOnly;
                    ImGui.Indent();
                    bool ch = ImGui.Checkbox($"Front only##mxf{k}", ref fo);
                    ImGui.SameLine();
                    ch |= ImGui.Checkbox($"Short pieces only##mxs{k}", ref so);
                    ImGui.SameLine();
                    ch |= ImGui.Checkbox($"Leave out its scalp##mxn{k}", ref ns);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Leaves out the pieces lying over the top of the head (that hair's own base),\n" +
                                                                "keeping only what hangs in front of the forehead and small things like clips.");
                    ImGui.SameLine();
                    ch |= ImGui.Checkbox($"Long side strands only##mxd{k}", ref sd);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Keeps only the long strands that start up on the top of the head and fall down over the\n" +
                                                                "temple, past the chin - to fill the side between the bangs and the side hair.");
                    if (ch) s.SetTrim(a, fo, so, ns, sd);
                    // 0.2.66: the base hair's look by default (colour and shine match); a tick keeps its own
                    // 0.2.67: its own sway (the bones it came with) by default
                    bool ob = !a.OnBaseBones;
                    if (ImGui.Checkbox($"Its own sway##mxb{k}", ref ob)) s.SetOnBaseBones(a, !ob);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("On: it brings the bones it came with, so it sways as it did in its own hair.\n" +
                                                                "Off: it rides this hair's bones (it moves with the hair under it).");
                    if (ob) { ImGui.SameLine(); ImGui.TextDisabled(a.Brings.Length > 0 ? $"(its bones {a.Brings})" : "(on this hair's bones: its own couldn't be brought)"); }
                    ImGui.SameLine();
                    bool ol = a.OwnLook;
                    if (ImGui.Checkbox($"Keep its own colour##mxo{k}", ref ol)) s.SetOwnLook(a, ol);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: its hair wears this hair's own material, so the colour and shine match.\n" +
                                                                "On: it keeps the colour it came with. Clips and other bits always keep theirs.");
                    if (a.Part >= 0) { ImGui.SameLine(); if (ImGui.SmallButton($"Pick it##mxp{k}")) { _piece = a.Part; _p.View.Using = BodyView.Tool.Gizmo; _p.ViewWindow.Show(); } MoveTogetherTick(a.Part, $"mxt{k}"); }
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"Take out##mxr{k}")) { s.RemoveAdded(a); _piece = -1; }
                    ImGui.Unindent();
                }
            }
            ImGui.EndDisabled();
            var putIn = s.MashAddedList.Where(x => !x.Own && !x.IsPiercing && x.Part >= 0).Select(x => x.Part).ToList();
            if (putIn.Count > 1 && ImGui.SmallButton("Pick all the added ones together##mxall"))
            {
                _piece = -1; foreach (int pn in putIn) if (!_ticks.Contains(pn)) TickPart(pn);
                _p.View.Using = BodyView.Tool.Gizmo; _p.ViewWindow.Show();
            }
            Theme.Wrapped("Each added section is a part of its own: move or size it on the Edits tab. Tick Move together on several to move them as one.", Theme.Muted);
        }
        if (s.MashAdded.Count > 0 || s.MashOff.Count > 0)
        {
            if (ImGui.SmallButton((hairM ? "Back to the hair as it was opened" : "Back to the piece as it was opened") + "##mxout")) { s.KeepCopy("before taking the added sections out"); s.RemoveAddedPieces(); _piece = -1; }
        }
        if (s.MergeNote.Length > 0) Theme.Wrapped(s.MergeNote, s.MergeNote.StartsWith("Not") ? Theme.Peach : Theme.Mint);

        tm.Dispose(); tm = _p.Cost.Time("mashup: save box");
        ImGui.Spacing();
        Theme.Section(Ico.Folder, "Save as a new mod");
        Theme.Wrapped($"Makes a mod of its own with everything this {(hairM ? "hair" : "piece")} needs. {item.ModName} stays as it is.", Theme.Muted);
        if (_mashName.Length == 0)
        {
            string bn = HairMashup.BaseName(item.ModName);         // a mashup opened again keeps its name (its next version)
            _mashName = bn.EndsWith("mashup", StringComparison.OrdinalIgnoreCase) ? bn : bn + " mashup";
        }
        ImGui.SetNextItemWidth(360 * ImGuiHelpers.GlobalScale);
        ImGui.InputText("Name##mxname", ref _mashName, 120);
        {
            RefreshNextVersion();
            var (_, nextName, nextVer) = _next;
            Dim(nextVer > 1 ? $"Saves as \"{nextName}\" - a new version; the earlier ones stay." : $"Saves as \"{nextName}\".");
        }
        Theme.Check($"Turn it on in place of {item.ModName}", ref _mashSwap);
        ImGui.BeginDisabled(s.MergeBusy || s.Busy);
        if (Theme.SoftButton(Ico.Star, "Save as a new mod")) s.SaveAsNewMod(_mashName, _mashSwap);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("With every edit you've made to this hair (moves, brushes, sway). Hair bones are added afterwards, in the new mod.");
        if (s.MashNote.Length > 0) Theme.Wrapped(s.MashNote, s.MashNote.StartsWith("Made") ? Theme.Mint : Theme.Peach);
        tm.Dispose();
    }

    /// <summary>0.2.20: the brushes, where people look for them (they were only in the body view).</summary>
    void DrawBrushes(Session s)
    {
        if (s.Model == null) return;
        Theme.Section(Ico.Brush, "Brushes");
        _p.View.BrushPanel(s);
    }

    void DrawShape(Session s)
    {
        Theme.Section(Ico.Move, "Move, size and what it moves with");
        Theme.Wrapped("The whole piece or one part - here, or drag it with the Gizmo in the body view.", Theme.Muted);
        var m = s.Model;
        if (m == null) return;
        var lod0 = m.LodMeshes(0).ToList();
        string Name(int k)
        {
            if (k < 0) return "Whole piece";
            int mi = lod0[k];
            var me = m.Meshes[mi];
            string mat = me.MaterialIndex < m.MaterialNames.Count ? Path.GetFileNameWithoutExtension(m.MaterialNames[me.MaterialIndex]) : "?";
            return $"Part {k + 1} - {mat} ({me.VertexCount:N0} points)";
        }
        ShapeFrame = ImGui.GetFrameCount();
        ImGui.SetNextItemWidth(360 * ImGuiHelpers.GlobalScale);
        _ticks.RemoveWhere(k => k >= lod0.Count); if (_pieceNo >= lod0.Count) _pieceNo = _ticks.Count > 0 ? _ticks.Max : -1;
        if (ImGui.BeginCombo("Which part", _ticks.Count > 1 ? $"{_ticks.Count} parts together: {string.Join(", ", _ticks.Select(k => k + 1))}" : Name(_piece)))
        {
            // 0.2.90: a tick per part: the ticked ones are moved together
            if (ImGui.Selectable(Name(-1), _piece < 0)) _piece = -1;
            for (int k = 0; k < lod0.Count; k++)
            {
                if (m.Meshes[lod0[k]].VertexCount == 0) continue;
                bool t = _ticks.Contains(k);
                if (ImGui.Checkbox($"##wpt{k}", ref t)) TickPart(k);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tick several to move, turn and size them together.");
                ImGui.SameLine();
                if (ImGui.Selectable($"{Name(k)}##wps{k}", k == _piece)) _piece = k;
            }
            ImGui.EndCombo();
        }
        if (lod0.Count > 1) Dim(_ticks.Count > 1 ? "The ticked parts move, turn and size as one. Pick a name in the list to go back to one part." : "To move several together, tick them in the list (or Ctrl-click them in the body view).");
        DrawGizmoControls();
        MeshEdit e;
        if (_piece < 0) e = s.Edit.Whole;
        else if (!s.Edit.Meshes.TryGetValue(_piece, out e!)) { e = new MeshEdit(); s.Edit.Meshes[_piece] = e; }
        var asWas = _ticks.Count > 1 ? e.Clone() : null;
        // 0.2.51: weights first, where they're easy to find
        ImGui.Spacing();
        Theme.Section(Ico.Jelly, (_piece < 0 ? "Weights: what the whole piece moves with" : _ticks.Count > 1 ? "Weights: what the ticked parts move with" : $"Weights: what part {_piece + 1} moves with"));
        DrawFollows(s, e);
        ImGui.Spacing();
        Theme.Section(Ico.Move, "Move, turn, size");

        bool changed = false;
        // 0.2.90: several ticked: what they've been moved together since they were ticked
        var group = s.Together(_ticks); var g = group?.Edit ?? e; bool went = false;
        if (group != null) Dim("The parts together, since you ticked them - round the middle of them all.");
        var mv = g.Move * 100f;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (ImGui.DragFloat3("Move (cm)  left / up / forward", ref mv, 0.02f, -20, 20, "%.2f")) { s.Moves.Before(s.Edit); g.Move = mv / 100f; went = true; }
        var rt = g.Rotate;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (ImGui.DragFloat3("Turn (degrees)  tip / turn / tilt", ref rt, 0.1f, -90, 90, "%.1f")) { s.Moves.Before(s.Edit); g.Rotate = rt; went = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tip = nod forward / back, turn = face left / right, tilt = lean to one side.\nAround the middle of the part (or the whole piece). Ctrl+click a box to type a number.");
        Theme.Check("Same scale on all sides", ref _uniform);
        var sc = g.Scale * 100f;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (_uniform)
        {
            float u = sc.X;
            if (ImGui.DragFloat("Size (%)", ref u, 0.1f, 50, 200, "%.1f")) { s.Moves.Before(s.Edit); g.Scale = new Vector3(u / 100f); went = true; }
        }
        else if (ImGui.DragFloat3("Size (%)  wide / tall / deep", ref sc, 0.1f, 50, 200, "%.1f")) { s.Moves.Before(s.Edit); g.Scale = sc / 100f; went = true; }
        if (went) { group?.Apply(s.Edit); changed = true; }
        if (_piece >= 0)
        {
            // 0.2.74: an on/off switch for this part in Penumbra (saved with the piece)
            bool sw = s.Edit.Switches.ContainsKey(_piece);
            if (Theme.Check($"On/off switch in Penumbra##psw{_piece}", ref sw))
            {
                foreach (int k in _ticks) if (sw) s.Edit.Switches.TryAdd(k, $"Part {k + 1}"); else s.Edit.Switches.Remove(k);
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Save puts a tick for this part in the mod's \"Show parts (Tailor)\" list in Penumbra (ticked to start with):\n" +
                                                        "untick it there and the part is hidden. Every part with a switch gets its own tick.");
            if (sw)
            {
                ImGui.SameLine();
                var nm = s.Edit.Switches[_piece];
                ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
                if (ImGui.InputText($"##pswn{_piece}", ref nm, 40) && nm.Trim().Length > 0) { s.Edit.Switches[_piece] = nm.Trim(); changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Its name in Penumbra's list.");
            }
            float dn = e.DragNear * 100f;
            ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
            if (ImGui.DragFloat("Neighbours follow (cm)", ref dn, 0.05f, 0, 15, dn <= 0 ? "off" : "%.1f")) { e.DragNear = Math.Max(0, dn) / 100f; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Moving, turning or sizing this part drags the other parts along where they meet it,\nfading out over this distance - so no seam opens. 0 = off.");
        }
        float inf = e.Inflate * 1000f;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (ImGui.DragFloat("Puff out (mm)", ref inf, 0.05f, -20, 20, "%.2f")) { e.Inflate = inf / 1000f; changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pushes every point out along its surface (negative pulls in) - for clipping.\n" +
                                                    "On the whole piece, this moves the clothes only: the skin in it stays where it is.");
        bool rw = e.Reweight;
        if (!s.IsHair && Theme.Check("Copy all weights from the body", ref rw)) { e.Reweight = rw; changed = true; }
        if (!s.IsHair && ImGui.IsItemHovered()) ImGui.SetTooltip("Every point takes the bone weights of the skin under it (like Copy Weights). For tight pieces; loose cloth may follow the body too closely.");
        if (s.IsHair) Dim("Hair: its weights and sway are on the Hair / Hats tab.");
        if (_piece >= 0 && !s.IsHair)
        {
            float j = e.NoYas ? 0f : Math.Min(1f, e.Jiggle) * 100f;
            ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
            if (Theme.SliderFloat("Jiggle on this part", ref j, 0, 100, "%.0f%%")) { e.Jiggle = Math.Clamp(j / 100f, 0f, 1f); e.NoYas = false; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How much this part follows the body's jiggle, on top of the YAS sliders.\n" +
                "0% = none (stiff bits: belts, buckles, armour plates, jewellery) - any jiggle it had comes off.\n100% = like the skin.\nCtrl+click to type a number.");
            int mi0 = m.LodMeshes(0).ElementAtOrDefault(_piece);
            string mat0 = mi0 < m.Meshes.Count && m.Meshes[mi0].MaterialIndex < m.MaterialNames.Count ? m.MaterialNames[m.Meshes[mi0].MaterialIndex] : "";
            if (BodySurface.IsSkinMaterial(mat0)) Dim("Fit: this part is skin - it always keeps its own weights (Tight cloth copies it).");
            else
            {
                string FitName(ClothFit f) => f == ClothFit.Same ? $"Like the whole piece ({Fits.First(x => x.fit == (s.Edit.Yas.Fit == ClothFit.Same ? ClothFit.AsMade : s.Edit.Yas.Fit)).label})" : Fits.First(x => x.fit == f).label;
                ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
                if (ImGui.BeginCombo("Fit of this part", FitName(e.Fit)))
                {
                    foreach (var f in new[] { ClothFit.Same, ClothFit.AsMade, ClothFit.Tight, ClothFit.Soft })
                    {
                        if (ImGui.Selectable(FitName(f), e.Fit == f)) { e.Fit = f; changed = true; }
                        if (f != ClothFit.Same && ImGui.IsItemHovered()) ImGui.SetTooltip(Fits.First(x => x.fit == f).tip);
                    }
                    ImGui.EndCombo();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("A dress with a tight top and a loose skirt: the top part Tight, the skirt Soft.\nSoft uses the Softness set on the Jiggle tab.");
            }
            if (!s.Edit.Yas.Enabled && !s.Edit.RemoveYas) { ImGui.SameLine(); ImGui.TextDisabled("(needs Add YAS jiggle, on the Jiggle tab)"); }
        }
        ImGui.Spacing();
        if (asWas != null) changed |= SameForTicked(s, asWas, e);
        if (Theme.SoftButton(Ico.Undo, _ticks.Count > 1 ? "Reset these parts" : "Reset this part"))
        {
            s.Moves.Before(s.Edit); s.Moves.Done();
            s.KeepCopy($"before Reset part {(_piece < 0 ? "(whole piece)" : string.Join(", ", _ticks.Select(k => k + 1)))}");
            if (_piece < 0) s.Edit.Whole = new MeshEdit(); else foreach (int k in _ticks) s.Edit.Meshes[k] = new MeshEdit();
            changed = true;
        }
        if (changed) s.Changed();
    }

    /// <summary>0.2.90: a setting changed while several parts are ticked goes on all of them (the moves are shared already).</summary>
    bool SameForTicked(Session s, MeshEdit was, MeshEdit now)
    {
        bool any = false;
        foreach (int k in _ticks.Where(k => k != _piece))
        {
            if (!s.Edit.Meshes.TryGetValue(k, out var o)) o = s.Edit.Meshes[k] = new MeshEdit();
            void Copy<T>(T a, T b, Action<T> put) { if (!EqualityComparer<T>.Default.Equals(a, b)) { put(b); any = true; } }
            Copy(was.Inflate, now.Inflate, v => o.Inflate = v); Copy(was.DragNear, now.DragNear, v => o.DragNear = v); Copy(was.Reweight, now.Reweight, v => o.Reweight = v);
            Copy(was.NoYas, now.NoYas, v => o.NoYas = v); Copy(was.Jiggle, now.Jiggle, v => o.Jiggle = v); Copy(was.Fit, now.Fit, v => o.Fit = v);
            Copy(was.Follow, now.Follow, v => { if (Follow.PartOf(v) != k) o.Follow = v; }); Copy(was.FollowBends, now.FollowBends, v => o.FollowBends = v); Copy(was.FollowNear, now.FollowNear, v => o.FollowNear = v);
        }
        return any;
    }

    void DrawFollows(Session s, MeshEdit e)
    {
        ImGui.Spacing();
        var d = _p.Donors;
        bool part = _piece >= 0;
        string Label(string k) => k switch
        {
            "" => part && Follow.Active(s.Edit.Whole.Follow) ? "Same as the whole piece" : "Its own weights (as the mod made it)",
            Follow.Own => "Its own weights (as the mod made it)",
            Follow.Head => "Head - doesn't move",
            Follow.Body => "Body (My body tab)",
            _ when Follow.PartOf(k) >= 0 => $"Part {Follow.PartOf(k) + 1} of this piece (its weights)",
            Follow.Piece => $"{s.Item?.Label ?? "This piece"} (as the mod made it)",
            Follow.Added => "The sections added to it",
            Follow.HairBase => "The rest of the hair",
            _ => d.Models.TryGetValue(k, out var dm) ? dm.Label : k + " (not on your character)",
        };
        bool clothes = s.IsGear;
        bool changed = false;
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo(clothes ? "Weights from##fol" : "Follows##fol", Label(e.Follow)))
        {
            if (d.When == DateTime.MinValue && !d.Loading) d.Load();
            var keys = new List<string> { "" };
            if (part && Follow.Active(s.Edit.Whole.Follow)) keys.Add(Follow.Own);
            keys.Add(Follow.Head);
            foreach (var (kind, _, _) in DonorSet.Kinds)
                foreach (var mk in d.Models.Keys.Where(x => x.Split('#')[0] == kind).OrderBy(x => x)) keys.Add(mk);
            if (_p.Body != null) keys.Add(Follow.Body);
            // 0.2.48: this piece itself, as its mod made it (the shoes, when socks were added to them)
            if (clothes) keys.Add(Follow.Piece);
            // 0.2.47: another part of this piece
            if (s.Model != null)
            {
                int np = s.Model.LodMeshes(0).Count();
                for (int pn = 0; pn < np; pn++) if (pn != _piece) keys.Add($"part:{pn}");
            }
            foreach (var k in keys)
                if (ImGui.Selectable(Label(k) + "##f" + k, e.Follow == k))
                {
                    e.Follow = k; changed = true;
                    // copying from clothes, another part or the body: point by point (bends), so it drapes like the donor
                    if (Follow.PartOf(k) >= 0 || k == Follow.Piece || DonorSet.IsGear(k) || (clothes && k == Follow.Body)) e.FollowBends = true;
                }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered() && clothes) ImGui.SetTooltip("Copy the weights this " + (part ? "part" : "piece") + " moves with from something else, point by point:\n" +
            "the body (My body tab), a piece you're wearing (Chest, Hands, Legs, Feet), or another part of this piece.\n" +
            "Each point takes the weights of the nearest spot on it - like Add YAS jiggle does with your body.");
        else if (ImGui.IsItemHovered()) ImGui.SetTooltip("What this " + (part ? "part" : "piece") + " moves with. Face: it rides the face spot it touches -\n" +
            "lips for a lip ring, eyebrow for a brow bar, nose for a nose stud. Ears / Tail slot: your ear model\n" +
            "(ears in the tail slot count). Body: for navel or nipple pieces. Head: rigid, never moves on its own.");
        ImGui.SameLine();
        if (ImGui.SmallButton(d.Loading ? "Looking...##don" : "Look again##don") && !d.Loading) d.Load();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Find your face, ears, hair and tail models again (after changing them in Penumbra).");
        if (Follow.Active(e.Follow) && e.Follow != Follow.Head)
        {
            bool bends = e.FollowBends;
            if (Theme.Check("Bends with the surface##fb", ref bends)) { e.FollowBends = bends; changed = true; }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off (best for piercings): the whole part moves as one with the spot it touches.\n" +
                "On: every point takes the weights under it - for chains or anything that should drape and bend.");
            if (e.FollowBends)
            {
                // 0.2.58: only near it (socks on shoes: the bit on the shoe moves with it, the calf keeps its own)
                bool nearOn = e.FollowNear > 0f;
                if (Theme.Check("Only where it touches##fnr", ref nearOn)) { e.FollowNear = nearOn ? 0.015f : 0f; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("On: only the points close to it take its weights; further away they blend back to\n" +
                    "their own. For socks over shoes: the bit over the shoe moves with it, the calf with your leg.");
                if (nearOn)
                {
                    float nr = e.FollowNear * 100f;
                    ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
                    if (ImGui.SliderFloat("How close (cm)##fnrs", ref nr, 0.5f, 10f, "%.1f")) { e.FollowNear = nr / 100f; changed = true; }
                }
            }
        }
        // what it took
        var last = s.Last;
        if (last != null && last.Followed.Count > 0)
        {
            IEnumerable<int> parts = part ? new[] { _piece } : last.Followed.Keys.OrderBy(k => k).Take(4);
            foreach (var k in parts)
            {
                if (!last.Followed.TryGetValue(k, out var f)) continue;
                var col = f.dist > 0.01f ? Theme.Peach : Theme.Mint;
                ImGui.TextColored(col, $"{(part ? "" : $"Part {k + 1}: ")}follows {Follow.Describe(f.w)}{(f.bends ? " (bends)" : "")}");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join("\n", f.w.OrderByDescending(kv => kv.Value).Select(kv => $"{Follow.Friendly(kv.Key)} ({kv.Key}) {kv.Value:P0}")));
                if (f.dist > 0.01f) ImGui.TextColored(col, $"  It's {f.dist * 100:F1} cm from that model - move it to sit on the spot first.");
            }
        }
        if (d.Loading || (Follow.Active(e.Follow) && d.Note.Length > 0)) ImGui.TextDisabled(d.Note);
        // 0.2.52: Fit onto - sit this part on another model (socks on shoes), pushed out where they cross
        if (clothes && part)
        {
            ImGui.Spacing();
            var fk = new List<string> { "", Follow.Piece };
            foreach (var kind in new[] { "sho", "dwn", "top", "glv" })
                foreach (var mk in d.Models.Keys.Where(x => x.Split('#')[0] == kind).OrderBy(x => x)) fk.Add(mk);
            string FL(string k) => k.Length == 0 ? "Off" : Label(k);
            ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo("Fit onto##fon", FL(e.FitOnto)))
            {
                foreach (var k in fk)
                    if (ImGui.Selectable(FL(k) + "##fo" + k, e.FitOnto == k))
                    {
                        e.FitOnto = k; changed = true;
                    }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sits this part on another model - socks on shoes, gloves on sleeves.\n" +
                "Where they cross, this part moves just outside it (Over) or just inside (Into), easing the cloth round it.\n" +
                "Its weights stay as they are: to copy the other model's too, use Weights from above.");
            if (e.FitOnto.Length > 0)
            {
                bool into = e.FitInto;
                if (ImGui.RadioButton("Over it##foo", !into)) { e.FitInto = false; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Bunched over the top of it, like leg warmers over boots.");
                ImGui.SameLine();
                if (ImGui.RadioButton("Into it##foi", into)) { e.FitInto = true; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tucked inside it, like socks inside shoes.");
                if (!e.FitInto)
                {
                    float cv = e.FitCover * 100f;
                    ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
                    if (ImGui.SliderFloat("Covers its top (cm)##foc", ref cv, 0f, 30f, "%.1f")) { e.FitCover = cv / 100f; changed = true; }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far down from its top this part may sit over it. Lower than that stays hidden inside.");
                }
                float gp = e.FitGap * 1000f;
                ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
                if (ImGui.SliderFloat("Gap (mm)##fog", ref gp, 0f, 10f, "%.1f")) { e.FitGap = gp / 1000f; changed = true; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far this part stays off it. More if it still shows through in places.");
            }
        }
        if (changed) s.Changed();
    }

    // ------------------------------------------------------------------ Piercing toggles
    void StartToggleScan()
    {
        if (_tgScanning) return;
        _tgRoot = _p.Penumbra.ModDirectory();
        var list = _p.Penumbra.ModList();
        if (_tgRoot.Length == 0) { _tgStatus = "Penumbra isn't running."; return; }
        _tgScanning = true;
        _tgStatus = $"Looking through {list.Count} mods...";
        string root = _tgRoot;
        System.Threading.Tasks.Task.Run(() =>
        {
            var rows = new List<(ModToggleInfo, TogglePlan)>();
            string status;
            try
            {
                var all = new List<ModToggleInfo>();
                foreach (var kv in list)
                {
                    var info = ToggleNames.Scan(Path.Combine(root, kv.Key), kv.Key);
                    if (info == null) continue;
                    if (info.Name == kv.Key && kv.Value.Length > 0) info.Name = kv.Value;
                    all.Add(info);
                }
                int withLists = 0;
                foreach (var m in all.Where(x => x.HasLists).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    withLists++;
                    try
                    {
                        var plan = ToggleNames.PlanUnique(Path.Combine(root, m.Dir), m, all);
                        if (!plan.Nothing) rows.Add((m, plan));
                    }
                    catch (Exception e) { rows.Add((m, new TogglePlan { Tag = "!" + e.Message })); }
                }
                status = withLists == 0 ? "No mods with tick-lists made by Add Toggles to Mod."
                       : rows.Count == 0 ? $"All good: the toggles in your {withLists} mod(s) with Add Toggles lists have their own names."
                       : $"{rows.Count} of your {withLists} mod(s) with Add Toggles lists share toggle names with another mod:";
            }
            catch (Exception e) { status = "Couldn't look through the mods: " + e.Message; }
            Plugin.FrameworkService.RunOnFrameworkThread(() => { _tgRows = rows; _tgStatus = status; _tgScanning = false; });
        });
    }

    /// <summary>Files of a mod changed on disk (toggle names, a restore). The open piece reads its file
    /// again when it's one of them - keeping its edits when only names changed - and its preview comes back.</summary>
    void AfterModFilesChanged(string modDir, IEnumerable<string> relPaths, bool sameShape)
    {
        _status.Refresh(_worn, _p.Backups, _p.EqpTable(), _p.Penumbra.ModDirectory());   // a restore or toggles changed files
        var s = _p.Session;
        var cur = s.Item;
        if (cur == null) return;
        bool hit = string.Equals(cur.ModDir, modDir, StringComparison.OrdinalIgnoreCase)
                   && relPaths.Any(f => string.Equals(cur.RelPath.Replace('\\', '/'), f.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
        if (hit && !sameShape) { s.Reload(); return; }       // a restore: start again from the file now on disk
        if (hit) s.RefreshFromDisk();
        s.Changed();                                          // the preview was stopped for the reload
    }

    void DrawToggles()
    {
        if (_tgOpenRequest) { ImGui.OpenPopup("Fix piercing toggles"); _tgOpenRequest = false; }
        ImGui.SetNextWindowSize(new Vector2(680, 440), ImGuiCond.Appearing);
        bool open = true;
        if (!ImGui.BeginPopupModal("Fix piercing toggles", ref open, ImGuiWindowFlags.None)) return;
        ImGui.TextWrapped("Piercing tick boxes from two different mods with the same name switch each other: Penumbra lets only one mod's tick box count. " +
                          "\"Make unique\" gives a mod's toggles their own names (its 3-letter code in front), so each mod's tick boxes switch only its own pieces. " +
                          "The tick boxes keep their names. Only toggle lists made by Add Toggles to Mod (Husk & Bone's Blender tools) are changed.");
        ImGui.Separator();
        if (_tgDone.Length > 0) ImGui.TextColored(Theme.Mint, _tgDone);
        if (_tgConfirm is { } c)
        {
            var (mod, plan) = c;
            ImGui.TextWrapped($"Give these toggles in \"{mod.Name}\" their own names (code {plan.Tag})?");
            foreach (var kv in plan.Renames)
                ImGui.BulletText($"{kv.Key}  ->  {kv.Value}    (also in {string.Join(", ", plan.SharedWith.TryGetValue(kv.Key, out var w) ? w : new List<string>())})");
            ImGui.TextWrapped($"{plan.Models} model(s) and {plan.ListFiles} list file(s) of this mod change. They go to Backups first (Backups tab > Restore puts them all back).");
            if (plan.NotInModels.Count > 0)
                ImGui.TextColored(Theme.Peach, $"Not in any of its models (only the switch is renamed): {ToggleNames.Pretty(plan.NotInModels)}.");
            if (ImGui.Button("Do it"))
            {
                try
                {
                    var root = Path.Combine(_tgRoot, mod.Dir);
                    _p.Backups.SaveSet(root, mod.Dir, mod.Name, plan.Files, plan.ShaBefore,
                        $"toggles given their own names (code {plan.Tag}): {ToggleNames.Pretty(plan.Renames.Keys)}");
                    _p.Penumbra.StopPreview();
                    _p.Penumbra.ReloadMod(mod.Dir);
                    _p.Penumbra.RedrawPlayer();
                    AfterModFilesChanged(mod.Dir, plan.Files.Keys, sameShape: true);
                    _tgDone = $"Done: \"{mod.Name}\" - {plan.Renames.Count} toggle(s) have their own names now. Untick and tick a box in Penumbra to check it.";
                }
                catch (Exception ex) { _tgDone = ""; _tgStatus = "Couldn't change it (nothing was changed): " + ex.Message; }
                _tgConfirm = null;
                StartToggleScan();
            }
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) _tgConfirm = null;
        }
        else
        {
            if (ImGui.Button("Look again") && !_tgScanning) { _tgDone = ""; StartToggleScan(); }
            ImGui.SameLine();
            ImGui.TextWrapped(_tgStatus);
            if (!_tgScanning && _tgRows.Count > 0 && ImGui.BeginTable("##tg", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY,
                                                                      new Vector2(0, -ImGui.GetFrameHeightWithSpacing() * 1.4f)))
            {
                ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                ImGui.TableSetupColumn("Same names as another mod", ImGuiTableColumnFlags.WidthStretch, 1.6f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 100);
                ImGui.TableHeadersRow();
                foreach (var (mod, plan) in _tgRows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.TextWrapped(mod.Name);
                    if (_p.Session.Item is { } openPiece && string.Equals(openPiece.ModDir, mod.Dir, StringComparison.OrdinalIgnoreCase))
                        ImGui.TextDisabled("(the piece you have open is from this mod - it stays open, edits kept)");
                    ImGui.TableNextColumn();
                    if (plan.Tag.StartsWith('!')) { ImGui.TextColored(Theme.Rose, "Can't read it: " + plan.Tag.Substring(1)); continue; }
                    ImGui.TextWrapped(ToggleNames.Pretty(plan.Renames.Keys));
                    var others = plan.SharedWith.Values.SelectMany(x => x).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
                    ImGui.TextDisabled("also in: " + string.Join(", ", others));
                    ImGui.TableNextColumn();
                    if (ImGui.Button($"Make unique##{mod.Dir}")) _tgConfirm = (mod, plan);
                }
                ImGui.EndTable();
            }
        }
        if (ImGui.Button("Close")) { _tgConfirm = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    // ------------------------------------------------------------------ Body
    void DrawBody()
    {
        Theme.Section(Ico.Mannequin, "The body the jiggle comes from");
        Theme.Wrapped("Tailor copies YAS jiggle (and copied weights) from a body - normally the one you're wearing (your Neolithe YAS AIO, for example). " +
                      "Wear it in Penumbra with the YAS skeleton, then click below. Click again after you change your body mod or its options.", Theme.Muted);
        ImGui.Spacing();
        bool worn = _p.Config.BodyWorn;
        if (Theme.BigButton(Ico.Mannequin, worn ? "Look again at the body I'm wearing" : "Use the body I'm wearing", !_p.BodyLoading)) UseWornBody();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Asks Penumbra which chest, legs, hands and feet body models your character has on right now -\n" +
            "whatever body mod and options are turned on. Click again after you change your body mod or its options.");
        ImGui.Spacing();
        Theme.Wrapped(_p.BodyStatus, _p.Body != null ? Theme.Mint : Theme.Peach);
        if (worn)
        {
            if (_p.WornBody.Count > 0 && ImGui.BeginTable("##wornbody", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 60);
                ImGui.TableSetupColumn("Mod");
                ImGui.TableSetupColumn("File");
                ImGui.TableHeadersRow();
                foreach (var f in _p.WornBody)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.Text(f.Slot);
                    ImGui.TableNextColumn(); ImGui.Text(f.ModName);
                    ImGui.TableNextColumn(); ImGui.TextDisabled(Path.GetFileName(f.File));
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(f.GamePath + "\n" + f.File);
                }
                ImGui.EndTable();
            }
        }
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader("Or pick the body models by hand", worn ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.DefaultOpen)) return;
        ImGui.TextWrapped("Pick the mod with your YAS body (for example your Neolithe YAS export), then tick its chest, legs, hands and feet models.");
        var mods = _p.Penumbra.ModList();
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        ImGui.InputText("Search mods", ref _modFilter, 128);
        if (ImGui.BeginChild("##mods", new Vector2(0, 160), true))
        {
            foreach (var (dir, name) in mods.OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase))
            {
                if (_modFilter.Length > 0 && !name.Contains(_modFilter, StringComparison.OrdinalIgnoreCase) && !dir.Contains(_modFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (ImGui.Selectable($"{name}##{dir}", dir == _bodyMod))
                {
                    _bodyMod = dir;
                    Scan();
                }
            }
        }
        ImGui.EndChild();
        if (_bodyMod.Length == 0) return;
        ImGui.Text("Models in " + mods.GetValueOrDefault(_bodyMod, _bodyMod) + ":");
        if (_cands.Count == 0 && _scanNote.Length == 0) Scan();
        bool scanning = _scanNote.StartsWith("Looking");
        if (_scanNote.Length > 0) ImGui.TextWrapped(_scanNote);
        if (ImGui.BeginChild("##cands", new Vector2(0, -ImGui.GetFrameHeightWithSpacing() * 1.5f), true))
        {
            foreach (var c in _cands)
            {
                bool on = _picked.Contains(c.RelPath);
                if (Theme.Check($"{c.Slot}: {c.RelPath}##{c.RelPath}", ref on)) { if (on) _picked.Add(c.RelPath); else _picked.Remove(c.RelPath); }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{c.Points:N0} points, {c.YasBones} YAS bones{(c.Race.Length > 0 ? ", " + c.Race : "")}");
            }
        }
        ImGui.EndChild();
        if (ImGui.Button($"Use these ({_picked.Count})") && _picked.Count > 0 && !_p.BodyLoading && !scanning)
        {
            _p.Config.BodyModDir = _bodyMod;
            _p.Config.BodyFiles = _picked.ToList();
            _p.Config.BodyWorn = false;
            _p.WornBody = new();
            _p.SaveConfig();
            _p.LoadBody();
        }
    }

    void Scan()
    {
        _cands = new(); _picked = new(); _scanNote = "Looking through the mod...";
        var mod = _bodyMod;
        var root = Path.Combine(_p.Penumbra.ModDirectory(), mod);
        bool same = mod == _p.Config.BodyModDir;
        var saved = _p.Config.BodyFiles.ToList();
        System.Threading.Tasks.Task.Run(() =>
        {
            var problems = new List<string>();
            var cands = BodyFiles.Scan(root, problems.Add);
            var picked = new HashSet<string>();
            foreach (var f in same ? saved : BodyFiles.DefaultPick(cands))
                if (cands.Any(c => c.RelPath == f)) picked.Add(f);
            string note = cands.Count == 0 ? "No body models with YAS bones in this mod." : "";
            if (problems.Count > 0) note += (note.Length > 0 ? " " : "") + $"{problems.Count} model(s) couldn't be read.";
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (_bodyMod != mod) return;
                _cands = cands; _picked = picked; _scanNote = note;
            });
        });
    }

    /// <summary>Move / Turn / Size for both gizmos (the body view's and the one on your character),
    /// and the switch for the one on your character.</summary>
    void DrawGizmoControls()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Gizmo:");
        foreach (var (op, label) in new[] { (ImGuizmoOperation.Translate, "Move"), (ImGuizmoOperation.Rotate, "Turn"), (ImGuizmoOperation.Scale, "Size") })
        {
            ImGui.SameLine();
            if (ImGui.RadioButton(label + "##wgo", _p.View.Op == op)) { _p.View.Op = op; _p.View.Using = BodyView.Tool.Gizmo; }
        }
        ImGui.SameLine(); MoveUndoButtons(_p.Session, "wgu");
        ImGui.SameLine();
        bool on = _p.Config.WorldGizmo;
        if (Theme.Check("On my character##wg", ref on)) { _p.Config.WorldGizmo = on; _p.SaveConfig(); }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The gizmo on your character in the game too, on the part picked above (while the Edits tab is open).\n" +
                             "Drag it like the one in the body view: a dotted outline shows where the part goes,\n" +
                             "and the preview updates when you let go. Hover it to see which part it moves.");
        if (on && _p.World.Status.Length > 0) ImGui.TextDisabled(_p.World.Status);
    }

    // ------------------------------------------------------------------ Body view (its own window since 0.1.17)
    /// <summary>0.1.19: a button, not a tick box: opens the body view - or, when
    /// it's open, brings it to the front, unfolded. Closed with its own X.</summary>
    void ViewButton()
    {
        if (Theme.SoftButton(Ico.Eye, "Open body view##bv")) _p.ViewWindow.Show();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Your body (and the piece) in its own window - resize it, turn it with the right mouse button,\nmove it with the middle one, zoom with the wheel. Coloured by physics or by how the piece moves.\n" +
                                                    "Also: the eye at the top of this window, or /tailor view. Close it with its X.");
    }

    // ------------------------------------------------------------------ Physics
    static readonly (PhysArea a, string label)[] PhysRows =
    {
        (PhysArea.Chest, "Chest"), (PhysArea.Butt, "Butt"), (PhysArea.Belly, "Belly"), (PhysArea.Thighs, "Thighs"), (PhysArea.Groin, "Groin"),
        (PhysArea.Skirt, "Skirt"), (PhysArea.Hair, "Hair"), (PhysArea.Ears, "Ears"), (PhysArea.Tail, "Tail"),
    };

    void DrawPhysics()
    {
        var ph = _p.Physics;
        ph.Watching();
        var i = ph.Info;
        if (ImGui.BeginChild("##physl", new Vector2(0, 0), false))
        {
            Theme.Section(Ico.Jelly, "Your physics");
            Theme.Wrapped("Change how each area moves under \"Change it\" (shown on you as you go, saved into a mod of Tailor's own - your physics mod is never changed), or pick your physics mod's options at the bottom.", Theme.Muted);
            if (Theme.SoftButton(Ico.Refresh, "Look again") && !ph.Loading) ph.Load();
            ImGui.SameLine();
            ViewButton();
            ImGui.SameLine();
            ImGui.TextDisabled(ph.Loading ? "Reading..." : i.When == DateTime.MinValue ? "" : $"read {i.When.ToLocalTime():t}");
            ImGui.Separator();
            if (i.Race.Length > 0)
            {
                ImGui.Text("Your physics comes from:");
                ImGui.SameLine();
                ImGui.TextColored(Theme.Bright, i.ModName.Length > 0 ? i.ModName : "?");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(i.GamePath + (i.File.Length > 0 ? "\n" + i.File : ""));
                if (i.ModDir.Length > 0 && i.Collection != null && !i.ModEnabled)
                    ImGui.TextColored(Theme.Peach, "(Penumbra says this mod is off in your collection - something else may be forcing it.)");
            }
            if (i.Note.Length > 0) ImGui.TextWrapped(i.Note);
            if (ph.Error.Length > 0) ImGui.TextColored(Theme.Rose, ph.Error);

            if (i.Loaded)
            {
                ImGui.Spacing();
                ImGui.TextDisabled("What it does per area (read from the file - a rough guide, not a simulation):");
                if (ImGui.BeginTable("##phys", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
                {
                    ImGui.TableSetupColumn("Area", ImGuiTableColumnFlags.WidthFixed, 60);
                    ImGui.TableSetupColumn("Swing");
                    ImGui.TableSetupColumn("Bounce");
                    ImGui.TableSetupColumn("Speed");
                    ImGui.TableSetupColumn("Pull back");
                    ImGui.TableSetupColumn("Overall");
                    ImGui.TableHeadersRow();
                    foreach (var (a, label) in PhysRows)
                    {
                        if (!i.Areas.TryGetValue(a, out var inf) || inf.Chains == 0)
                        {
                            if (Array.IndexOf(PhysicsReport.BodyAreas, a) < 0) continue;
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn(); ImGui.Text(label);
                            ImGui.TableNextColumn(); ImGui.TextDisabled("no physics");
                            continue;
                        }
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn(); ImGui.Text(label);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.Join(", ", inf.Bones));
                        if (!inf.On) { ImGui.TableNextColumn(); ImGui.TextDisabled("off"); continue; }
                        Bar(inf.SwingBar, inf.SwingDeg >= 179 ? "no limit" : $"{inf.SwingDeg:F0} deg", "Largest swing limit of its bones (cone angle).");
                        Bar(inf.BounceBar, $"{inf.BounceBar:P0}", $"How long it keeps wobbling - from the damping ({inf.Dampening:F3}; lower damping = more bounce).");
                        Bar(inf.SpeedBar, $"{inf.MaxSpeed:0.#}", "Top speed it may move at (the file's max speed). Low = lazy, high = snappy.");
                        Bar(inf.PullBar, $"{inf.PullBar:P0}", $"How strongly it springs back (anchor stiffness {inf.PullBack:F3}, follow animation {inf.Follow:F2}).");
                        Bar(inf.Movement, $"{inf.Movement:P0}", "A rough mix of the four - the body view colours by this.");
                    }
                    ImGui.EndTable();
                }
            }

            DrawPhysicsChange(ph, i);

            if (i.Groups.Count > 0)
            {
                Theme.Section(Ico.Sliders, $"{(i.OptionsOf.Length > 0 ? i.OptionsOf : i.ModName)}'s physics options" + (i.CollectionName.Length > 0 ? $"  (collection: {i.CollectionName})" : ""));
                ImGui.TextDisabled("Ticking these changes the mod's options in Penumbra - same as clicking them there.");
                foreach (var (g, opts, type) in i.Groups)
                {
                    ImGui.Spacing();
                    ImGui.Text(g);
                    var chosen = i.Chosen.GetValueOrDefault(g) ?? new List<string>();
                    ImGui.Indent();
                    for (int k = 0; k < opts.Length; k++)
                    {
                        var o = opts[k];
                        bool on = chosen.Contains(o);
                        if (type == 0)
                        {
                            if (ImGui.RadioButton($"{o}##{g}{k}", on) && !on) ph.Choose(g, new List<string> { o });
                        }
                        else if (Theme.Check($"{o}##{g}{k}", ref on))
                        {
                            var next = opts.Where(x => x == o ? on : chosen.Contains(x)).ToList();
                            ph.Choose(g, next);
                        }
                    }
                    ImGui.Unindent();
                }
            }
            else if (i.ModDir.Length > 0 && i.Loaded)
                ImGui.TextDisabled($"{i.ModName} has no option groups with \"physics\" in the name.");
        }
        ImGui.EndChild();
    }

    // 0.2.71: changing the body physics per area (simple sliders, Advanced for each of the file's numbers)
    static readonly (PhysArea a, string label)[] ChangeRows =
        { (PhysArea.Chest, "Chest"), (PhysArea.Butt, "Butt"), (PhysArea.Belly, "Belly"), (PhysArea.Thighs, "Thighs"), (PhysArea.Groin, "Groin") };

    void DrawPhysicsChange(PhysicsLoader ph, PhysicsInfo i)
    {
        Theme.Section(Ico.Wand, "Change it");
        if (!i.Loaded || i.Base == null) { ImGui.TextDisabled(ph.Loading ? "Reading..." : "Waiting for your physics to be read."); return; }
        Theme.Wrapped($"Changes go on top of {i.BaseFrom}'s physics and show on you a moment after you move a slider. Save puts them in a mod of " +
                      $"Tailor's own, \"{PhysicsLoader.OwnMod}\", above your physics mod - turn it off in Penumbra to go back.", Theme.Muted);
        float w = Math.Min(260f * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X * 0.5f);
        bool any = false;
        foreach (var (a, label) in ChangeRows)
        {
            if (!i.BaseAreas.TryGetValue(a, out var b) || b.Chains == 0 || !b.On) continue;
            any = true;
            var t = ph.TuneOf(a);
            ImGui.Spacing();
            ImGui.TextColored(Theme.Bright, label);
            ImGui.SameLine();
            if (Theme.Check($"Off##pho{a}", ref t.Off)) ph.TuneMoved();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("No physics here: it just follows your animations.");
            if (t.Any) { ImGui.SameLine(); if (ImGui.SmallButton($"As made##phr{a}")) { ph.Tune[a] = new AreaTune(); ph.TuneMoved(); continue; } }
            if (t.Off) continue;
            ImGui.Indent();
            bool m = false;
            ImGui.SetNextItemWidth(w); m |= Theme.SliderFloat($"Movement##phm{a}", ref t.Movement, 0.25f, 3f, "%.2fx");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far it may swing and how loosely it's held. Above 1: moves more.");
            ImGui.SetNextItemWidth(w); m |= Theme.SliderFloat($"Bounce##phb{a}", ref t.Bounce, 0.25f, 3f, "%.2fx");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How long it keeps wobbling after you stop. Above 1: wobbles longer.");
            ImGui.SetNextItemWidth(w); m |= Theme.SliderFloat($"Speed##phs{a}", ref t.Speed, 0.25f, 3f, "%.2fx");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("How fast it may move. Below 1: lazier; above 1: snappier.");
            if (ImGui.TreeNode($"Advanced##pha{a}"))
            {
                ImGui.TextDisabled("Each of the file's numbers on its own (1x = as your physics mod has it), on top of the sliders above.");
                void Adv(string name, ref float v, string was, string tip)
                {
                    ImGui.SetNextItemWidth(w);
                    if (Theme.SliderFloat($"{name}##pv{name}{a}", ref v, 0f, 4f, "%.2fx")) m = true;
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
                    ImGui.SameLine(); ImGui.TextDisabled(was);
                }
                Adv("Swing limit", ref t.Swing, $"file: {b.SwingDeg:0} deg", "How far each bone may swing (its cone).");
                Adv("Damping", ref t.Damping, $"file: {b.Dampening:0.000}", "How quickly a wobble dies down. Higher = settles sooner.");
                Adv("Max speed", ref t.MaxSpeed, $"file: {b.MaxSpeed:0.#}", "The top speed it may move at.");
                Adv("Pull back", ref t.PullBack, $"file: {b.PullBack:0.000}", "How strongly it springs back to its place.");
                Adv("Follow animation", ref t.Follow, $"file: {b.Follow:0.00}", "How much it's held to your animation's pose.");
                Adv("Weight", ref t.Weight, $"file: {b.Sag:0.00}", "How heavily gravity pulls it down.");
                ImGui.TreePop();
            }
            ImGui.Unindent();
            if (m) ph.TuneMoved();
        }
        if (!any) { ImGui.TextDisabled("Your physics doesn't move any body area Tailor can change (chest, butt, belly, thighs, groin)."); return; }
        ImGui.Spacing();
        bool noSave = !ph.TuneChanged || ph.Saving;
        if (noSave) ImGui.BeginDisabled();
        if (Theme.SoftButton(Ico.Check, ph.Saving ? "Saving..." : "Save")) ph.Save();
        if (noSave) ImGui.EndDisabled();
        ImGui.SameLine();
        bool noUndo = !ph.TuneChanged && !ph.Previewing;
        if (noUndo) ImGui.BeginDisabled();
        if (Theme.SoftButton(Ico.Undo, "Undo changes")) ph.Undo();
        if (noUndo) ImGui.EndDisabled();
        if (i.Tailored && !ph.Previewing)
        {
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Close, $"Turn \"{PhysicsLoader.OwnMod}\" off")) ph.TakeOff();
        }
        if (ph.Previewing && ph.TuneChanged) ImGui.TextColored(Theme.Peach, "Showing on you - not saved yet.");
        if (ph.TuneNote.Length > 0) Theme.Wrapped(ph.TuneNote, Theme.Muted);
    }

    static void Bar(float v, string text, string tip)
    {
        ImGui.TableNextColumn();
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, ImGui.ColorConvertFloat4ToU32(new Vector4(WeightView.Heat(v), 1)));
        ImGui.ProgressBar(Math.Clamp(v, 0, 1), new Vector2(-1, 0), text);
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
    }

    // ------------------------------------------------------------------ Backups
    // 0.2.11: every kind of backup (textures from the Size tab too), four views, a search, and a backup folder people pick.
    int _bkView = -1;                      // 0 this piece, 1 what I'm wearing, 2 Size tab textures, 3 everything (-1: not picked yet)
    string _bkSearch = "";
    List<BackupEntry> _bkAll = new();
    bool _bkLoading, _bkMoving, _bkRootMissing, _bkPickDefault;
    DateTime _bkLastDraw;
    string _bkUse = "", _bkPick = "", _bkPickProblem = "", _bkNote = "", _bkErr = "";
    readonly FileDialogManager _dialog = new();

    /// <summary>A backup from a mod you have on now (any of its files: models, textures, sets).</summary>
    bool WornBackup(BackupEntry e) => _worn.Any(w => string.Equals(w.ModDir, e.Mod, StringComparison.OrdinalIgnoreCase));

    static bool IsSizeTab(BackupEntry e) => !e.IsSet && e.Note.EndsWith("Size tab", StringComparison.Ordinal);

    static string KindOf(BackupEntry e) => e.IsSet ? "Several files" : Path.GetExtension(e.File).ToLowerInvariant() switch
    {
        ".tex" => "Texture", ".mdl" => "Model", ".json" => "Settings", ".sklb" or ".phyb" or ".pbd" or ".skp" => "Skeleton", ".mtrl" => "Material", _ => "File",
    };

    /// <summary>Reads every backup's note, and how much room they take, off the game's frame.</summary>
    void LoadBackups()
    {
        if (_bkLoading) return;
        _bkLoading = true;
        string root = _p.Backups.Root;
        Task.Run(() =>
        {
            List<BackupEntry> list = new(); string use = ""; bool missing = !Directory.Exists(root);
            try
            {
                list = _p.Backups.List();
                if (!missing)
                {
                    long bytes = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                    var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
                    use = $"{SizeReport.MiB(bytes)} in {list.Count} backup{(list.Count == 1 ? "" : "s")}  ·  {drive.AvailableFreeSpace / 1073741824.0:0} GB free on {drive.Name.TrimEnd('\\')}";
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the backups"); }
            _p.Framework.RunOnFrameworkThread(() => { _bkAll = list; _bkUse = use; _bkRootMissing = missing; _bkLoading = false; });
        });
    }

    /// <summary>Folders that mustn't hold backups, and why.</summary>
    List<(string, string)> ForbiddenBackupFolders()
    {
        var res = new List<(string, string)>();
        string mods = _p.Penumbra.ModDirectory();
        if (mods.Length > 0) res.Add((mods, "That's inside Penumbra's mods folder: Penumbra would take each backup for a broken mod. Pick a folder outside it."));
        try
        {
            var sqpack = Plugin.Data.GameData.DataPath;                  // ...\game\sqpack
            var install = sqpack.Parent?.Parent;
            if (install != null) res.Add((install.FullName, "That's inside the game's folder. Pick a folder of your own."));
        }
        catch { }
        string xl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher");
        foreach (var sub in new[] { "addon", "installedPlugins", "devPlugins", "runtime" })
            res.Add((Path.Combine(xl, sub), "That's inside Dalamud's own folders. Pick a folder of your own."));
        try { if (Path.GetDirectoryName(Plugin.PI.AssemblyLocation.FullName) is { } own) res.Add((own, "That's Tailor's own install folder: it's replaced on every update. Pick a folder of your own.")); }
        catch { }
        return res;
    }

    void PickBackupFolder(string? picked)
    {
        _bkNote = _bkErr = "";
        _bkPickDefault = picked == null;
        _bkPick = picked ?? "";
        string target = picked == null ? _p.DefaultBackupRoot : BackupStore.RootFor(picked);
        _bkPickProblem = picked == null ? "" : BackupStore.FolderProblem(picked, ForbiddenBackupFolders()) ?? "";
        if (_bkPickProblem.Length == 0 && string.Equals(Path.GetFullPath(target).TrimEnd('\\'), Path.GetFullPath(_p.Backups.Root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            _bkPickProblem = "Your backups are already there.";
    }

    /// <summary>Moves every backup to the picked folder (copied, checked, then the old copies removed) and uses it.</summary>
    void MoveBackups()
    {
        if (_bkMoving) return;
        bool toDefault = _bkPickDefault;
        string picked = _bkPick;
        string from = _p.Backups.Root, to = toDefault ? _p.DefaultBackupRoot : BackupStore.RootFor(picked);
        _bkMoving = true; _p.Backups.Moving = true; _bkNote = _bkErr = "";
        Task.Run(() =>
        {
            BackupStore.MoveResult? res = null; string err = "";
            try
            {
                if (!BackupStore.CanWrite(to, out var why)) err = $"Tailor can't write in {to}: {why}";
                else res = BackupStore.MoveAll(from, to);
            }
            catch (Exception e) { err = e.Message; }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                _p.Backups.Moving = false; _bkMoving = false; _bkPick = "";
                if (res != null && res.Failed.Count == 0)
                {
                    _p.Backups.Use(to);
                    _p.Config.BackupFolder = toDefault ? "" : picked;
                    _p.SaveConfig();
                    _bkNote = $"Backups now go to {to}." + (res.Copied + res.AlreadyThere > 0 ? $" Moved {res.Copied + res.AlreadyThere} file{(res.Copied + res.AlreadyThere == 1 ? "" : "s")}, each checked." : "");
                }
                else
                {
                    if (res != null) err = $"{res.Failed.Count} file{(res.Failed.Count == 1 ? "" : "s")} couldn't be copied: {string.Join("; ", res.Failed.Take(3))}{(res.Failed.Count > 3 ? "..." : "")}.";
                    _bkErr = err + $" Nothing was removed: your backups stay in {from} and keep going there." +
                             (res != null && res.Copied > 0 ? $" The {res.Copied} copies already made in {to} can be deleted." : "");
                }
                LoadBackups();
            });
        });
    }

    void DrawBackupFolder()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Backup folder: " + _p.Backups.Root);
        if (_bkUse.Length > 0) ImGui.TextDisabled(_bkUse);
        if (_bkRootMissing) Theme.Wrapped("This folder isn't there (an unplugged drive?). Nothing can be saved or shrunk until it's back, or you pick another folder.", Theme.Rose);
        if (_bkMoving) { Theme.Wrapped("Moving your backups... Saving waits until it's done.", Theme.Peach); return; }
        if (Theme.SoftButton(Ico.Folder, "Choose a folder##bk"))
            _dialog.OpenFolderDialog("Pick a folder for Tailor's backups", (ok, path) => { if (ok) PickBackupFolder(path); },
                                     Path.GetPathRoot(_p.Backups.Root) ?? "", false);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Tailor keeps its backups in a \"{BackupStore.FolderName}\" folder inside the one you pick.\nA drive with lots of room is best: texture backups add up.");
        if (_p.Config.BackupFolder.Length > 0)
        {
            ImGui.SameLine();
            if (Theme.SoftButton(Ico.Undo, "Back to the usual folder##bk")) PickBackupFolder(null);
        }
        if (_bkPick.Length > 0 || _bkPickDefault)
        {
            string to = _bkPickDefault ? _p.DefaultBackupRoot : BackupStore.RootFor(_bkPick);
            if (_bkPickProblem.Length > 0)
            {
                Theme.Wrapped(_bkPickProblem, Theme.Rose);
                if (Theme.SoftButton(Ico.Close, "OK##bkpick")) { _bkPick = ""; _bkPickDefault = false; _bkPickProblem = ""; }
            }
            else
            {
                Theme.Wrapped($"Move your backups to {to}? Tailor copies each one, checks the copy matches, and only then removes the old one. " +
                              "If anything goes wrong, nothing is removed and they stay where they are.", Theme.Peach);
                if (Theme.SoftButton(Ico.Check, "Yes, move them##bkpick")) { MoveBackups(); _bkPickDefault = false; }
                ImGui.SameLine();
                if (Theme.SoftButton(Ico.Close, "Not now##bkpick")) { _bkPick = ""; _bkPickDefault = false; }
            }
        }
        if (_bkNote.Length > 0) Theme.Wrapped(_bkNote, Theme.Mint);
        if (_bkErr.Length > 0) Theme.Wrapped(_bkErr, Theme.Rose);
    }

    // 0.2.25: Fix older pieces
    OlderPieces? _older;
    System.Threading.Tasks.Task? _olderTask;
    System.Threading.CancellationTokenSource? _olderCts;
    volatile int _olderLooked;
    bool _olderFixing;
    string _olderNote = "";

    void DrawOlderPieces()
    {
        if (!ImGui.TreeNodeEx("Fix older pieces##older")) return;
        Theme.Wrapped("Pieces saved by older versions of Tailor can need a repair: bone names Penumbra can't read past (an item swap or " +
                      "Advanced Editing then loses YAS), or a half-done 8-bone change (skin spikes). Each one is repaired the way one Save " +
                      "would, shape and weights the same, and backed up first. Other makers' files are only touched for the first two.", Theme.Muted);
        bool busy = _olderTask is { IsCompleted: false };
        if (busy)
        {
            ImGui.TextDisabled(_olderFixing ? $"Repairing... {_older?.Done ?? 0} of {_older?.Pieces.Count ?? 0}" : $"Looking... {_olderLooked:N0} models");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop##olderstop")) _olderCts?.Cancel();
        }
        else
        {
            if (Theme.SoftButton(Ico.Search, _older == null ? "Look for them##olderlook" : "Look again##olderlook"))
            {
                string root = _p.Penumbra.ModDirectory();
                var store = _p.Backups;
                _olderCts = new(); var ct = _olderCts.Token;
                _olderFixing = false; _olderNote = ""; _olderLooked = 0;
                _olderTask = System.Threading.Tasks.Task.Run(() =>
                {
                    try { _older = OlderPieces.Scan(root, store, ct, n => _olderLooked = n); }
                    catch (OperationCanceledException) { _olderNote = "Stopped."; }
                    catch (Exception e) { _olderNote = "Couldn't look: " + e.Message; Plugin.Log.Warning(e, "Tailor: older pieces look failed"); }
                });
            }
            if (_older is { } o && !_olderFixing)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"{o.Looked:N0} models looked at" + (o.Unreadable > 0 ? $", {o.Unreadable} unreadable (left alone)" : ""));
                if (o.Pieces.Count == 0) Theme.IconText(Ico.Check, "Nothing needs fixing.", Theme.Mint, Theme.Cream);
                else
                {
                    Theme.Wrapped($"{o.Pieces.Count} pieces need it:", Theme.Peach);
                    foreach (var g in o.Pieces.GroupBy(x => x.ModDir).Take(30))
                        ImGui.TextDisabled($"  {g.Key}: {g.Count()} ({string.Join("; ", g.Select(x => x.Why).Distinct())})");
                    if (o.Pieces.Select(x => x.ModDir).Distinct().Count() > 30) ImGui.TextDisabled("  ...");
                    if (Theme.SoftButton(Ico.Needle, $"Fix all {o.Pieces.Count}##olderfix"))
                    {
                        string root = _p.Penumbra.ModDirectory();
                        var store = _p.Backups;
                        _olderCts = new(); var ct = _olderCts.Token;
                        _olderFixing = true;
                        _olderTask = System.Threading.Tasks.Task.Run(() =>
                        {
                            o.FixAll(root, store, ct);
                            _olderNote = $"Repaired {o.Done - o.Failed.Count} of {o.Pieces.Count}, each backed up (Backups > Everything)." +
                                         (o.Failed.Count > 0 ? $" {o.Failed.Count} left as they were: " + string.Join("; ", o.Failed.Take(5)) : "") +
                                         " Penumbra picks them up when you redraw (or switch the mods off and on).";
                            _older = null; _olderFixing = false;
                        });
                    }
                }
            }
        }
        if (_olderNote.Length > 0) Theme.Wrapped(_olderNote, Theme.Muted);
        ImGui.TreePop();
    }

    void DrawBackups()
    {
        if ((DateTime.Now - _bkLastDraw).TotalSeconds > 1) LoadBackups();      // the tab was just opened
        _bkLastDraw = DateTime.Now;
        Theme.Section(Ico.Clock, "Backups");
        Theme.Wrapped("Every save and every Size tab fix keeps the file as it was before. Restore puts it back (and backs up the file it replaces, " +
                      "so you can change your mind again).", Theme.Muted);
        DrawBackupFolder();
        ImGui.Spacing();
        DrawOlderPieces();
        ImGui.Spacing();

        var item = _p.Session.Item;
        if (_bkView < 0) _bkView = item != null ? 0 : 1;
        int view = item == null && _bkView == 0 ? 1 : _bkView;
        var labels = item != null ? new[] { "This piece", "What I'm wearing", "Size tab textures", "Everything" }
                                  : new[] { "What I'm wearing", "Size tab textures", "Everything" };
        var tips = item != null ? new[] { "Backups of the piece you have open.", "Every backup from the mods you have on: models, textures, groups of files.", "Every texture the Size tab has made smaller, worn or not.", "Every backup Tailor has." }
                                : new[] { "Every backup from the mods you have on: models, textures, groups of files.", "Every texture the Size tab has made smaller, worn or not.", "Every backup Tailor has." };
        int idx = item != null ? view : view - 1;
        if (Theme.Segmented("bkview", labels, ref idx, tips)) _bkView = item != null ? idx : idx + 1;
        view = item != null ? _bkView : Math.Max(1, _bkView);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(200 * S);
        ImGui.InputTextWithHint("##bksearch", "Search mods and files", ref _bkSearch, 100);
        ImGui.SameLine();
        if (Theme.IconOnly("bkrefresh", Ico.Refresh)) LoadBackups();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Look again");

        int keep = _p.Config.KeepBackups;
        ImGui.SetNextItemWidth(120 * S);
        if (ImGui.InputInt("Backups kept per file", ref keep)) { _p.Config.KeepBackups = Math.Clamp(keep, 1, 200); _p.Backups.KeepPerFile = _p.Config.KeepBackups; _p.SaveConfig(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("The newest ones are kept, and always the very first one too (the file as it first was).");

        string q = _bkSearch.Trim();
        bool Match(BackupEntry e) => q.Length == 0 || e.ModName.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Mod.Contains(q, StringComparison.OrdinalIgnoreCase)
                                     || e.File.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Files.Any(f => f.Contains(q, StringComparison.OrdinalIgnoreCase));
        static string N(string p) => p.Replace('\\', '/');
        var list = _bkAll.Where(e => view switch
        {
            0 => item != null && string.Equals(e.Mod, item.ModDir, StringComparison.OrdinalIgnoreCase)
                 && (e.IsSet ? e.Files.Any(f => string.Equals(N(f), N(item.RelPath), StringComparison.OrdinalIgnoreCase)) : string.Equals(N(e.File), N(item.RelPath), StringComparison.OrdinalIgnoreCase)),
            1 => WornBackup(e),
            2 => IsSizeTab(e),
            _ => true,
        }).Where(Match).ToList();
        if (list.Count == 0)
        {
            ImGui.Spacing();
            Theme.Wrapped(_bkLoading ? "Looking..." : q.Length > 0 ? "No backups match that." : view == 2 ? "The Size tab hasn't made any texture smaller yet."
                          : "No backups here yet - one is made every time you save.", Theme.Bright);
            return;
        }
        const int MaxRows = 300;
        bool openRestore = false;
        if (ImGui.BeginTable("##bk", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV, new Vector2(0, 0)))
        {
            ImGui.TableSetupColumn("Saved", ImGuiTableColumnFlags.WidthFixed, 120 * S);
            ImGui.TableSetupColumn("Mod / file");
            ImGui.TableSetupColumn("Kind", ImGuiTableColumnFlags.WidthFixed, 80 * S);
            ImGui.TableSetupColumn("What changed after", ImGuiTableColumnFlags.WidthFixed, 200 * S);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 96 * S);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var e in list.Take(MaxRows))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.Text(e.Saved.ToString("g"));
                ImGui.TableNextColumn(); ImGui.Text(e.ModName);
                if (e.IsSet) ImGui.TextDisabled($"{e.Files.Count} files: " + string.Join(", ", e.Files.Take(3).Select(Path.GetFileName)) + (e.Files.Count > 3 ? ", ..." : ""));
                else ImGui.TextDisabled(e.File);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(KindOf(e));
                ImGui.TableNextColumn(); ImGui.TextWrapped(e.Note);
                ImGui.TableNextColumn();
                if (Theme.SoftButton(Ico.Undo, $"Restore##{e.Folder}")) { _confirmRestore = e; openRestore = true; }
            }
            if (list.Count > MaxRows)
            {
                ImGui.TableNextRow(); ImGui.TableNextColumn(); ImGui.TableNextColumn();
                ImGui.TextDisabled($"... and {list.Count - MaxRows} older ones: search to find them.");
            }
            ImGui.EndTable();
        }
        if (openRestore) ImGui.OpenPopup("Restore?");
        {
            bool open = true;
            if (_confirmRestore != null && ImGui.BeginPopupModal("Restore?", ref open, ImGuiWindowFlags.AlwaysAutoResize))
            {
                var e = _confirmRestore;
                ImGui.Text(e.IsSet ? $"Put back {e.Files.Count} files in {e.ModName}" : $"Put back {e.File} in {e.ModName}");
                ImGui.Text($"as it was before {e.Saved:g}?");
                ImGui.TextDisabled("The file as it is now is backed up first.");
                if (ImGui.Button("Restore"))
                {
                    try
                    {
                        var root = Path.Combine(_p.Penumbra.ModDirectory(), e.Mod);
                        _p.Backups.Restore(e, root);
                        _p.Penumbra.StopPreview();
                        _p.Penumbra.ReloadMod(e.Mod);
                        _p.Penumbra.RedrawPlayer();
                        var restored = e.IsSet ? e.Files : new List<string> { e.File };
                        // sets are toggle renames: same shape, so an open piece keeps its edits
                        AfterModFilesChanged(e.Mod, restored, sameShape: e.IsSet);
                        _p.Session.Status = e.IsSet ? $"Restored {e.Files.Count} files in {e.ModName}." : $"Restored {e.File}.";
                        LoadBackups();
                    }
                    catch (Exception ex) { _p.Session.Error = "Restore failed: " + ex.Message; }
                    _confirmRestore = null;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) { _confirmRestore = null; ImGui.CloseCurrentPopup(); }
                ImGui.EndPopup();
            }
        }
    }
}

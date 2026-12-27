// Tailor - the piece being edited: its original file, the edits, the live
// preview (a Penumbra temporary mod) and saving.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Tailor.Core;

namespace Tailor;

public sealed partial class Session : IDisposable
{
    readonly Plugin _p;
    public WornModel? Item;
    public byte[] Original = Array.Empty<byte>();     // the file as opened (edits start from this)
    public string DiskSha = "";                       // what the file on disk is now
    public MdlFile? Model;                            // parsed original, for the piece list
    /// <summary>0.1.28: the opened file has the half-done 8-bone change an older build left (weights 4, bone numbers 8 to a
    /// point - it misses weights some exporters store another way, and the game misreads the result).</summary>
    /// <summary>0.2.2: or its bone names were added by 0.2.1 or older in a way Penumbra can't read past (an item swap or
    /// Advanced Editing then saves those bones with no name).</summary>
    public bool NeedsRepair => Model != null && !_repairSaved && (Model.AnyMixedWeights || Model.AnyEightUnmarked || !Model.NamesReadableByPenumbra);
    bool _repairSaved;                                // this session's save already put it right on disk
    public string RepairHint => Model != null && Model.AnyMixedWeights
        ? "This piece was saved by an older Tailor that left its 8-bone change half done (it can crease in game). Save into mod to fix it."
        : Model != null && Model.AnyEightUnmarked
        ? "This piece holds 8 bones to a point but isn't marked that way (Tailor 0.2.12 and older left that out). It can show as bits of skin through your clothes, or long thin shadows. Save into mod to fix it."
        : "This piece was saved by an older Tailor whose bone names a Penumbra item swap or Advanced Editing would lose. Save into mod to fix it before you swap it.";
    public string RepairNote => Model != null && (Model.AnyMixedWeights || Model.AnyEightUnmarked)
        ? "(Nothing else changed - this save just finishes the 8-bone change an older Tailor left half done.)"
        : "(Nothing else changed - this save just tidies the bone names so an item swap keeps them.)";
    public EditSettings Edit = new();
    /// <summary>0.2.90: Undo and Redo for moving, turning and sizing (both gizmos and the sliders).</summary>
    public readonly MoveHistory Moves = new();
    public void UndoMove() { if (Moves.Undo(Edit)) { _together = null; Changed(); PreviewNow(); } }
    public void RedoMove() { if (Moves.Redo(Edit)) { _together = null; Changed(); PreviewNow(); } }
    MoveTogether? _together; MdlFile? _pivotsOf; Dictionary<int, System.Numerics.Vector3> _pivots = new(); System.Numerics.Vector3 _wholePivot;
    /// <summary>The middles the parts and the whole piece turn and size round (the open model's).</summary>
    public (Dictionary<int, System.Numerics.Vector3> parts, System.Numerics.Vector3 whole) Pivots()
    {
        if (Model != null && !ReferenceEquals(_pivotsOf, Model)) { (_pivots, _wholePivot) = GearEditor.Pivots(Model); _pivotsOf = Model; _together = null; }
        return (_pivots, _wholePivot);
    }
    /// <summary>The ticked parts as one (null: fewer than two).</summary>
    public MoveTogether? Together(IReadOnlyCollection<int> parts)
    {
        if (parts.Count < 2 || Model == null) return null;
        var (pv, whole) = Pivots();
        return _together != null && _together.Fits(Edit, parts) ? _together : _together = new MoveTogether(Edit, parts, pv, whole);
    }
    public EditResult? Last;
    EditResult? _asOpened;
    /// <summary>0.2.20: the piece as it is now, for the body view: the edited one, or before any change the one in the file (the
    /// view showed only your body until something was changed, and no brushes).</summary>
    public EditResult? Shown => Last ?? _asOpened;
    public string Status = "";
    public string Error = "";
    public bool ShowingOriginal;
    public DateTime? SavedAt;                         // saved into the mod since it was opened
    /// <summary>0.2.2: when the last edit was made (for "not saved yet" when you change clothes).</summary>
    public DateTime? EditedAt;
    /// <summary>0.2.2: edits that aren't in the mod yet.</summary>
    public bool Unsaved => Item != null && (Changes || Was != null) && !AsSaved && (SavedAt == null || (EditedAt ?? DateTime.MinValue) > SavedAt);
    /// <summary>0.4.2: something of the piece is another than in its file: an edit, a section or a piercing on or off, a switch.</summary>
    public bool Changes => PieceChanges.Any(Edit, _openedSwitches, _merged.Count, MashOff.Count, JewelsOff.Count, MashCuts.Count, Ear.On);
    SortedDictionary<int, string> _openedSwitches = new();
    public DateTime OpenedAt;
    public bool Busy => _task != null && !_task.IsCompleted;
    /// <summary>Your other body pieces (as they are in their mods), for matching weights where they meet this one.</summary>
    public SeamGuide? Seams;
    /// <summary>0.1.15: the skin of the other body piece you're wearing (your top, for a legs piece; your legs piece, for a
    /// top), as it is in its mod - Tight parts and "follow the upper / lower body" copy its weights.</summary>
    public BodySurface? OtherSkin;
    public string OtherSkinLabel = "";
    /// <summary>0.1.17, hair: your character's hair bones (read from the game when a hair opens), what was found, and what each
    /// part of the hair rides as it was opened.</summary>
    public HairRig? Rig;
    public string RigNote = "";
    public bool RigBusy;
    public List<HairPartCheck>? HairCheckAsOpened;
    public bool IsHair => Item?.SlotName == "Hair";
    /// <summary>0.1.18, new hair bones: ticked on the Hair / Hats tab, laid down the hair's locks, and built into a skeleton + physics file for the
    /// hairstyle (with the EST edit that loads them). Saved into the mod with the hair.</summary>
    public bool BonesOn;
    public HairBoneSettings Bones = new();
    /// <summary>0.2.21: the hair's mod before Tailor's bones, once it has been given some: edits start from it, and Save replaces
    /// the bones. AsSaved: the settings are the ones it was saved with.</summary>
    public HairWas? Was;
    public bool AsSaved;
    string? _savedState;
    /// <summary>Bones from 0.2.20 or older, which kept no settings (used once Add hair bones is ticked).</summary>
    public HairMemory? OldBones;
    public DateTime? BonesFrom;
    HairSource? _keepSource;
    int _wasSkel = -1;                                // the skeleton the hair loaded before Tailor's bones (0: none; -1: not known)
    public const string FindingNote = "Finding the game hairstyle whose bones fit this hair best...";
    public HairBonePlan? BonePlan;
    public HairBoneFiles? BoneFiles;
    public string BoneNote = "";
    public bool BoneBusy;
    /// <summary>0.1.19, the locks placed by hand (Myself), kept per hair in the settings; the one picked (-1: none); and "the next click on the hair adds a lock".</summary>
    public List<HairLock> Locks = new();
    public int LockSel = -1;
    public bool Placing;
    public bool AutoBusy;
    readonly List<List<HairLock>> _lockUndo = new();
    HairBoneTemplates? _boneTpl;
    string _boneTplFor = "", _boneWant = "";
    HairRig? _workRig, _workRigBase;
    HairBonePlan? _workRigFor;
    /// <summary>0.1.25, a game hairstyle's skeleton: its bones on your head (for the skeleton BoneFiles names), and your race's
    /// game hair skeletons to pick from (number, the hairstyles that load it, how many bones it moves).</summary>
    List<GameHairBone>? _gameBones;
    object? _workRigGame;
    public List<(int skel, List<int> sets, int moving)>? GameSkels;
    public bool GameSkelsBusy;
    string _gameSkelsRace = "";
    /// <summary>0.1.28: how well each of those skeletons suits the open hair (GameHairSkeleton.Fit) - worked out once per hair,
    /// in the background, from the game's own files - and whether the one picked is "the best match" (until another is picked).</summary>
    public Dictionary<int, HairFit>? GameFits;
    public bool GameFitsBusy;
    public bool GameSkelAuto = true;
    /// <summary>0.2.25: a look at the open hair (its length, bones and how much sways where), worked out in the background.</summary>
    public HairAdvice? Advice;
    MdlFile? _adviceFor;
    bool _adviceBusy;
    public void LookAtHair()
    {
        var m = Model; var rig = Rig;
        if (!IsHair || m == null || rig is not { KaoKnown: true } || _adviceBusy || ReferenceEquals(_adviceFor, m)) return;
        _adviceBusy = true; _adviceFor = m; Advice = null;
        int loaded = OwnHairSkel;
        Task.Run(() =>
        {
            HairAdvice? a = null;
            try { a = HairAdvice.Look(m, rig, loaded); }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't look at the hair"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                _adviceBusy = false;
                if (!ReferenceEquals(Model, m)) return;
                Advice = a;
                // the suggestions show how well the game's skeletons fit (scored in the background)
                if (GameSkels == null) LoadGameSkels(); else LoadGameFits();
            });
        });
    }

    /// <summary>0.2.25: a suggestion picked (pick-a-skeleton): what it is.</summary>
    public enum Pick { AsIs, HeldFront, Held, HeldChest, Game, Auto }
    public void UsePick(Pick k, int skel = 0)
    {
        if (k == Pick.AsIs) { if (BonesOn) StopBones(); Changed(); return; }
        if (!BonesOn) { BonesOn = true; Placing = false; KeepHairWeights = false; _keepSource = null; }
        switch (k)
        {
            case Pick.HeldFront: UseHeld(false); Edit.Hair.HeldFrontOnly = true; Edit.Hair.HeldChest = false; break;
            case Pick.Held: UseHeld(false); Edit.Hair.HeldFrontOnly = false; Edit.Hair.HeldChest = false; break;
            case Pick.HeldChest: UseHeld(false); Edit.Hair.HeldFrontOnly = false; Edit.Hair.HeldChest = true; break;
            case Pick.Game:
                UseGameBest();
                if (skel > 0) { Bones.GameSkel = skel; GameSkelAuto = false; }
                if (Advice is { Long: false }) Edit.Hair.UseShort(); else Edit.Hair.UseLong();
                LoadGameFits();
                break;
            case Pick.Auto: Bones.Game = false; Bones.Held = false; Bones.Manual = false; GameSkelAuto = false; Edit.Hair.Bands = false; break;
        }
        Changed();
        UpdateBones();
    }
    HairRig? _gameFitsRig;
    /// <summary>The scores are in, for the hair bones as they were last read.</summary>
    public bool GameFitsReady => GameFits != null && Rig != null && ReferenceEquals(_gameFitsRig, Rig);
    /// <summary>The rig the hair's weights are made on: yours, with the new bones when they're on.</summary>
    public HairRig? WorkRig { get { var r = BoneRig; if (r != null) r.Brought = _mashNames; return r; } }
    HairRig? BoneRig
    {
        get
        {
            if (BonesOn && Bones.OnGame && Rig != null && BoneFiles is { GameSkel: > 0 } gf && _gameBones != null && (gf.Short ? Bones.Held : gf.GameSkel == Bones.GameSkel))
            {
                if (!ReferenceEquals(_workRigGame, _gameBones) || !ReferenceEquals(_workRigBase, Rig)) { _workRig = Rig.WithGame(_gameBones, gf.GameSkel, gf.Short); _workRigGame = _gameBones; _workRigFor = null; _workRigBase = Rig; }
                return _workRig;
            }
            var plan = BonesOn ? BonePlan : null;
            if (plan == null || plan.Chains.Count == 0 || Rig == null || BoneFiles == null || BoneFiles.PhybOnly || BoneFiles.GameSkel > 0) return Rig;
            if (!ReferenceEquals(_workRigFor, plan) || !ReferenceEquals(_workRigBase, Rig)) { _workRig = Rig.With(plan); _workRigFor = plan; _workRigGame = null; _workRigBase = Rig; }
            return _workRig;
        }
    }
    /// <summary>0.2.15: the bones' files the last result needs (held hair: by what it rides).</summary>
    public HairBoneFiles? LastBones;
    /// <summary>The new bones' files, when they're on and ready (what the preview and Save add).</summary>
    public HairBoneFiles? ActiveBones => BoneFiles == null || Rig == null ? null
        : BoneFiles.PhybOnly ? (!BonesOn && Bones.Tuned ? BoneFiles : null)
        : BonesOn && (BoneFiles.GameSkel > 0 ? Bones.OnGame && _gameBones != null : BonePlan != null) ? BoneFiles : null;

    /// <summary>0.1.25: your race's game hair skeletons (with bones their physics moves), read once in the background.</summary>
    public void LoadGameSkels()
    {
        var race = Rig?.Race ?? "";
        if (race.Length == 0 || GameSkelsBusy || (GameSkels != null && _gameSkelsRace == race)) return;
        GameSkelsBusy = true;
        Task.Run(() =>
        {
            List<(int, List<int>, int)>? list = null;
            try { list = GameHairSkeleton.List(Plugin.Data.GetFile(Est.HairPath)?.Data, race, gp => { try { return Plugin.Data.GetFile(gp)?.Data; } catch { return null; } }); }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't list the game's hair skeletons"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                GameSkels = list ?? new(); _gameSkelsRace = race; GameSkelsBusy = false;
                if ((BonesOn && Bones.Game && GameSkelAuto) || Advice != null) LoadGameFits();
            });
        });
    }

    /// <summary>0.1.28: scores every game hair skeleton of your race against the open hair's shape (once per hair, in the
    /// background): its locks laid on your head, how much of the hair they reach and how many of its bones have hair by them.</summary>
    public void LoadGameFits()
    {
        var item = Item; var rig = Rig; var model = Model; var list = GameSkels;
        if (item == null || rig == null || model == null || list == null || !IsHair || !rig.KaoKnown || GameFitsBusy) return;
        if (GameFits != null && ReferenceEquals(_gameFitsRig, rig)) return;
        GameFitsBusy = true;
        var kao = rig.KaoRest;
        var heads = rig.Bones.Values.ToDictionary(b => b.Name, b => b.Head, StringComparer.Ordinal);
        string race = rig.Race;
        Task.Run(() =>
        {
            var fits = new Dictionary<int, HairFit>();
            try
            {
                var pts = Hair.RigPoints(model, rig);
                foreach (var g in list)
                {
                    try
                    {
                        var sk = ReadGameFile("", Est.SkeletonPath(race, g.skel));
                        var ph = ReadGameFile("", Est.PhysicsPath(race, g.skel));
                        if (sk == null || ph == null) continue;
                        var lines = GameHairSkeleton.Lines(GameHairSkeleton.Read(sk, kao, null), PhybDoc.Read(ph), heads);
                        fits[g.skel] = GameHairSkeleton.Fit(pts, lines, kao.Translation);
                    }
                    catch { }
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't match the game's hair skeletons to the hair"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                GameFitsBusy = false;
                if (Item != item) return;
                GameFits = fits; _gameFitsRig = rig;
                if (BonesOn && Bones.Game && GameSkelAuto) { _boneWant = ""; UpdateBones(); }
            });
        });
    }

    /// <summary>0.1.28: the game hair skeletons, best fit for the open hair first (by score to two places, then more moving
    /// bones); before the scores are in: most moving bones first, as before.</summary>
    public List<(int skel, List<int> sets, int moving)> RankedGameSkels()
    {
        var list = GameSkels ?? new();
        var fits = GameFits;
        if (fits == null || fits.Count == 0) return list.OrderByDescending(g => g.moving).ThenBy(g => g.skel).ToList();
        // the skeleton the hair loads already wins a near tie: nothing needs changing for it
        int own = OwnHairSkel;
        float Score((int skel, List<int> sets, int moving) g) => fits.TryGetValue(g.skel, out var f) ? MathF.Round(f.Score + (g.skel == own ? 0.05f : 0f), 2) : -1f;
        return list.OrderByDescending(Score).ThenByDescending(g => g.moving).ThenBy(g => g.skel).ToList();
    }

    /// <summary>The hairstyle the bones in Rig are from: the one put on with "Wear hairstyle" once they were read again, else the one you opened the piece with.</summary>
    int WornHairSet => _wearRead > 0 ? _wearRead : Est.HairSetOf(_wearing.Where(w => w.SlotName == "Hair").SelectMany(w => w.GamePaths));
    int _wearRead = -1;
    /// <summary>0.2.87: another hairstyle was just put on (or taken off): its bones are read once your character is drawn with it. With new bones on there's nothing to read: they're the ones showing.</summary>
    void ReadWornSoon()
    {
        _wearRead = -1;
        var item = Item;
        if (item == null || BonesOn) return;
        RigBusy = true;
        _p.Framework.RunOnTick(() => { if (Item != item) return; if (BonesOn) RigBusy = false; else ReadRig(); }, TimeSpan.FromMilliseconds(1500));
    }

    /// <summary>The hair skeleton the open hair loads now (the one you're wearing, when that's the open hair); -1: none / not known.</summary>
    public int OwnHairSkel
    {
        get
        {
            if (Item == null || Rig is not { HairSkel: > 0 } rig) return -1;
            int set = Est.HairSetOf(Item.GamePaths);
            return set > 0 && WornHairSet == set ? rig.HairSkel : -1;
        }
    }

    /// <summary>The skeleton that fits the open hair best (0: none listed).</summary>
    public int BestGameSkel() => RankedGameSkels() is { Count: > 0 } r ? r[0].skel : 0;

    /// <summary>0.1.28: "Add hair bones" ticked - it starts the way most likely to look right: the locks placed for this hair
    /// before, if any; else a game hairstyle's skeleton and physics as they are (the best match for this hair), weights by height.</summary>
    public void StartBones()
    {
        BonesOn = true; Placing = false; KeepHairWeights = false; _keepSource = null;
        if (OldBones is { } old && UseOldBones(true))
        {
            // the same kind of bones as it has, from the hair without them
            if (old.Held) UseHeld(false);
            else if (old.GameSkel > 0) { UseGameBest(); Bones.GameSkel = old.GameSkel; GameSkelAuto = false; }
            else if (old.OwnBones) { Bones.Game = false; Bones.Held = false; Bones.Manual = Locks.Count > 0; }
            else UseGameBest();
            ReadRig();
            return;
        }
        if (Locks.Count > 0) { Bones.Manual = true; Bones.Game = false; Bones.Held = false; }
        else if (Model != null && Rig != null && HeldHair.Suits(Hair.RigPoints(Model, Rig), Rig)) UseHeld();
        else
        {
            UseGameBest();
            // 0.2.23: hair that doesn't hang down starts from the short hair settings
            if (Model != null && Rig != null && Rig.KaoKnown) Edit.Hair.UseShort();
        }
        UpdateBones();
    }

    /// <summary>0.2.15: the hair on the game's side hair skeleton, its long front hair held (HeldHair), the rest as made. Call
    /// UpdateBones after.</summary>
    public void UseHeld(bool pickFront = true)
    {
        Bones.Game = true; Bones.Held = true; Bones.Manual = false; Placing = false; GameSkelAuto = false;
        Bones.GameSkel = HeldHair.Skel;
        Bones.ShortSkel = 0;
        KeepHairWeights = false;
        _boneWant = "";
        // 0.2.23: hair whose back already rides bones of its own (they're loaded with it): only its front is held, the back stays
        // exactly as made (the front swings like a held twintail, the back as it was)
        if (pickFront && Model != null && Rig is { KaoKnown: true } rig)
            Edit.Hair.HeldFrontOnly = HeldHair.BackRidesOwn(Model, rig.KaoRest.Translation);
    }

    /// <summary>The hair on the game hairstyle that fits it best (again), weights by height. Call UpdateBones after.</summary>
    public void UseGameBest()
    {
        Bones.Game = true; Bones.Held = false; Bones.Manual = false; Placing = false; GameSkelAuto = true; Edit.Hair.Bands = true;
        KeepHairWeights = false;
        _boneWant = "";
    }

    /// <summary>0.1.28: the weights stay the hair's own when it goes on a game skeleton (a hair that already rides that
    /// hairstyle's bones: a port or a mashup) - not made fresh.</summary>
    public bool KeepHairWeights;

    /// <summary>0.1.28: a hair whose weights already ride game hairstyle skel's bones: that skeleton is loaded with it (the EST
    /// edit alone) and its weights are kept - moveOthers: weights on any other hairstyle's bones go onto the nearest of its bones.</summary>
    public void UseGameSkelKeeping(int skel, bool moveOthers)
    {
        if (skel <= 0) return;
        BonesOn = true; Placing = false;
        Bones.Game = true; Bones.Held = false; Bones.Manual = false; Bones.GameSkel = skel; GameSkelAuto = false;
        KeepHairWeights = true;
        Edit.Whole.Source = moveOthers ? HairSource.Moved : HairSource.Own;
        _boneWant = "";
        UpdateBones();
    }
    /// <summary>0.1.16, the refit: your body mod's shapes for this piece's slot (Neolithe's Chest XS - L, Almond / Hazelnut...,
    /// Default / Neobelly / Buff; Legs Small - Large), the one your body has on, and the ones the piece fits best (by its skin,
    /// else its cloth) - best first.</summary>
    public List<SizeOption> Sizes = new();
    public string SizesNote = "";
    /// <summary>0.2.77: the shapes are women's; the bodies installed for the other sex (to say so when one's looked up).</summary>
    public bool SizesWomens = true;
    public List<string> OtherSexBodies = new();
    List<BodyFinder.Pack> _sizesPacks = new();
    int _sizesRun;
    public int YourSize = -1;
    public List<(int idx, double score, string kind)> MadeFor = new();
    public int SizesDone;
    public bool SizesBusy;
    string _sizesRoot = "", _sizesModDir = "", _sizesGamePath = "";
    /// <summary>The piece carries enough skin of its own to stand in for the body it was made on.</summary>
    public bool OwnSkin;
    /// <summary>With "the body inside this piece": how much of the cloth has that skin near it (0-1).</summary>
    public float SelfCover = 1f;
    RefitField? _refit;
    string _refitWant = "";
    public bool RefitLoading => Edit.RefitOn && Refit == null;
    /// <summary>The refit for the shapes picked now (null while it loads, or when none).</summary>
    public RefitField? Refit => Edit.RefitOn && _refit != null && _refit.Key == RefitKey(Edit) ? _refit : null;
    static string RefitKey(EditSettings e) => e.RefitFrom + ">" + e.RefitTo;
    IReadOnlyList<WornModel> _wearing = Array.Empty<WornModel>();

    NearestCache _cache = new();
    /// <summary>0.2.95: what was worked out for the piece before goes. Work still running keeps the one it began with: emptied under it,
    /// a preview or a save could fail or take another piece's numbers.</summary>
    void FreshCache() { if (Busy) _cache = new(); else _cache.Clear(); }
    int _openRun;      // goes up each time a piece is opened (the same one opened again too), so late results can tell
    BodySurface? _cacheBody;
    Task? _task;
    CancellationTokenSource? _cts;
    DateTime _changedAt = DateTime.MaxValue;
    /// <summary>0.3.1: nothing changed that isn't shown yet.</summary>
    public bool Settled => _changedAt == DateTime.MaxValue && !Busy;
    int _previewN;
    // 0.2.82: new names every time Tailor loads: the game keeps a skeleton it has read under its name, and a reload counted from 1 again
    readonly string _previewRun = DateTime.UtcNow.Ticks.ToString("x");
    string _alongFor = ""; (Dictionary<string, string> files, int? est) _along = (new(), null);
    string _previewDir;

    public Session(Plugin p)
    {
        _p = p; EverySize = new AllSizesTool(p, this); OldOnes = new OldPiercingsTool(p, this);
        _previewDir = Path.Combine(p.ConfigDir, "preview");
        Projects = new ProjectStore(p.ConfigDir);
        Directory.CreateDirectory(_previewDir);
        foreach (var f in Directory.EnumerateFiles(_previewDir)) { try { File.Delete(f); } catch { } }
    }

    /// <summary>0.2.72: the file read, its model and its checksum, worked out off the game's frame before Open.</summary>
    public sealed record PreRead(string Path, byte[] Bytes, MdlFile Model, string Sha);

    public static PreRead Read(string path) { var b = File.ReadAllBytes(path); return new PreRead(path, b, MdlFile.Read(b), BackupStore.Sha(b)); }

    public void Open(WornModel item, IReadOnlyList<WornModel>? wearing = null, PreRead? pre = null)
    {
        Close();
        _openRun++;
        if (wearing != null) _wearing = wearing.ToList();
        Seams = null;
        OtherSkin = null; OtherSkinLabel = "";
        Rig = null; RigNote = ""; RigBusy = false; HairCheckAsOpened = null;
        Was = null; AsSaved = false; _savedState = null; OldBones = null; BonesFrom = null; _keepSource = null; _wasSkel = -1;
        BonesOn = false; BonePlan = null; BoneFiles = null; BoneNote = ""; BoneBusy = false; _boneTpl = null; _boneTplFor = ""; _boneWant = "";
        _gameBones = null;
        GameFits = null; _gameFitsRig = null; GameFitsBusy = false; GameSkelAuto = true; KeepHairWeights = false; WearNote = ""; _wearRead = -1;
        _src.Clear();
        Bones = _p.Config.HairBones?.Clone() ?? new HairBoneSettings();
        Bones.ResetTune();                    // how it moves is this hair's own: every hair starts as it is
        Locks = new(); LockSel = -1; Placing = false; AutoBusy = false; _lockUndo.Clear();
        if (_p.Config.HairLocks != null && _p.Config.HairLocks.TryGetValue(LockKey(item), out var saved))
            Locks = saved.Select(HairLock.FromSave).Where(l => l.Points.Count >= 2).ToList();
        Sizes = new(); SizesNote = ""; _sizesRun++; YourSize = -1; MadeFor = new(); SizesDone = 0; SizesBusy = false; OwnSkin = false; SelfCover = 1f;
        try
        {
            if (pre != null && pre.Path == item.FullPath) { Original = pre.Bytes; Model = pre.Model; DiskSha = pre.Sha; }
            else { Original = File.ReadAllBytes(item.FullPath); Model = MdlFile.Read(Original); DiskSha = BackupStore.Sha(Original); }
            // 0.4.0: a save keeps many pieces of jewellery in one part of the file: each has its own while it's worked on
            if (Jewels.Apart(Original) is var apart && !ReferenceEquals(apart, Original)) { Original = apart; Model = MdlFile.Read(apart); }
            SavedJewels = new(); JewelsOff.Clear(); PiercingSays = ""; JewelNote = ""; JewelFrom = null; JewelSpot = null; JewelClick = false;
            _repairSaved = false;
            Item = item;
            Edit = new EditSettings { Slot = item.SlotName };
            // 0.2.74: parts an earlier save gave an on/off switch keep it
            try
            {
                string tag = _tag = PartSwitches.TagOf(item.ModDir, item.RelPath, Model);
                bool jewels = Jewels.On(Model).Count > 0; var names = jewels || PartSwitches.Found(Model, tag).Count > 0 ? PartSwitches.Names(Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir)) : new();
                Edit.Switches = PartSwitches.Found(Model, tag, names);
                SavedJewels = Jewels.On(Model).Select(j => new SavedJewel(j.mark, j.parts[0], j.parts, names.GetValueOrDefault(j.mark, "Piercing")) { Tags = Jewels.TagsOf(Model, j.parts) }).ToList();
            }
            catch { }
            var c = _p.Config;
            Edit.Yas.FadeStart = c.FadeStartCm / 100f;
            Edit.Yas.FadeEnd = c.FadeEndCm / 100f;
            Edit.Yas.Allow8 = c.Allow8;
            // 0.1.15: every slider tops out at 100%
            Edit.Yas.Master = Math.Clamp(c.MasterJiggle, 0f, 1f);
            foreach (var (k, v) in c.Strength)
                if (Enum.TryParse<YasRegion>(k, out var r)) Edit.Yas.Strength[r] = Math.Clamp(v, 0f, 1f);
            _openedSwitches = new(Edit.Switches); _projVer = _projWritten = 0; _openedSha = DiskSha; ProjectNote = ""; _pendingProject = null;
            ProjectWaiting = Projects.For(item.ModDir, item.RelPath);
            if (ProjectWaiting != null && ProjectWaiting.Summary == "no changes") ProjectWaiting = null;
            Last = null; _asOpened = new EditResult { Bytes = Original }; Error = ""; Status = NeedsRepair ? RepairHint : $"Opened {item.Label}."; SavedAt = null; OpenedAt = DateTime.UtcNow;
            FreshCache();
            _p.BodyFor(item.Race);
            // no seam matching of any kind (0.1.14)
            LoadOtherSkin(item);
            LoadSizes(item);
            if (item.SlotName == "Hair") FindBones(item);
            if (item.SlotName == "Head") LoadHatHair(item);
        }
        catch (Exception e)
        {
            Item = null; Model = null;
            Error = "Can't open this model: " + e.Message;
        }
    }

    public void Close()
    {
        // (a project still being put back is on disk as it was: what's here isn't it yet)
        if (Item != null && _projVer != _projWritten && ProjectHold.Saves(ProjectWaiting != null, _pendingProject != null, false) == ProjectHold.Goes.Project) { try { WriteProject(Snapshot(), wait: true); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't keep the project"); } }
        ProjectWaiting = null; _pendingProject = null; _away.Clear(); _planned = null;
        _cts?.Cancel(); ForgetExtras();
        _p.Glamourer.PutBack();                  // 0.2.34: a hairstyle worn just to see this hair goes back
        _p.Penumbra.StopPreview();
        if (Item != null) _p.Penumbra.RedrawPlayer();
        Item = null; Model = null; Last = null; _asOpened = null; ShowingOriginal = false; EditedAt = null;
        TuckOn = false; Tucked = null; _tuckKey = ""; _tuckPreview.Clear(); TuckNote = ""; TuckBusy = false;
        MergeFrom = null; MergeFiles.Clear(); MergedLabels.Clear(); _mergePreview.Clear(); _beforeMerge = null; MergeNote = "";
        _merged.Clear(); _partsNow = new(); Piercing = null; OlderOnes = 0; _pierceKey = ""; PiercingNote = ""; MashOff.Clear(); JewelsOff.Clear(); SavedJewels = new(); JewelFrom = null; JewelClick = false; MashCuts.Clear(); _cutRedo.Clear(); _mashFrom = null; MashNote = ""; Selected.Clear(); SelectedPoints.Clear(); PickNext = -1;
    }

    // ------------------------------------------------------------------ 0.2.21: bones Tailor gave this hair before
    /// <summary>Looks (in the background) for what Tailor saved with this hair: opens with those bones and settings, from the
    /// hair as it was before them. Then reads your hair bones.</summary>
    void FindBones(WornModel item)
    {
        var disk = Original;
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        RigBusy = true; RigNote = "Looking for the bones Tailor gave this hair...";
        Task.Run(() =>
        {
            HairMemory? found = null; MdlFile? model = null;
            try
            {
                found = HairMemory.Find(_p.Backups, modRoot, item.ModDir, item.RelPath, disk);
                if (found?.Saved != null) model = MdlFile.Read(found.Was.Model!);
            }
            catch (Exception e) { found = null; Plugin.Log.Warning(e, "Tailor: couldn't read what was saved with this hair"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                RigBusy = false; RigNote = "";
                if (found?.Saved is { } s && model != null && !Edit.Any)
                {
                    StartFrom(found.Was, found.Was.Model!, model);
                    var yas = Edit.Yas;
                    Edit = s.Edit; Edit.Slot = item.SlotName;
                    if (!Edit.Yas.Enabled) Edit.Yas = yas;
                    Bones = s.Bones; BonesOn = s.On; KeepHairWeights = s.KeepWeights; GameSkelAuto = false;
                    if (Bones.Manual) Locks = s.Locks.Select(HairLock.FromSave).Where(l => l.Points.Count >= 2).ToList();
                    BonesFrom = found.When;
                    _keepSource = Edit.Whole.Source; Ear = s.Ear?.Clone() ?? new(); _earWaits = Ear.On;      // 0.3.0: covered again once your bones are read (it starts from the hair before them)
                    _repairSaved = true;
                    _savedState = State(); AsSaved = true;
                }
                else if (found is { Saved: null }) OldBones = found;
                ReadRig();
            });
        });
    }

    /// <summary>The edits start from these bytes (was: the mod they belong to; null: as it is on disk).</summary>
    void StartFrom(HairWas? was, byte[] bytes, MdlFile model)
    {
        Was = was; Original = bytes; Model = model;
        _src.Clear(); FreshCache(); _boneTpl = null; _boneTplFor = ""; _boneWant = ""; _wasSkel = -1;
        GameFits = null; _gameFitsRig = null; HairCheckAsOpened = null; Rig = null;
    }

    SavedHair Saveable(EditSettings e) => new()
    {
        On = BonesOn, KeepWeights = KeepHairWeights, Edit = e, Bones = Bones.Clone(), Locks = Bones.Manual ? Locks.Select(l => l.ToSave()).ToList() : new(), Ear = Ear.On ? Ear.Clone() : null,
    };
    string State() => Saveable(Edit).ToJson();

    /// <summary>Bones from an older Tailor: starts from the hair as it was before them (on), or as it is in the mod (off).</summary>
    bool UseOldBones(bool on)
    {
        if (OldBones is not { } old || Item is not { } item || on == (Was != null)) return false;
        try
        {
            var bytes = on && old.Was.Model != null ? old.Was.Model : File.ReadAllBytes(item.FullPath);
            if (!on && BackupStore.Sha(bytes) != DiskSha) return false;
            StartFrom(on ? old.Was : null, bytes, MdlFile.Read(bytes));
            return true;
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't go back to the hair before its bones"); return false; }
    }

    /// <summary>Add hair bones unticked: none (Save takes off the ones Tailor gave it before).</summary>
    public void StopBones()
    {
        BonesOn = false; Placing = false;
        // 0.2.23: taking Tailor's bones off takes their movement changes too, so the hair really goes back to what it had
        if (Was != null || BonesFrom != null) { Bones.ResetTune(); Bones.Chest = false; }
        if (UseOldBones(false)) { if (Edit.Whole.Source == HairSource.Held) Edit.Whole.Source = HairSource.Own; BonePlan = null; BoneFiles = null; ReadRig(); }
        else
        {
            if (Was != null && Edit.Whole.Source == HairSource.Fresh) Edit.Whole.Source = HairSource.Own;
            UpdateBones();
        }
    }

    /// <summary>Game thread: the file on disk a game path comes from - never Tailor's own preview copies, and with bones from
    /// before, the mod's files as they were without them. "": the game's own.</summary>
    string FileNow(string gamePath)
    {
        if (gamePath.Length == 0) return "";
        string f = _p.Penumbra.ResolvePlayer(gamePath);
        if (f.Length == 0 || Item == null) return f;
        try
        {
            string full = Path.GetFullPath(f), modRoot = Path.GetFullPath(Path.Combine(_p.Penumbra.ModDirectory(), Item.ModDir));
            bool preview = full.StartsWith(Path.GetFullPath(_previewDir), StringComparison.OrdinalIgnoreCase);
            bool inMod = full.StartsWith(modRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (!preview && (Was == null || !inMod)) return f;
            return (Was ?? HairWas.AsIs(modRoot)).FileFor(gamePath);
        }
        catch { return ""; }
    }

    /// <summary>Game thread: your hair bones from the game, then (in the background) the hair's physics - which of them move -
    /// and what each part of the hair rides.</summary>
    public void ReadRig() => ReadRig(0);
    void ReadRig(int tries)
    {
        var item = Item;
        if (item == null || item.SlotName != "Hair") return;
        var rig = HairRigReader.Read(out var note, out var skels, _p.Penumbra.GamePathsOfLoaded());
        // 0.2.85: your character is being drawn again (the piece open before this one was just put back): a moment later, up to 5 s
        if ((rig == null || !rig.KaoKnown || !rig.Bones.Keys.Any(HairRig.IsSway)) && tries < 20)
        {
            RigBusy = true; RigNote = "Waiting for your character to be drawn...";
            _p.Framework.RunOnTick(() => { if (Item == item) ReadRig(tries + 1); }, TimeSpan.FromMilliseconds(250));
            return;
        }
        if (rig == null) { Rig = null; RigNote = note; RigBusy = false; return; }
        // a hair made for another race sits in your race's shape (the same bend the body view uses)
        string charRace = _p.Donors.CharRace.Length > 0 ? _p.Donors.CharRace
            : Plugin.Objects.LocalPlayer is { } me ? Plugin.RaceCode(me.Customize, out _) : "";
        if (item.Race.Length > 0 && charRace.Length > 0 && item.Race != charRace) rig.ToRig = _p.Donors.Bender(item.Race, charRace);
        if (rig.Race.Length == 0) rig.Race = charRace;
        _wearRead = BonesOn ? -1 : _p.Glamourer.WearingFor;
        // with bones from before (or the preview's) on your character: the hair's own bones as they were without them
        int hairSet = Est.HairSetOf(item.GamePaths);
        bool worn = hairSet > 0 && Est.HairSetOf(_wearing.Where(w => w.SlotName == "Hair").SelectMany(w => w.GamePaths)) == hairSet;
        bool redo = worn && rig.Race.Length > 0 && rig.KaoKnown && (Was != null || (BonesOn && Rig != null));
        string wasSk = "", wasSkFile = "";
        if (redo)
        {
            if (Was == null) _wasSkel = Math.Max(0, Rig!.HairSkel);
            else if (Was.Options.HairEst(rig.Race, hairSet) is { } own) _wasSkel = Math.Max(0, own);
            else
            {
                _wasSkel = 0;
                try { if (Plugin.Data.GetFile(Est.HairPath)?.Data is { } est && Est.Read(est).TryGetValue((hairSet, int.Parse(rig.Race.Substring(1))), out int gs)) _wasSkel = gs; } catch { }
            }
            skels = new List<string>();
            if (_wasSkel > 0) { wasSk = Est.SkeletonPath(rig.Race, _wasSkel); skels.Add(wasSk); wasSkFile = FileNow(wasSk); }
        }
        int wasSkel = _wasSkel;
        // the hair's physics files, as Penumbra gives them to you (game thread), read below
        var phys = HairRigReader.PhysicsPaths(skels).Select(gp => (gp, file: redo ? FileNow(gp) : _p.Penumbra.ResolvePlayer(gp))).ToList();
        var bodySim = _p.Physics.Info.Loaded ? _p.Physics.Info.Simulated : null;
        var model = Model;
        RigBusy = true;
        RigNote = note.Length > 0 ? note : "Reading the hair's physics...";
        Task.Run(() =>
        {
            HashSet<string>? sim = null;
            if (redo)
            {
                var own = new List<GameHairBone>();
                try { if (wasSkel > 0 && ReadGameFile(wasSkFile, wasSk) is { } sk) own = GameHairSkeleton.Read(sk, rig.KaoRest, null); }
                catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the hair's own skeleton"); }
                rig = rig.WithOwn(own, own.Count > 0 ? wasSkel : 0, wasSk);
            }
            var files = new List<string>();
            foreach (var (gp, file) in phys)
            {
                byte[]? bytes = null;
                try { bytes = file.Length > 0 && File.Exists(file) ? File.ReadAllBytes(file) : Plugin.Data.GetFile(gp)?.Data; } catch { }
                if (bytes == null) continue;
                try
                {
                    var ph = PhybFile.Read(bytes);
                    (sim ??= new HashSet<string>(StringComparer.Ordinal)).UnionWith(PhysicsReport.Simulated(ph));
                    files.Add(file.Length > 0 ? file : gp);
                }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the hair physics {gp}"); }
            }
            // vanilla hair (j_kami_*) is moved by the body's own physics file
            if (bodySim != null) (sim ??= new HashSet<string>(StringComparer.Ordinal)).UnionWith(bodySim);
            HairRigReader.SetMoving(rig, sim, string.Join(", ", files));
            rig.BodySim = bodySim;
            List<HairPartCheck>? check = null;
            try { if (model != null) check = Hair.Check(model, rig); } catch { }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                Rig = rig; RigBusy = false; HairCheckAsOpened = check;
                RigNote = note.Length > 0 ? note : "";
                if (BonesOn || Bones.Tuned) { _boneWant = ""; UpdateBones(); }
                if (_earWaits) { _earWaits = false; if (Ear.On && !MergeBusy) { Rebuild("ear holes covered"); return; } }
                Changed();
            });
        });
    }

    /// <summary>Game thread: (re)plans the new hair bones for the settings now and builds their files, in the background. The
    /// hair's weights are then made fresh on them.</summary>
    public void UpdateBones()
    {
        // 0.2.23: "as you left them" only while it is (it stayed after the kind of bones changed)
        AsSaved = _savedState != null && State() == _savedState;
        var item = Item; var rig = Rig; var model = Model;
        if (!BonesOn)
        {
            if (Edit.Whole.Source == HairSource.Held) Edit.Whole.Source = HairSource.Own;      // its bones go with it
            UpdateOwnTune();
            return;
        }
        if (item == null || model == null || !IsHair) return;
        if (rig == null) { BoneNote = RigBusy ? "Reading your hair bones first..." : "Your hair bones aren't read yet - Read my hair bones again."; return; }
        if (!rig.KaoKnown || rig.Race.Length == 0 || Est.Names(rig.Race) == null)
        { BoneNote = "Couldn't read your head bone or race - Read my hair bones again with your character drawn."; return; }
        int set = Est.HairSetOf(item.GamePaths);
        if (set <= 0) { BoneNote = "This hair's game path has no hairstyle number, so its skeleton can't be named."; return; }
        // the skeleton your hair loads now is only this hair's if it's the one you're wearing
        int wornSet = WornHairSet;
        bool own = rig.HairSkel > 0 && rig.HairSkelPath.Length > 0 && wornSet == set;
        var settings = Bones.Clone();
        _p.Config.HairBones = settings.Clone();
        if (settings.Game)
        {
            if (GameSkelAuto)
            {
                // 0.1.28: the skeleton is the one that fits this hair best - once the game's skeletons are scored against it
                LoadGameSkels();
                LoadGameFits();
                if (GameSkels == null || GameFits == null || !ReferenceEquals(_gameFitsRig, rig))
                {
                    BonePlan = null; BoneFiles = null; _gameBones = null; BoneBusy = false; _boneWant = "";
                    BoneNote = FindingNote;
                    Changed();
                    return;
                }
                int best = BestGameSkel();
                if (best > 0) { Bones.GameSkel = best; settings.GameSkel = best; _p.Config.HairBones = settings.Clone(); }
            }
            UpdateGameBones(item, rig, settings, set);
            return;
        }
        var locks = settings.Manual ? Locks.Select(l => l.Clone()).ToList() : null;
        string want = $"{settings.Key}|{set}|{rig.Race}|{own}|{rig.HairSkel}|" + (locks == null ? "" : string.Join("#", locks.Select(l => l.Key))) + ChestKey(settings.Chest ? ChestShapes() : null);
        if (want == _boneWant && (BoneFiles != null || BoneBusy)) return;
        _boneWant = want;
        string tplFor = $"{rig.Race}|{set}|{own}|{rig.HairSkelPath}";
        var tplCached = _boneTplFor == tplFor ? _boneTpl : null;
        // Penumbra says which files the hair's skeleton and physics come from now (game thread)
        string ownPath = own ? rig.HairSkelPath : "", ownPhyPath = own ? Est.PhysicsPath(rig.Race, rig.HairSkel) : "";
        string ownFile = own ? FileNow(ownPath) : "", ownPhyFile = own ? FileNow(ownPhyPath) : "";
        int ownSkel = own ? rig.HairSkel : -1;
        bool gameEst = true;
        if (!own)
        {
            // a hair you aren't wearing: the skeleton its own mod gives the hairstyle, if it gives one
            try
            {
                var mo = Was ?? HairWas.AsIs(Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir));
                if (mo.Options.HairEst(rig.Race, set) is { } me)
                {
                    gameEst = false;
                    if (me > 0)
                    {
                        ownSkel = me; ownPath = Est.SkeletonPath(rig.Race, me); ownPhyPath = Est.PhysicsPath(rig.Race, me);
                        ownFile = mo.FileFor(ownPath);
                        ownPhyFile = mo.FileFor(ownPhyPath);
                    }
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the hair mod's options"); }
        }
        // 0.1.27: physics like a game hairstyle's - its files as Penumbra gives them (game thread)
        int like = settings.Like;
        string likeSkPath = like > 0 ? Est.SkeletonPath(rig.Race, like) : "", likePhPath = like > 0 ? Est.PhysicsPath(rig.Race, like) : "";
        string likeSkFile = like > 0 ? FileNow(likeSkPath) : "", likePhFile = like > 0 ? FileNow(likePhPath) : "";
        var kaoRest = rig.KaoRest;
        var bodyHeads = rig.Bones.Values.ToDictionary(b => b.Name, b => b.Head, StringComparer.Ordinal);
        var chest = settings.Chest ? ChestShapes() : null;
        BoneBusy = true;
        BoneNote = "Working out the bones...";
        Task.Run(() =>
        {
            HairBonePlan? plan = null; HairBoneFiles? files = null; string err = "";
            try
            {
                var pts = Hair.RigPoints(model, rig);
                tplCached ??= LoadBoneTemplates(rig.Race, set, ownSkel, ownPath, ownFile, ownPhyPath, ownPhyFile, gameEst);
                int skel = tplCached.OwnSkel > 0 ? tplCached.OwnSkel : set;
                plan = locks != null ? HairBonePlan.FromLocks(pts, rig.KaoRest, skel, settings, locks) : HairBonePlan.Make(pts, rig.KaoRest, skel, settings);
                var tplUse = tplCached;
                if (like > 0)
                {
                    var lph = ReadGameFile(likePhFile, likePhPath) ?? throw new InvalidDataException($"the game has no physics for hair skeleton h{like:D4}");
                    List<Vector3>? roots = null;
                    try
                    {
                        var lsk = ReadGameFile(likeSkFile, likeSkPath);
                        if (lsk != null)
                            roots = GameHairSkeleton.Lines(GameHairSkeleton.Read(lsk, kaoRest, null), PhybDoc.Read(lph), bodyHeads).Select(l => l?[0] ?? new Vector3(0, -10, 0)).ToList();
                    }
                    catch { }
                    tplUse = tplCached.With(lph, roots, $"the game's hair skeleton h{like:D4}");
                }
                if (chest != null) { tplUse = tplUse.With(tplUse.LikePhyb, tplUse.LikeRoots, tplUse.LikeFrom); tplUse.ChestShapes = chest; }
                if (plan.Chains.Count > 0) files = HairBoneBuilder.Build(plan, settings, rig.Race, set, tplUse);
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't make the hair bones"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || _boneWant != want) return;
                BoneBusy = false;
                if (tplCached != null) { _boneTpl = tplCached; _boneTplFor = tplFor; }
                BonePlan = plan; BoneFiles = files; _gameBones = null;
                BoneNote = err.Length > 0 ? "Couldn't make the bones: " + err : plan != null && plan.Chains.Count == 0 ? plan.Note : "";
                // the hair goes on its new bones: made fresh (stiff at each lock's root, freer down it)
                if (files != null) { Edit.Whole.Source = _keepSource ?? HairSource.Fresh; _keepSource = null; }      // opened again: the weights it was saved with
                Changed();
            });
        });
    }

    /// <summary>0.1.29, game thread: no new bones - but how the hair moves on the bones it has may be changed (Movement): its
    /// own physics file with the changes, saved into the hair's mod (the skeleton and the EST stay as they are).</summary>
    /// <summary>0.2.22: which way each hair bone hangs (1 in front, -1 behind, 0 to the side), for Movement's Front / Back: where it
    /// sits at rest - the skeleton being made first, then your character's - else told by its name.</summary>
    static Func<string, int> AreaFrom(IEnumerable<GameHairBone> bones, HairRig rig)
    {
        float headZ = rig.KaoRest.Translation.Z;
        var z = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var b in rig.Bones.Values) z[b.Name] = b.Head.Z;
        foreach (var b in bones) z[b.Name] = b.Rest.Translation.Z;
        return n => z.TryGetValue(n, out var v) ? PhybTune.AreaOf(v, headZ) : PhybTune.AreaByName(n);
    }

    void UpdateOwnTune()
    {
        var item = Item; var rig = Rig;
        var settings = Bones.Clone();
        if (item == null || rig == null || !IsHair || !settings.Tuned)
        {
            BoneBusy = false; BoneNote = "";
            if (BoneFiles is { PhybOnly: true }) BoneFiles = null;
            _boneWant = "";
            Changed();
            return;
        }
        int skel = OwnHairSkel, set = Est.HairSetOf(item.GamePaths);
        if (skel <= 0 || set <= 0)
        {
            BoneFiles = null; BoneBusy = false; _boneWant = "";
            BoneNote = rig.HairSkel > 0 ? "Wear this hair to change how it moves (its physics is read from your character)."
                                        : "This hair has no bones of its own to move - give it some first (Bones).";
            Changed();
            return;
        }
        string want = $"own|{settings.TuneKey}|{skel}|{rig.Race}" + ChestKey(settings.Chest ? ChestShapes() : null);
        if (want == _boneWant && (BoneFiles != null || BoneBusy)) return;
        _boneWant = want;
        string phPath = Est.PhysicsPath(rig.Race, skel), phFile = SrcFile(phPath);
        var chest = settings.Chest ? ChestShapes() : null;
        BoneBusy = true;
        BoneNote = "";
        Task.Run(() =>
        {
            HairBoneFiles? files = null; string err = "";
            try
            {
                var ph = Src(phFile, phPath) ?? throw new InvalidDataException($"hair skeleton h{skel:D4} has no physics file");
                var doc = PhybDoc.Read(ph);
                int chains = PhybTune.Apply(doc, settings, null, chest, AreaFrom(Array.Empty<GameHairBone>(), rig));
                if (chains == 0) throw new InvalidDataException("its physics moves no hair bones");
                files = new HairBoneFiles { Race = rig.Race, HairSet = set, Skel = skel, Phyb = doc.Write(), Added = true, PhybOnly = true, Bones = chains, Made = $"the physics of hair skeleton h{skel:D4}, changed" };
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't change the hair's physics"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || _boneWant != want) return;
                BoneBusy = false;
                BonePlan = null; _gameBones = null; BoneFiles = files;
                BoneNote = err.Length > 0 ? "Couldn't change how it moves: " + err : "";
                Changed();
            });
        });
    }

    /// <summary>The files for a hair on game skeleton gs as it is (the EST edit alone), or on its own copy with its movement changed.</summary>
    HairBoneFiles GameFiles(HairRig rig, int set, int gs, List<GameHairBone> bones, byte[] sk, byte[]? ph, HairBoneSettings settings, List<BodyShape>? chest)
    {
        int moving = bones.Count(b => b.Moves && b.Name.StartsWith("j_ex_h", StringComparison.Ordinal));
        if (!settings.Tuned)
            return new HairBoneFiles { Race = rig.Race, HairSet = set, Skel = gs, GameSkel = gs, EstOnly = true, Bones = moving, Made = $"the game's hair skeleton h{gs:D4}" };
        // its movement changed: the hair gets its own copy of that skeleton (under the hairstyle's own number) and
        // a physics file with the changes - the game's hairstyle stays as it is
        if (ph == null) throw new InvalidDataException($"skeleton h{gs:D4} has no physics to change");
        var doc = PhybDoc.Read(ph);
        PhybTune.Apply(doc, settings, null, chest, AreaFrom(bones, rig));
        return new HairBoneFiles { Race = rig.Race, HairSet = set, Skel = set, GameSkel = gs, Sklb = sk, Phyb = doc.Write(), Bones = moving,
                                   Made = $"a copy of the game's hair skeleton h{gs:D4}, its movement changed" };
    }

    /// <summary>0.2.80: the hair that's open is short and held on a short hair skeleton (ShortHeld).</summary>
    public bool HeldIsShort => BonesOn && Bones.OnHeld && BoneFiles is { Short: true };
    /// <summary>0.2.80: the skeletons short hair can be held on, for your race: best first.</summary>
    public List<int> ShortSkels = new();
    readonly object _shortGate = new();
    string _shortRace = "";
    List<int> _shortHave = new();

    /// <summary>Background: reads your race's short hair skeletons once (the good ones first, then the rest by number).</summary>
    List<int> ReadShortSkels(HairRig rig)
    {
        lock (_shortGate)
        {
            if (_shortRace == rig.Race) return _shortHave;
            byte[]? Get(string gp) { try { return Plugin.Data.GetFile(gp)?.Data; } catch { return null; } }
            var have = new List<int>();
            var game = GameHairSkeleton.List(Get(Est.HairPath), rig.Race, Get).Select(x => x.skel);
            foreach (int n in ShortHeld.Good.Concat(game.OrderBy(x => x)).Distinct())
                try
                {
                    if (Get(Est.SkeletonPath(rig.Race, n)) is { } sk && Get(Est.PhysicsPath(rig.Race, n)) is { } ph
                        && ShortHeld.Suits(GameHairSkeleton.Read(sk, rig.KaoRest, PhybDoc.Read(ph).Simulated()), n, rig)) have.Add(n);
                }
                catch { }
            _shortHave = have; _shortRace = rig.Race;
            return have;
        }
    }

    /// <summary>0.1.25, game thread: the hair goes on a game hairstyle's skeleton - its bones read (as Penumbra gives you the
    /// file) and placed on your head; the files: the EST edit alone.</summary>
    void UpdateGameBones(WornModel item, HairRig rig, HairBoneSettings settings, int set)
    {
        if (settings.GameSkel <= 0)
        {
            BonePlan = null; BoneFiles = null; _gameBones = null; BoneBusy = false; _boneWant = "";
            BoneNote = "Pick one of the game's hair skeletons.";
            Changed();
            return;
        }
        int gs = settings.GameSkel;
        // 0.2.17: the bones the hair came with stay: their skeletons, by the bones' names
        var came = settings.Held && Model != null ? HeldHair.OwnSkels(Model) : new List<int>();
        var model = Model;
        bool frontOnly = settings.Held && Edit.Hair.HeldFrontOnly;
        bool bangs = settings.Held && Edit.Hair.HeldBangs > 0f;
        // 0.2.80: hair put in a held group by hand is held the long way, whatever its length
        bool byHand = settings.Held && Edit.Strokes.Any(k => k.Kind == StrokeKind.Group && k.Group is HairGroup.Front or HairGroup.Back);
        string want = $"{settings.Key}|{set}|{rig.Race}|game|{string.Join(",", came)}{(settings.Held ? $"|s{settings.ShortSkel}{(byHand ? "h" : "")}" : "")}{(frontOnly ? "|fo" : "")}{(bangs ? "|b" : "")}{(settings.Held && model != null && HeldHair.MadeForBack(model) ? "b" : "")}" + ChestKey(settings.Chest ? ChestShapes() : null);
        if (want == _boneWant && (BoneFiles != null || BoneBusy)) return;
        _boneWant = want;
        string skPath = Est.SkeletonPath(rig.Race, gs), phPath = Est.PhysicsPath(rig.Race, gs);
        string skFile = SrcFile(skPath), phFile = SrcFile(phPath);
        // 0.2.90: and the ones an earlier mashup brought, from the hair's own skeleton
        int mashed = settings.Held && Model != null && Model.BoneNames.Any(MashBones.Brought.IsMatch) ? OwnHairSkel : -1;
        string backSk = Est.SkeletonPath(rig.Race, HeldHair.BackSkel), backPh = Est.PhysicsPath(rig.Race, HeldHair.BackSkel);
        string backSkFile = settings.Held ? SrcFile(backSk) : "", backPhFile = settings.Held ? SrcFile(backPh) : "";
        var cameFiles = came.Select(n => (n, mashed: false)).Concat(mashed > 0 ? new[] { (n: mashed, mashed: true) } : Array.Empty<(int n, bool mashed)>())
            .Select(c => (c.n, c.mashed, sk: Est.SkeletonPath(rig.Race, c.n), ph: Est.PhysicsPath(rig.Race, c.n))).Select(x => (x.n, x.mashed, x.sk, x.ph, skFile: SrcFile(x.sk), phFile: SrcFile(x.ph))).ToList();
        // the short hair skeletons it may go on, as Penumbra gives them
        var shortFiles = !settings.Held || model == null ? new Dictionary<int, (string sk, string ph)>()
            : ShortHeld.Good.Concat(HeldHair.AllSkels(model)).Append(settings.ShortSkel).Where(n => n > 0).Distinct()
                .ToDictionary(n => n, n => (SrcFile(Est.SkeletonPath(rig.Race, n)), SrcFile(Est.PhysicsPath(rig.Race, n))));
        var kao = rig.KaoRest;
        var chest = settings.Chest ? ChestShapes() : null;
        BoneBusy = true;
        BoneNote = "Reading the game's skeleton...";
        Task.Run(() =>
        {
            List<GameHairBone>? bones = null; HairBoneFiles? files = null; string err = ""; List<int>? shorts = null;
            try
            {
                var sk = Src(skFile, skPath) ?? throw new InvalidDataException($"the game has no hair skeleton h{gs:D4} for your race");
                var ph = Src(phFile, phPath);
                if (settings.Held)
                {
                    // 0.2.15: the side hair's bones and the back hair's; which files it needs shows once its weights are made
                    if (ph == null) throw new InvalidDataException($"skeleton h{gs:D4} has no physics");
                    var sk2 = Src(backSkFile, backSk) ?? throw new InvalidDataException($"the game has no hair skeleton h{HeldHair.BackSkel:D4} for your race");
                    var ph2 = Src(backPhFile, backPh) ?? throw new InvalidDataException($"skeleton h{HeldHair.BackSkel:D4} has no physics");
                    var from = new List<HeldHair.Source> { new() { Skel = gs, Sklb = sk, Phyb = ph }, HeldHair.BackFor(model, sk2, ph2) };
                    foreach (var x in cameFiles)
                    {
                        // one that can't be used is left out: hair on it is held, or rides your head
                        try
                        {
                            if (Src(x.skFile, x.sk) is not { } sk3 || Src(x.phFile, x.ph) is not { } ph3) continue;
                            var more = new HeldHair.Source { Skel = x.n, Sklb = sk3, Phyb = ph3, Mashed = x.mashed };
                            var theirs = HeldHair.Bones(new[] { more }, kao);
                            if (!theirs.Any(b => b.Moves)) continue;
                            HeldHair.Files(rig.Race, set, from.Append(more).ToList(), from.Append(more).SelectMany(y => HeldHair.Bones(new[] { y }, kao)).Select(b => b.Name).ToHashSet(), null);
                            from.Add(more);
                        }
                        catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: hair skeleton h{x.n:D4} left out"); }
                    }
                    // 0.2.89: and a short hairstyle's, for bangs that stay with the head
                    if (bangs && !HeldHair.Bones(from, kao).Any(b => b.Moves && ShortHeld.IsBangsBone(b.Name)))
                        foreach (int n in ReadShortSkels(rig).Where(n => ShortHeld.Good.Contains(n) && from.All(x => x.Skel != n)))
                            try
                            {
                                string sp = Est.SkeletonPath(rig.Race, n), pp = Est.PhysicsPath(rig.Race, n); var sf = shortFiles.GetValueOrDefault(n, ("", ""));
                                if (Src(sf.Item1, sp) is not { } bsk || Src(sf.Item2, pp) is not { } bph) continue;
                                var more = new HeldHair.Source { Skel = n, Sklb = bsk, Phyb = bph, ForBangs = true };
                                HeldHair.Files(rig.Race, set, from.Append(more).ToList(), from.Append(more).SelectMany(y => HeldHair.Bones(new[] { y }, kao)).Select(b => b.Name).ToHashSet(), null);
                                from.Add(more); break;
                            }
                            catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: hair skeleton h{n:D4} can't take the bangs"); }
                    bones = HeldHair.Bones(from, kao);
                    var area = AreaFrom(bones, rig);
                    // 0.2.22: Keep off my body goes on the game's bones Tailor hangs the hair on, not the maker's own (their back hair
                    // was pushed out off the back and butt)
                    Func<string, bool> held = n => n.StartsWith($"j_ex_h{HeldHair.Skel:D4}_", StringComparison.Ordinal)
                                                 || n.StartsWith($"j_ex_h{HeldHair.BackSkel:D4}_", StringComparison.Ordinal);
                    // 0.2.22, only the front: the bones the hair came with keep their physics exactly (no Movement on them either)
                    Action<PhybDoc>? tune = settings.Tuned ? d => PhybTune.Apply(d, settings, frontOnly ? held : null, chest, area, held) : null;
                    files = HeldHair.Files(rig.Race, set, from, new HashSet<string>(), tune);
                    files.HeldFor = rides => HeldHair.Files(rig.Race, set, from, rides, tune);
                    // 0.2.80: nothing hangs down on this hair: it's held on a short hair skeleton instead
                    if (!byHand && model != null && HeldHair.NothingHangs(model, rig.WithGame(bones, HeldHair.Skel)))
                    {
                        shorts = ReadShortSkels(rig);
                        int n = settings.ShortSkel > 0 && shorts.Contains(settings.ShortSkel) ? settings.ShortSkel : ShortHeld.Best(model, shorts);
                        if (n > 0)
                        {
                            string sp = Est.SkeletonPath(rig.Race, n), pp = Est.PhysicsPath(rig.Race, n);
                            var sf = shortFiles.GetValueOrDefault(n, ("", ""));
                            var ssk = Src(sf.Item1, sp) ?? throw new InvalidDataException($"the game has no hair skeleton h{n:D4} for your race");
                            var sph = Src(sf.Item2, pp) ?? throw new InvalidDataException($"skeleton h{n:D4} has no physics");
                            bones = GameHairSkeleton.Read(ssk, kao, PhybDoc.Read(sph).Simulated());
                            files = GameFiles(rig, set, n, bones, ssk, sph, settings, chest);
                            files.Short = true;
                        }
                    }
                }
                else
                {
                    HashSet<string>? sim = null;
                    try { if (ph != null) sim = PhybDoc.Read(ph).Simulated(); } catch { }
                    bones = GameHairSkeleton.Read(sk, kao, sim ?? new HashSet<string>(StringComparer.Ordinal));
                    int moving = bones.Count(b => b.Moves && b.Name.StartsWith("j_ex_h", StringComparison.Ordinal));
                    if (moving == 0) throw new InvalidDataException($"skeleton h{gs:D4}'s physics moves none of its bones");
                    files = GameFiles(rig, set, gs, bones, sk, ph, settings, chest);
                }
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't read the game's hair skeleton"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || _boneWant != want) return;
                BoneBusy = false;
                BonePlan = null; BoneFiles = files; _gameBones = bones;
                if (shorts != null) ShortSkels = shorts;
                BoneNote = err.Length > 0 ? "Couldn't use that skeleton: " + err : "";
                if (files != null && !KeepHairWeights) Edit.Whole.Source = _keepSource ?? (settings.Held ? HairSource.Held : HairSource.Fresh);
                if (files != null) _keepSource = null;
                Changed();
            });
        });
    }

    // ------------------------------------------------------------------ locks placed by hand (0.1.19)
    static string LockKey(WornModel w) => (w.ModDir + "|" + w.RelPath).Replace('\\', '/').ToLowerInvariant();

    /// <summary>Before changing the locks: what Undo goes back to.</summary>
    public void LocksBefore()
    {
        _lockUndo.Add(Locks.Select(l => l.Clone()).ToList());
        if (_lockUndo.Count > 40) _lockUndo.RemoveAt(0);
    }

    /// <summary>Before changing lock i, as it was (prior): what Undo goes back to.</summary>
    public void LocksBefore(int i, HairLock prior)
    {
        var snap = Locks.Select(l => l.Clone()).ToList();
        if (i >= 0 && i < snap.Count) snap[i] = prior.Clone();
        _lockUndo.Add(snap);
        if (_lockUndo.Count > 40) _lockUndo.RemoveAt(0);
    }

    /// <summary>A change that didn't happen after all (a click on a dot without a drag): no Undo step for it.</summary>
    public void LocksUnchanged() { if (_lockUndo.Count > 0) _lockUndo.RemoveAt(_lockUndo.Count - 1); }

    public bool CanUndoLocks => _lockUndo.Count > 0;

    public void UndoLocks()
    {
        if (_lockUndo.Count == 0) return;
        Locks = _lockUndo[^1];
        _lockUndo.RemoveAt(_lockUndo.Count - 1);
        if (LockSel >= Locks.Count) LockSel = Locks.Count - 1;
        LocksChanged();
    }

    /// <summary>After changing the locks: kept for this hair, and the bones made again (the weights follow).</summary>
    public void LocksChanged()
    {
        if (Item != null)
        {
            _p.Config.HairLocks ??= new();
            string key = LockKey(Item);
            if (Locks.Count == 0) _p.Config.HairLocks.Remove(key);
            else _p.Config.HairLocks[key] = Locks.Select(l => l.ToSave()).ToList();
            _p.SaveConfig();
        }
        UpdateBones();
    }

    HairLock NewLock() => LockSel >= 0 && LockSel < Locks.Count ? Locks[LockSel] : new HairLock { Swing = Bones.Swing };

    /// <summary>A new lock where the hair was clicked (pts: the hair's points as the body view shows them - your shape): it runs
    /// down the middle of the hair from there. It takes the picked lock's follow, reach and swing.</summary>
    public void AddLockAt(IReadOnlyList<Vector3> pts, Vector3 at)
    {
        Placing = false;
        if (Locks.Count >= HairLock.MaxLocks) return;
        LocksBefore();
        Locks.Add(HairLock.At(pts, at, 0, NewLock()));
        LockSel = Locks.Count - 1;
        LocksChanged();
    }

    /// <summary>A copy of the picked lock on the other side of your head.</summary>
    public void MirrorLock()
    {
        if (LockSel < 0 || LockSel >= Locks.Count || Locks.Count >= HairLock.MaxLocks) return;
        LocksBefore();
        Locks.Add(Locks[LockSel].Mirrored(Rig?.KaoRest.Translation.X ?? 0f));
        LockSel = Locks.Count - 1;
        LocksChanged();
    }

    /// <summary>0.1.24: the picked lock back where the hair was made.</summary>
    public void ResetPose()
    {
        if (LockSel < 0 || LockSel >= Locks.Count || !Locks[LockSel].Posed) return;
        LocksBefore();
        Locks[LockSel].Pose = null;
        LocksChanged();
    }

    public void RemoveLock(int i)
    {
        if (i < 0 || i >= Locks.Count) return;
        LocksBefore();
        Locks.RemoveAt(i);
        if (LockSel == i) LockSel = -1; else if (LockSel > i) LockSel--;
        LocksChanged();
    }

    public void ClearLocks()
    {
        if (Locks.Count == 0) return;
        LocksBefore();
        Locks.Clear();
        LockSel = -1;
        LocksChanged();
    }

    /// <summary>The hand-placed locks replaced by the ones Auto finds (in the background), to move about from there.</summary>
    public void StartFromAuto()
    {
        var item = Item; var rig = Rig; var model = Model;
        if (item == null || rig == null || model == null || AutoBusy || !rig.KaoKnown) return;
        var settings = Bones.Clone();
        settings.Manual = false;
        int set = Math.Max(0, Est.HairSetOf(item.GamePaths));
        AutoBusy = true;
        Task.Run(() =>
        {
            HairBonePlan? plan = null; string err = "";
            try { plan = HairBonePlan.Make(Hair.RigPoints(model, rig), rig.KaoRest, set, settings); }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't work out the Auto locks"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                AutoBusy = false;
                if (plan == null || plan.Chains.Count == 0) { BoneNote = err.Length > 0 ? "Auto couldn't place locks: " + err : plan?.Note ?? ""; return; }
                LocksBefore();
                Locks = HairLock.FromPlan(plan, settings.Swing);
                LockSel = -1;
                LocksChanged();
            });
        });
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _src = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Game thread: where Penumbra gives you a game path from - "" for the game's own file, and for Tailor's own
    /// preview copies (a file must never be read back from its own preview: a change would pile onto itself).</summary>
    string SrcFile(string gamePath)
    {
        if (gamePath.Length == 0 || _src.ContainsKey(gamePath)) return "";
        return FileNow(gamePath);
    }

    /// <summary>Any thread: a skeleton or physics file as it was when this piece first needed it (kept until the piece closes).</summary>
    byte[]? Src(string file, string gamePath)
    {
        if (_src.TryGetValue(gamePath, out var have)) return have;
        var b = ReadGameFile(file, gamePath);
        if (b != null) _src[gamePath] = b;
        return b;
    }

    /// <summary>A file as Penumbra gives it (file: its path on disk, if any), else the game's (gp: its game path).</summary>
    static byte[]? ReadGameFile(string file, string gp)
    {
        try { return file.Length > 0 && File.Exists(file) ? File.ReadAllBytes(file) : gp.Length > 0 ? Plugin.Data.GetFile(gp)?.Data : null; }
        catch { return null; }
    }

    // ---------------------------------------------------------------- 0.2.3 / 0.2.4: shapes from your body that hair stays off
    List<BodyShape>? _chest; string _chestFor = ""; object? _chestBody, _chestRig;
    public string ChestNote = "";

    /// <summary>The fitted shapes as text, for the rebuild keys (a new body, breast size or race refits the hair).</summary>
    static string ChestKey(List<BodyShape>? c) => c == null ? "" : "|" + string.Join(";", c.Select(b => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{b.Name}:{b.Offset.X:F3},{b.Offset.Y:F3},{b.Offset.Z:F3},{b.Offset2.X:F3},{b.Radius:F3}")));

    /// <summary>Shapes fitted to the body you have loaded (bent to your character's race first, as the game bends it), each on
    /// the bone that moves that part: breasts, upper chest, upper back, butt. Null: no body, or nothing could be fitted.</summary>
    ChestDrape? _drape; object? _drapeBody; HairRig? _drapeRig; string _drapeFor = "";
    /// <summary>0.2.92: what Held (large breasts) fits the hair to.</summary>
    public string DrapeNote = "";

    /// <summary>0.2.92, Held (large breasts): your chest as the game draws it, for the front to lie over (null: off, or no body yet).</summary>
    public ChestDrape? Drape()
    {
        if (!IsHair || !Edit.Hair.HeldChest || !BonesOn || !Bones.OnHeld) return null;
        var body = _p.Body; var rig = Rig;
        if (body == null || body.Empty || rig == null || rig.BodyRest.Count == 0) { DrapeNote = "Needs your body (My body tab) and your character drawn."; return null; }
        var races = _p.BodyRaces;
        string bodyRace = races.Contains(rig.Race) ? rig.Race : races.FirstOrDefault() ?? rig.Race;
        string key = rig.Race + "|" + bodyRace;
        if (ReferenceEquals(body, _drapeBody) && ReferenceEquals(rig, _drapeRig) && key == _drapeFor) return _drape;
        _drapeBody = body; _drapeRig = rig; _drapeFor = key;
        Dictionary<string, Affine>? chain = null;
        if (bodyRace != rig.Race)
        {
            try { chain = BodyShapes.RaceChain(Plugin.Data.GetFile(HairSwap.PbdPath)?.Data, bodyRace, rig.Race); }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the game's race shapes"); }
        }
        float top = rig.BodyRest.TryGetValue("j_kubi", out var neck) ? neck.Translation.Y : rig.KaoRest.Translation.Y - 0.08f;
        _drape = new ChestDrape(body, chain, rig.BodyShape, top);
        DrapeNote = rig.ShapeNote.Length > 0 ? rig.ShapeNote : "Fitted to the body you wear.";
        return _drape;
    }

    public List<BodyShape>? ChestShapes()
    {
        var body = _p.Body; var rig = Rig;
        if (body == null || body.Empty || rig == null || rig.BodyRest.Count == 0) { ChestNote = "Needs your body (My body tab) and your character drawn."; return null; }
        var races = _p.BodyRaces;
        string bodyRace = races.Contains(rig.Race) ? rig.Race : races.FirstOrDefault() ?? rig.Race;
        string key = rig.Race + "|" + bodyRace;
        if (ReferenceEquals(body, _chestBody) && ReferenceEquals(rig, _chestRig) && key == _chestFor) return _chest;
        _chestBody = body; _chestRig = rig; _chestFor = key;
        Dictionary<string, Affine>? chain = null;
        if (bodyRace != rig.Race)
        {
            try { chain = BodyShapes.RaceChain(Plugin.Data.GetFile(HairSwap.PbdPath)?.Data, bodyRace, rig.Race); }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the game's race shapes"); }
        }
        var shapes = BodyShapes.Fit(BodyPoints.Of(body, chain), rig.BodyRest, out var why);
        _chest = shapes.Count > 0 ? shapes : null;
        var parts = shapes.Select(x => x.Part).Distinct().ToList();
        ChestNote = _chest == null ? "Couldn't fit your body: " + why + "."
                  : $"Fitted to your body{(chain != null ? $" (as your race wears it)" : "")}: {string.Join(", ", parts)}." + (why.Length > 0 && parts.Count < 5 ? " Not fitted - " + why + "." : "");
        return _chest;
    }

    /// <summary>0.1.27: the locks of a game hairstyle's skeleton, copied as your own to edit (Myself), its physics with them.</summary>
    public void StartFromGame(int skel)
    {
        var item = Item; var rig = Rig;
        if (item == null || rig == null || AutoBusy || !rig.KaoKnown || skel <= 0) return;
        string skPath = Est.SkeletonPath(rig.Race, skel), phPath = Est.PhysicsPath(rig.Race, skel);
        string skFile = FileNow(skPath), phFile = FileNow(phPath);
        var kao = rig.KaoRest;
        var heads = rig.Bones.Values.ToDictionary(b => b.Name, b => b.Head, StringComparer.Ordinal);
        AutoBusy = true;
        Task.Run(() =>
        {
            List<HairLock>? locks = null; string err = "";
            try
            {
                var sk = ReadGameFile(skFile, skPath) ?? throw new InvalidDataException($"the game has no hair skeleton h{skel:D4} for your race");
                var ph = ReadGameFile(phFile, phPath) ?? throw new InvalidDataException($"skeleton h{skel:D4} has no physics");
                var doc = PhybDoc.Read(ph);
                locks = GameHairSkeleton.Locks(GameHairSkeleton.Read(sk, kao, doc.Simulated()), doc, heads);
                if (locks.Count == 0) throw new InvalidDataException($"skeleton h{skel:D4}'s physics has no locks");
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't copy the game's hair skeleton"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                AutoBusy = false;
                if (locks == null) { BoneNote = "Couldn't copy that skeleton: " + err; return; }
                LocksBefore();
                Locks = locks;
                LockSel = -1;
                Bones.Manual = true; Bones.Game = false; Bones.Held = false; Bones.Like = skel;
                LocksChanged();
            });
        });
    }

    /// <summary>Background: what the hair's files are made from - its own skeleton and physics (as Penumbra gives them, else the
    /// game's), a game hair skeleton of your race with physics (its format), and your body's skeleton (its types, last resort).</summary>
    static HairBoneTemplates LoadBoneTemplates(string race, int set, int ownSkel, string ownPath, string ownFile, string ownPhyPath, string ownPhyFile, bool gameEst)
    {
        byte[]? Get(string file, string gp)
        {
            try { return file.Length > 0 && File.Exists(file) ? File.ReadAllBytes(file) : gp.Length > 0 ? Plugin.Data.GetFile(gp)?.Data : null; }
            catch { return null; }
        }
        byte[]? ownSk = ownSkel > 0 ? Get(ownFile, ownPath) : null, ownPh = ownSkel > 0 ? Get(ownPhyFile, ownPhyPath) : null;
        return HairBoneTemplates.Load(race, set, ownSkel, ownSk, ownPh, gameEst, gp => Get("", gp), e => Plugin.Log.Warning(e, "Tailor: couldn't read the game's hair skeletons"));
    }

    /// <summary>0.2.94: the body piece whose shapes this piece refits with: a top's or bottoms' own; an accessory's by what it lies on
    /// (a jacket on the necklace slot: the chest) - "" for one that hardly touches the body.</summary>
    public string RefitPart = "";
    public static readonly string[] AccessorySlots = { "Earrings", "Necklace", "Bracelets", "Ring" };
    string PartToRefit(WornModel item)
    {
        if (item.SlotName is "Chest" or "Legs") return item.SlotName;
        if (!AccessorySlots.Contains(item.SlotName) || Model is not { } m) return "";
        try { return ClothMashup.BodyPartOf(m); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't tell what this accessory lies on"); return ""; }
    }

    /// <summary>The body you wear for one half (Chest, Legs): its mod's folder, its model in it ("" with no modded one), and the bare
    /// model a piece of this race goes over. The worn body's shapes come first; 0.2.77: every other body you have is found by itself.</summary>
    public (string root, string rel, string gamePath) WornShape(string part, string race, string modDir)
    {
        string root = "", rel = "", gamePath = BodyFinder.BarePathFor(race, part == "Chest" ? "top" : "dwn");
        if (_p.Config.BodyWorn)
        {
            var wb = _p.WornBody.Where(w => w.Slot == part).OrderBy(w => w.Race == race ? 0 : 1).FirstOrDefault();
            if (wb != null)
            {
                var full = Path.GetFullPath(wb.File);
                var md = Path.GetFullPath(modDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                var inside = full.StartsWith(md, StringComparison.OrdinalIgnoreCase) ? full.Substring(md.Length).Replace('\\', '/') : "";
                int cut = inside.IndexOf('/');
                if (cut > 0) { root = Path.Combine(modDir, inside.Substring(0, cut)); rel = inside.Substring(cut + 1); gamePath = wb.GamePath; }
            }
        }
        else if (_p.Config.BodyModDir.Length > 0 && _p.Config.BodyFiles.FirstOrDefault(x => BodySurface.SlotOfName(x) == part) is { } f)
        {
            root = Path.Combine(modDir, _p.Config.BodyModDir); rel = f.Replace('\\', '/');
        }
        return (root, rel, gamePath);
    }

    /// <summary>Your body mod's shapes for this piece's slot, and which the piece fits best (in the background).</summary>
    void LoadSizes(WornModel item)
    {
        RefitPart = PartToRefit(item);
        string code = RefitPart == "Chest" ? "top" : RefitPart == "Legs" ? "dwn" : "";
        if (code.Length == 0) return;
        string modDir = _p.Penumbra.ModDirectory();
        if (modDir.Length == 0) return;
        var (root, rel, gamePath) = WornShape(RefitPart, item.Race, modDir);
        var piece = Model;
        if (piece == null) return;
        SizesBusy = true;
        int run = ++_sizesRun;
        bool ownSkin = RefitField.SkinPoints(piece) >= 200;
        OwnSkin = ownSkin;
        Task.Run(() =>
        {
            var sizes = new List<SizeOption>(); var packs = new List<BodyFinder.Pack>();
            try
            {
                packs = BodyFinder.Packs(modDir);
                sizes = BodyFinder.Shapes(modDir, root, gamePath, packs, (m, e) => Plugin.Log.Warning(e, $"Tailor: couldn't read the body pack {m}"));
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't look for the installed bodies"); }
            int yours = rel.Length == 0 ? -1 : sizes.FindIndex(o => o.Mod.Length == 0 && string.Equals(o.RelPath, rel, StringComparison.OrdinalIgnoreCase));
            bool womens = BodyFinder.IsWomens(gamePath);
            // the other sex's bodies, to say so when one's looked up
            var others = new List<string>();
            try
            {
                string swapped = BodyFinder.BarePathFor(womens ? "c0101" : "c0201", code);
                others = BodyFinder.Shapes(modDir, "", swapped, packs).Select(o => o.Body).Distinct().ToList();
            }
            catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't look for the other sex's bodies"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || run != _sizesRun) return;
                Sizes = sizes; YourSize = yours; _sizesRoot = root; _sizesModDir = modDir; _sizesGamePath = gamePath; _sizesPacks = packs;
                SizesWomens = womens; OtherSexBodies = others;
                SizesNote = sizes.Count == 0 ? $"No {(womens ? "women's" : "men's")} body mod is installed. Install one in Penumbra (Bibo+, Neolithe, TBSE...) and press the round arrow."
                          : sizes.Count < 2 && !ownSkin ? $"Only one body shape is installed ({sizes[0].Label}), so there's nothing to refit to." : "";
            });
            if (sizes.Count < 2 && !(ownSkin && sizes.Count == 1)) { _p.Framework.RunOnFrameworkThread(() => { if (Item == item && run == _sizesRun) SizesBusy = false; }); return; }
            var scores = new List<(int, double, string)>();
            // 0.2.77: three at a time (there can be well over a hundred shapes), leaving the game its processors
            int seen = 0; bool Gone() => Item != item || run != _sizesRun;
            Parallel.For(0, sizes.Count, new ParallelOptions { MaxDegreeOfParallelism = 3 }, (i, loop) =>
            {
                if (Gone()) { loop.Stop(); return; }
                try
                {
                    var shape = MdlFile.Read(File.ReadAllBytes(ShapeFile(root, modDir, sizes[i].Key)));
                    var (sc, kind) = RefitField.Fit(piece, shape);
                    lock (scores) scores.Add((i, sc, kind));
                }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the shape {sizes[i].Label}"); }
                int done = Interlocked.Increment(ref seen);
                _p.Framework.RunOnFrameworkThread(() => { if (!Gone()) SizesDone = Math.Max(SizesDone, done); });
            });
            if (Gone()) return;
            var best = BodyFinder.Best(scores, sizes, yours);
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Gone()) return;
                MadeFor = best; SizesBusy = false;
                if (Edit.RefitFrom.Length > 0) return;
                // made for a body that isn't among the shapes (its skin is off every one of them by more than a
                // millimetre): the body inside the piece is the better guess
                if (ownSkin && (best.Count == 0 || best[0].Item3 != "skin" || best[0].Item2 > 0.001)) Edit.RefitFrom = RefitField.Self;
                else if (best.Count > 0) Edit.RefitFrom = Sizes[best[0].Item1].Key;
            });
        });
    }

    // ------------------------------------------------------------------ a hat over the hair you wear (0.2.1)
    /// <summary>The points of the hair you're wearing (without the parts that hide under hats), for a hat piece. Null: no
    /// modded hair on, or not read yet.</summary>
    public List<Vector3>? HatHair;
    // ---------------------------------------------------------------- 0.2.1: this hairstyle on another race
    public string SwapRace = "";
    public int SwapHair;
    public bool SwapFit = true, SwapEars, SwapKeepEars, SwapBusy, SwapOk;
    public string SwapNote = "";
    public List<int> SwapHairs = new();

    /// <summary>The race and hairstyle number the open hair is made for (from its game path).</summary>
    public (string race, int hair)? HairMadeFor()
    {
        if (Item == null) return null;
        foreach (var g in Item.GamePaths)
        {
            var m = System.Text.RegularExpressions.Regex.Match(g.Replace('\\', '/'), @"chara/human/(c\d{4})/obj/hair/h(\d{4})/model/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) return (m.Groups[1].Value.ToLowerInvariant(), int.Parse(m.Groups[2].Value));
        }
        return null;
    }

    public void SetSwapRace(string race)
    {
        SwapRace = race; SwapNote = "";
        try { SwapHairs = HairSwap.HairsOf(race, p => { try { return Plugin.Data.FileExists(p); } catch { return false; } }); }
        catch { SwapHairs = new List<int>(); }
        int own = HairMadeFor()?.hair ?? 0;
        if (!SwapHairs.Contains(SwapHair)) SwapHair = SwapHairs.Contains(own) ? own : SwapHairs.FirstOrDefault();
        // 0.2.4: cat to cat across men and women: the game's own ears of the new one fit best, so that's the starting choice
        var from = HairMadeFor()?.race ?? "";
        if (HairSwap.IsCat(race) && HairSwap.IsCat(from) && !HairSwap.SameSex(from, race)) SwapEars = true;
    }

    /// <summary>Makes the open hairstyle for another race and adds it to the same mod (with a backup set). Works from the
    /// hair as it is saved in the mod.</summary>
    public void MakeSwap()
    {
        if (Item == null || SwapBusy) return;
        var src = HairMadeFor();
        if (src == null) { SwapOk = false; SwapNote = "This doesn't look like a hairstyle from a mod."; return; }
        if (SwapRace.Length == 0 || SwapHair <= 0) { SwapOk = false; SwapNote = "Pick a race and a hairstyle number first."; return; }
        var item = Item;
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        var o = new HairSwapOptions { ToRace = SwapRace, ToHair = SwapHair, FitHead = SwapFit, AddEars = SwapEars, KeepEars = SwapKeepEars };
        SwapBusy = true; SwapOk = false; SwapNote = "Working on it...";
        Task.Run(() =>
        {
            string note; bool ok = false;
            try
            {
                var plan = HairSwapSave.Plan(modRoot, src.Value.race, src.Value.hair, o, gp => { try { return Plugin.Data.GetFile(gp)?.Data; } catch { return null; } }, BackupStore.Sha);
                _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, plan.Files, plan.Expect, $"hairstyle {src.Value.hair} put on {HairSwap.RaceName(o.ToRace)} as {o.ToHair}");
                var r = plan.Results[0];
                var parts = new List<string> { $"Done. {item.ModName} now has this hairstyle for {HairSwap.RaceName(o.ToRace)}, as hairstyle {o.ToHair}." };
                parts.Add(r.Physics);
                if (r.Fitted) parts.Add(r.PokesBent > 0 ? $"Fitted to the new head: {r.PokesBent} spots where the scalp would have shown through, {r.PokesFitted} left." : "Fitted to the new head.");
                if (r.EarsAdded > 0) parts.Add("The game's ears were added; hats hide them like the game's own.");
                if (r.EarsRemoved > 0) parts.Add("The cat ears in it were taken out.");
                if (r.Rebound.Count > 0) parts.Add($"{r.Rebound.Count} bone{(r.Rebound.Count == 1 ? "" : "s")} that race doesn't have handed over to the nearest one it does.");
                parts.AddRange(r.Notes);
                parts.Add(plan.Options.Count == 1 ? $"It's in the option \"{plan.Options[0]}\" - keep that one picked." : $"It's in {plan.Options.Count} options, beside each version of the hairstyle.");
                if (plan.Skipped.Count > 0) parts.Add($"Left alone ({plan.Skipped.Count}): options that already have the mod's own version for that race.");
                parts.Add("To take it out again: Backups.");
                note = string.Join(" ", parts.Where(x => x.Length > 0));
                ok = true;
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or MdlException)
            {
                note = e.Message;
            }
            catch (Exception e)
            {
                Plugin.Log.Error(e, "Tailor: hairstyle swap");
                note = "Couldn't make the swap: " + e.Message;
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (ok) { try { _p.Penumbra.ReloadMod(item.ModDir); } catch (Exception e) { Plugin.Log.Error(e, "Tailor: reloading the mod"); } }
                SwapBusy = false; SwapOk = ok; SwapNote = note;
            });
        });
    }

    public string HatHairLabel = "";
    HatFit.Fit? _hatFit; string _hatFitKey = "";

    void LoadHatHair(WornModel item)
    {
        HatHair = null; HatHairLabel = ""; _hatFit = null; _hatFitKey = "";
        var w = _wearing.FirstOrDefault(x => x.SlotName == "Hair");
        if (w == null) return;
        Task.Run(() =>
        {
            List<Vector3>? pts = null;
            try { pts = HatFit.HairPoints(MdlFile.Read(File.ReadAllBytes(w.FullPath)), skipHidden: true); }
            catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the hair {w.Label}"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                HatHair = pts is { Count: > 0 } ? pts : null;
                HatHairLabel = HatHair != null ? w.Label : "";
            });
        });
    }

    /// <summary>How the hat, as it is edited now, sits over that hair. Worked out again only when the hat's edit changed.</summary>
    public HatFit.Fit? HatOverHair()
    {
        if (HatHair == null || Model == null) return null;
        var e = Edit.Whole;
        string key = $"{e.Move}|{e.Rotate}|{e.Scale}|{HatHair.Count}";
        if (key == _hatFitKey) return _hatFit;
        _hatFitKey = key;
        try
        {
            var (xf, _) = GearEditor.WholeXform(Model, e);
            _hatFit = HatFit.Measure(HatFit.Triangles(Model, xf), HatHair);
        }
        catch (Exception ex) { Plugin.Log.Warning(ex, "Tailor: couldn't measure the hat over the hair"); _hatFit = null; }
        return _hatFit;
    }

    // ---------------------------------------------------------------- 0.2.4: pieces from other mods added to this one
    /// <summary>A model whose pieces are being picked: its mod, where it is, its parts, and the ones ticked.</summary>
    public sealed class MergeChoice
    {
        public string ModDir = "", ModName = "", RelPath = "", GamePath = "", Note = "";
        public MdlFile? Model;
        public List<AccessoryMerge.Piece> Pieces = new();
        public readonly HashSet<int> Picked = new();     // Piece index in Pieces
        public bool Hair;                                 // 0.2.29: a hair - its pieces are sections
        public string BodyNote = "";                      // 0.2.43: made for another body than the open piece
    }
    public MergeChoice? MergeFrom;
    public bool MergeBusy;
    public string MergeNote = "";
    public readonly List<string> MergedLabels = new();
    /// <summary>The files the added pieces need (game path -> bytes): saved with the piece, shown in the preview.</summary>
    public readonly Dictionary<string, byte[]> MergeFiles = new(StringComparer.OrdinalIgnoreCase);
    byte[]? _beforeMerge; int _mergeRun;
    readonly Dictionary<string, string> _mergePreview = new(StringComparer.OrdinalIgnoreCase);
    public bool CanMerge => Item != null && AccessoryMerge.CanTake(Item.GamePaths.FirstOrDefault() ?? "");

    /// <summary>Reads a model of another mod (on or off) to pick pieces from.</summary>
    public void LoadMergeFrom(string modDir, string modName, ModModel mm)
    {
        var c = new MergeChoice { ModDir = modDir, ModName = modName, RelPath = mm.RelPath, GamePath = mm.GamePaths.FirstOrDefault() ?? "" };
        // 0.2.95: read and cut into its pieces off the game's frame
        var wait = MergeFrom = new MergeChoice { ModDir = modDir, ModName = modName, RelPath = c.RelPath, GamePath = c.GamePath, Note = "Reading the mod..." };
        string file = Path.Combine(_p.Penumbra.ModDirectory(), modDir, mm.RelPath); bool isGear = IsGear;
        Task.Run(() =>
        {
            Cut(c, file, isGear);
            _p.Framework.RunOnFrameworkThread(() => { if (MergeFrom == wait) MergeFrom = c; });
        });
    }

    static void Cut(MergeChoice c, string file, bool isGear)
    {
        try
        {
            c.Model = MdlFile.Read(File.ReadAllBytes(file));
            c.Hair = AccessoryMerge.IsHair(c.GamePath);
            bool gear = System.Text.RegularExpressions.Regex.IsMatch(c.GamePath.Replace('\\', '/'), @"^chara/equipment/e\d{4}/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            c.Pieces = c.Hair ? HairMashup.Sections(c.Model) : gear && isGear ? ClothMashup.Sections(c.Model) : AccessoryMerge.Pieces(c.Model);
            // 0.2.43: pieces from a mod made for another body type may not line up (no reliable way to tell from the file)
            if (isGear && !c.Hair) c.BodyNote = "If that mod is made for another body type than this one, its pieces may not line up: the Size tab's refit can fix that after.";
            if (c.Pieces.Count == 0) c.Note = "This model has no parts to add.";
        }
        catch (Exception e) { c.Note = "Couldn't read that model: " + e.Message; }
    }

    /// <summary>Adds the ticked pieces to the open piece (each a part of its own), with copies of their materials and the
    /// textures their mod gave them. Shown live; saved with the piece. 0.2.29: hair takes sections of other hairs.</summary>
    public void AddPieces()
    {
        var c = MergeFrom;
        if (Item == null || c?.Model == null || c.Picked.Count == 0 || MergeBusy) return;
        var picked = c.Picked.OrderBy(i => i).Where(i => i < c.Pieces.Count).Select(i => c.Pieces[i]).ToList();
        foreach (var p in picked)
        {
            string nm = p.Name.Length > 0 ? p.Name : p.Label;
            // 0.2.33: an added hair section starts as "front only" when it's bangs or a front lock
            bool front = c.Hair && (nm.Contains("bangs") || nm.Contains("front"));
            PutAdd(new MashAdd { Src = c.Model, SrcFile = Path.Combine(_p.Penumbra.ModDirectory(), c.ModDir, c.RelPath), GamePath = c.GamePath, Mesh = p.Mesh, ModDir = c.ModDir, Tris = p.Tris, Name = $"{nm} ({c.ModName})", Hair = c.Hair, FrontOnly = front,
                                      NoScalp = c.Hair && nm.Contains("bangs", StringComparison.OrdinalIgnoreCase) });
        }
        MergedLabels.Add($"{picked.Count} from {c.ModName}");
        c.Picked.Clear();
        Rebuild($"{picked.Count} piece(s) from {c.ModName}");
    }

    /// <summary>0.2.29, hair mashups: the open hair's own sections (as it was opened), and the ones left out.</summary>
    public List<AccessoryMerge.Piece> MashSections
    {
        get
        {
            var pristine = _beforeMerge ?? Original;
            if (pristine == null || !(IsHair || IsGear)) return new();
            if (!ReferenceEquals(_mashFrom, pristine))
            {
                try { _mashSections = IsHair ? HairMashup.Sections(MdlFile.Read(pristine)) : SectionsOf(pristine); }
                catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't cut the hair into sections"); _mashSections = new(); }
                _mashFrom = pristine;
            }
            return _mashSections;
        }
    }
    /// <summary>An outfit's sections, without the jewellery put on it (that has a list of its own).</summary>
    static List<AccessoryMerge.Piece> SectionsOf(byte[] model) { var m = MdlFile.Read(model); return ClothMashup.Sections(m).Where(p => Jewels.MarkOf(m, p.Mesh).Length == 0).ToList(); }
    List<AccessoryMerge.Piece> _mashSections = new();
    object? _mashFrom;
    System.Threading.Tasks.Task<List<AccessoryMerge.Piece>>? _mashTask;
    object? _mashTaskFrom;

    /// <summary>0.2.63: the sections for the Mashup tab, cut off the game's frame (it took 130 ms on a shoe): false (and
    /// an empty list) until they're ready.</summary>
    public bool TryMashSections(out List<AccessoryMerge.Piece> secs)
    {
        var pristine = _beforeMerge ?? Original;
        if (pristine == null || !(IsHair || IsGear)) { secs = new(); return true; }
        if (ReferenceEquals(_mashFrom, pristine)) { secs = _mashSections; return true; }
        if (_mashTask == null || !ReferenceEquals(_mashTaskFrom, pristine))
        {
            bool hair = IsHair;
            _mashTaskFrom = pristine;
            _mashTask = Task.Run(() => hair ? HairMashup.Sections(MdlFile.Read(pristine)) : SectionsOf(pristine));
        }
        if (!_mashTask.IsCompleted) { secs = new(); return false; }
        if (_mashTask.IsCompletedSuccessfully) { _mashSections = _mashTask.Result; _mashFrom = pristine; }
        else { Plugin.Log.Warning(_mashTask.Exception!, "Tailor: couldn't cut the piece into sections"); _mashSections = new(); _mashFrom = pristine; }
        _mashTask = null;
        secs = _mashSections;
        return true;
    }
    public readonly HashSet<int> MashOff = new();
    /// <summary>0.2.40: hair made into a mashup here (sections left out, added or cut): saving it makes a new mod.</summary>
    // 0.2.47: another part of this piece as a weights donor ("part:N"), read from the piece being edited, cached
    readonly Dictionary<(byte[] model, int part), BodySurface> _partDonors = new();
    Dictionary<string, Donor>? WithParts(Dictionary<string, Donor>? donors, byte[]? bytes) => WithParts(donors, bytes, Edit, _beforeMerge, OwnPartCount);

    /// <summary>0.2.63: the same, from values taken on the game's frame - so it can run in the background (on a
    /// 100,000-point shoe, the shapes Fit onto rests on took 110 ms).</summary>
    Dictionary<string, Donor>? WithParts(Dictionary<string, Donor>? donors, byte[]? bytes, EditSettings edit, byte[]? beforeMerge, int ownCount)
    {
        if (bytes == null) return donors;
        var wanted = edit.Meshes.Values.SelectMany(e => new[] { e.Follow, e.FitOnto }).Append(edit.Whole.Follow)
                         .Concat(edit.Strokes.Where(k => k.Kind == StrokeKind.CopySkin).Select(k => k.Against)).Where(f => Follow.PartOf(f) >= 0 || f == Follow.Piece || f == Follow.Added).Distinct().ToList();
        if (wanted.Contains(Follow.Piece) || wanted.Contains(Follow.Added)) { wanted.Add(Follow.PieceShell); if (!wanted.Contains(Follow.Piece)) wanted.Add(Follow.Piece); }
        if (wanted.Count == 0) return donors;
        var res = donors != null ? new Dictionary<string, Donor>(donors) : new Dictionary<string, Donor>();
        MdlFile? m = null;
        foreach (var w in wanted)
        {
            int pn = Follow.PartOf(w);
            // "piece": all of this piece's own parts as its mod made them (before anything was added to it)
            var src = w is Follow.Piece or Follow.PieceShell ? (beforeMerge ?? bytes) : bytes;
            int ownN = w == Follow.Added ? ownCount : 0;
            var key = (src, w == Follow.PieceShell ? -2 : w == Follow.Added ? -3 : pn);
            BodySurface? surf;
            lock (_partDonors) _partDonors.TryGetValue(key, out surf);
            if (surf == null)
            {
                try
                {
                    var sm = w is Follow.Piece or Follow.PieceShell ? MdlFile.Read(src) : (m ??= MdlFile.Read(bytes));
                    if (w == Follow.PieceShell) surf = BodySurface.Shell(sm, (_, _, _) => true);
                    else
                    {
                        surf = new BodySurface();
                        surf.Add(sm, pn >= 0 ? $"part {pn + 1}" : "this piece", (slot, _, _) => w == Follow.Added ? slot >= ownN : pn < 0 || slot == pn);
                        surf.Build();
                    }
                }
                catch { continue; }
                lock (_partDonors) { if (_partDonors.Count > 8) _partDonors.Clear(); _partDonors[key] = surf; }
            }
            res[w] = new Donor { Surface = surf, Label = pn >= 0 ? $"part {pn + 1}" : "this piece" };
        }
        return res;
    }

    public bool IsMashup => (IsHair || IsGear) && (_merged.Any(a => !a.Picked && !a.IsPiercing) || MashOff.Count > 0 || MashCuts.Count > 0);
    /// <summary>0.2.43: clothing (chara/equipment): it takes body-area sections, and makes mashups like hair.</summary>
    public bool IsGear => Item != null && System.Text.RegularExpressions.Regex.IsMatch((Item.GamePaths.FirstOrDefault() ?? "").Replace('\\', '/'), @"^chara/equipment/e\d{4}/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    // ------------------------------------------------------------------ 0.2.38: Select - strands picked in the body view
    /// <summary>Picked triangles, by part (LOD 0 number of this piece's own parts).</summary>
    public readonly Dictionary<int, HashSet<int>> Selected = new();
    /// <summary>Points of the picked triangles, by part (for drawing them).</summary>
    public readonly Dictionary<int, HashSet<int>> SelectedPoints = new();
    public int SelectedCount => Selected.Values.Sum(x => x.Count);
    public int SelectVersion;
    /// <summary>A part the window should pick next (after Make it a part), -1 = none.</summary>
    public int PickNext = -1;
    public string SelectNote = "";
    /// <summary>How many parts the piece had as opened. 0.2.63: kept (it read the whole model each time, every frame).</summary>
    public int OwnPartCount
    {
        get
        {
            var pr = _beforeMerge ?? Original;
            if (pr == null) return 0;
            if (!ReferenceEquals(pr, _ownCountFrom)) { _ownCount = MdlFile.Read(pr).LodMeshes(0).Count(); _ownCountFrom = pr; }
            return _ownCount;
        }
    }
    int _ownCount; object? _ownCountFrom;
    /// <summary>Adds (or with remove, takes away) the strand at a point, or what's within radius of it.</summary>
    public void SelectAt(int part, int vertex, float radius, bool remove)
    {
        var pristine = _beforeMerge ?? Original;
        if (pristine == null || Model == null) return;
        var lm = Model.LodMeshes(0).ToList();
        if (part < 0 || part >= lm.Count) return;
        // 0.2.65: on an added section too (they come out of it as one of their own); not on a section of this piece moved on its own
        if (IsEarCover(part)) { SelectNote = "That's an ear cover: it's made again from this hair, so its strands can't be picked. Change it under Ear holes on the Mashup tab."; return; }
        if (part >= OwnPartCount && !_merged.Any(x => x.Part == part && !x.Own))
        { SelectNote = "That section was made a part of its own: untick Move on its own to pick strands in it."; return; }
        var tris = HairMashup.PieceAt(Model, lm[part], vertex, radius);
        if (tris.Count == 0) return;
        if (!Selected.TryGetValue(part, out var set)) Selected[part] = set = new HashSet<int>();
        if (remove) set.ExceptWith(tris); else set.UnionWith(tris);
        var idx = Model.ReadIndices(lm[part]);
        var pts = new HashSet<int>();
        foreach (int t in set) for (int c = 0; c < 3 && 3 * t + c < idx.Length; c++) pts.Add(idx[3 * t + c]);
        SelectedPoints[part] = pts;
        if (set.Count == 0) { Selected.Remove(part); SelectedPoints.Remove(part); }
        SelectNote = ""; SelectVersion++;
    }
    public void ClearSelection() { Selected.Clear(); SelectedPoints.Clear(); SelectNote = ""; SelectVersion++; }
    /// <summary>The picked strands become a part of their own (one per part they came from): the gizmo, Move / Turn / Size
    /// and every brush with "Only the picked part" then work on just them.</summary>
    public void MakeSelectedAPart()
    {
        var pristine = _beforeMerge ?? Original;
        if (pristine == null || Item == null || Selected.Count == 0) return;
        var src = MdlFile.Read(pristine);
        var lm = src.LodMeshes(0).ToList();
        int n = _merged.Count(a => a.Picked);
        foreach (var (part, tris) in Selected.OrderBy(k => k.Key))
        {
            if (tris.Count == 0) continue;
            if (part >= lm.Count)
            {
                // 0.2.65: strands picked on an ADDED section: they come out of it as an added section of their own
                var a = _merged.FirstOrDefault(x => x.Part == part && !x.Own);
                if (a == null) continue;
                // the triangles as they went in, in order (the merge skips ones with two corners on one point)
                var sidx = a.Src.ReadIndices(a.Mesh);
                var kept = (a.KeptTris ?? Enumerable.Range(0, sidx.Length / 3).ToArray())
                           .Where(t => 3 * t + 2 < sidx.Length && sidx[3 * t] != sidx[3 * t + 1] && sidx[3 * t + 1] != sidx[3 * t + 2] && sidx[3 * t] != sidx[3 * t + 2]).ToArray();
                var src2 = tris.Where(t => t >= 0 && t < kept.Length).Select(t => kept[t]).ToHashSet();
                if (src2.Count == 0) continue;
                var rest = (a.Tris ?? Enumerable.Range(0, a.Src.ReadIndices(a.Mesh).Length / 3).ToArray()).Where(t => !src2.Contains(t)).ToArray();
                a.Tris = rest;
                PutAdd(new MashAdd { Src = a.Src, SrcFile = a.SrcFile, GamePath = a.GamePath, Mesh = a.Mesh, ModDir = a.ModDir, Hair = a.Hair,
                                          Tris = src2.OrderBy(t => t).ToArray(), Name = $"Picked {++n} (from {a.Name})", PickedFrom = a.Name });
                continue;
            }
            PutAdd(new MashAdd { Src = src, GamePath = Item.GamePaths.FirstOrDefault() ?? "", Mesh = lm[part], ModDir = Item.ModDir,
                                      Tris = tris.OrderBy(t => t).ToArray(), Name = $"Picked {++n} (from part {part + 1})", Hair = IsHair, Picked = true });
        }
        _pickLast = true;
        ClearSelection();
        Rebuild("made a part of its own");
    }
    bool _pickLast;
    public IEnumerable<MashAdd> PickedParts => _merged.Where(a => a.Picked || a.PickedFrom.Length > 0);
    /// <summary>Puts picked strands back into the part they came from.</summary>
    public void PutPickedBack(MashAdd a)
    {
        if (!_merged.Remove(a)) return;
        // 0.2.65: picked from an added section: its strands go back into it
        if (a.PickedFrom.Length > 0 && _merged.FirstOrDefault(x => x.Name == a.PickedFrom && ReferenceEquals(x.Src, a.Src) && x.Mesh == a.Mesh) is { Tris: not null } from)
            from.Tris = from.Tris.Concat(a.Tris ?? Array.Empty<int>()).Distinct().OrderBy(t => t).ToArray();
        Rebuild("put back");
    }
    /// <summary>0.2.37: pieces cut away in the body view (any hair in the mashup, its own or added).</summary>
    public readonly List<HairMashup.CutMark> MashCuts = new();
    public void AddCut(HairMashup.CutMark mark, bool mirror)
    {
        _cutRedo.Clear();
        MashCuts.Add(mark);
        if (mirror && MathF.Abs(mark.At.X) > 0.005f) MashCuts.Add(mark.Mirrored());
        Rebuild("cut");
    }
    readonly List<HairMashup.CutMark> _cutRedo = new();   // 0.2.72: cuts taken back, for Redo
    public int CutRedoCount => _cutRedo.Count;
    public void UndoCut() { if (MashCuts.Count == 0) return; _cutRedo.Add(MashCuts[^1]); MashCuts.RemoveAt(MashCuts.Count - 1); Rebuild("cut undone"); }
    public void RedoCut() { if (_cutRedo.Count == 0) return; MashCuts.Add(_cutRedo[^1]); _cutRedo.RemoveAt(_cutRedo.Count - 1); Rebuild("cut put back"); }
    public void ClearCuts() { if (MashCuts.Count == 0) return; MashCuts.Clear(); Rebuild("cuts cleared"); }
    /// <summary>A section added from another hair, with its trims (0.2.33).</summary>
    public sealed class MashAdd
    {
        public MdlFile Src = null!; public string GamePath = "", ModDir = "", Name = ""; public int Mesh; public int[]? Tris;
        public string SrcFile = "";                // 0.2.41: the model it came from on disk ("" = this piece as opened), for projects
        public bool Hair, FrontOnly, ShortOnly, NoScalp, SideOnly;
        public int Kept = -1, All = -1;            // triangles after the trims, of the section's own
        public int Section = -1;                   // 0.2.35: this hair's own section, made a part of its own (Move on its own)
        public bool Picked;                        // 0.2.38: strands picked with Select, made a part of their own (Tris of Mesh)
        public string PickedFrom = "";             // 0.2.65: picked out of an ADDED section (its name): an added section itself
        public bool OwnLook;                       // 0.2.66: an added hair section keeps its own material (default: the base hair's)
        public bool OnBaseBones;                   // 0.2.67: rides this hair's bones (default: brings the ones it came with)
        public bool Sway; public float SwayMuch = 1f; public string SwaySays = "";      // 0.3.0: made to sway on bones of its own (AddedSway)
        public bool Match; public float MatchShade = 1f, MatchHigh = 1f; public string MatchSays = "";      // 0.3.0: its own look, matched to this hair's (HairLook)
        public string Brings = "";                 // 0.2.67: the skeletons it brought ("h0150"), "" = none / on this hair's
        public int[]? KeptTris;                    // 0.2.65: the source triangles it went in with, in order (null = all of the mesh)
        public string Piercing = "";               // 0.2.78: one of Neolithe's piercings (Piercings.Kind.Key)
        // 0.4.0: a whole piece of jewellery (its mark's number, over 0): all its parts, and its spot and look, or (your own) what it is and where it was put
        public int Jewel; public IReadOnlyList<Piercings.Bits> Bits = Array.Empty<Piercings.Bits>(); public string Spot = "", Look = "", ModName = "", PieceName = "", SwitchName = ""; public System.Numerics.Matrix4x4? Place;
        public bool Group;                         // 0.4.4: one of the body's groups, whole: one mark for all its single pieces (their places are with the Bits)
        public string LookName = ""; public IReadOnlyList<(string look, string[] materials)>? Others;      // what to say when there's no room for it
        public string[] Tags = Array.Empty<string>();      // 0.4.2: the outfit's own names on the piece it stands in for (its maker's switches)
        public int WasLead = -1;                   // the part a saved piece was, which this is in another look
        public bool IsPiercing => Piercing.Length > 0 || Jewel > 0;
        /// <summary>How many parts of the model it is, side by side from Part on.</summary>
        public int PartsWide => Jewel > 0 ? Math.Max(1, Bits.Count) : 1;
        public Action KeepJewel() { var (src, file, gp, dir, mesh, tris, bits, spot, look, name, place, part) = (Src, SrcFile, GamePath, ModDir, Mesh, Tris, Bits, Spot, Look, Name, Place, Part); return () => (Src, SrcFile, GamePath, ModDir, Mesh, Tris, Bits, Spot, Look, Name, Place, Part) = (src, file, gp, dir, mesh, tris, bits, spot, look, name, place, part); }
        public EditSettings? Later;                // 0.3.2: its file was missing until now: what was done to it, for once it has its number
        public bool NewSwitch;                     // just added: it gets its switch when it's on
        public bool Cover;                         // 0.3.0: an ear hole's cover, made from this hair again each time (never in _merged)
        public bool Own => Section >= 0 || Picked || Cover;
        public int Part = -1;                      // the part it is now (LOD 0 number), -1 = not added
    }
    readonly List<MashAdd> _merged = new();
    public IReadOnlyList<MashAdd> MashAddedList => _merged;
    public IReadOnlyList<string> MashAdded => _merged.Where(x => !x.Own && !x.IsPiercing).Select(x => x.Name).ToList();
    /// <summary>A trim of an added section changed.</summary>
    public void SetTrim(MashAdd a, bool frontOnly, bool shortOnly, bool noScalp, bool sideOnly = false)
    {
        if (a.FrontOnly == frontOnly && a.ShortOnly == shortOnly && a.NoScalp == noScalp && a.SideOnly == sideOnly) return;
        a.FrontOnly = frontOnly; a.ShortOnly = shortOnly; a.NoScalp = noScalp; a.SideOnly = sideOnly;
        Rebuild(frontOnly || shortOnly || noScalp || sideOnly ? "trimmed" : "trims off");
    }
    /// <summary>0.2.66: an added hair section in its own look (its own material and textures) or the base hair's.</summary>
    public void SetOwnLook(MashAdd a, bool own) { if (a.OwnLook == own) return; a.OwnLook = own; Rebuild(own ? "its own look" : "the hair's look"); }
    /// <summary>0.2.67: an added hair section on the bones it came with (its own sway) or on this hair's.</summary>
    public void SetOnBaseBones(MashAdd a, bool onBase) { if (a.OnBaseBones == onBase) return; a.OnBaseBones = onBase; Rebuild(onBase ? "on this hair's bones" : "on its own bones"); }
    /// <summary>0.2.90: the bones the added sections bring, joined onto whatever this hair is on (its own bones, or new ones).</summary>
    MashBones? _mash;
    HashSet<string>? _mashNames;

    /// <summary>Game thread: what finishes a hair's files with the added sections' bones (that part: any thread); null when the hair's
    /// place in the game isn't known. It gets the files the hair under them needs (null: its own skeleton).</summary>
    Func<MashBones, HairBoneFiles?, HairBoneFiles>? MashJoin()
    {
        if (!IsHair || Item is not { } item) return null;
        int set = Est.HairSetOf(item.GamePaths);
        string race = Rig?.Race is { Length: > 0 } rr ? rr : System.Text.RegularExpressions.Regex.Match(item.GamePaths.FirstOrDefault() ?? "", @"c\d{4}").Value;
        if (set <= 0 || Est.Names(race) == null) return null;
        string root = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        int own = OwnHairSkel; bool worn = Wearing(item);
        string sk = own > 0 ? Est.SkeletonPath(race, own) : "", ph = own > 0 ? Est.PhysicsPath(race, own) : "";
        string skFile = SrcFile(sk), phFile = SrcFile(ph); var was = Was;
        (byte[]?, byte[]?) Read(int n)
        {
            if (n > 0) { string a = Est.SkeletonPath(race, n), b = Est.PhysicsPath(race, n); return (_src.GetValueOrDefault(a) ?? ReadGameFile("", a), _src.GetValueOrDefault(b) ?? ReadGameFile("", b)); }
            if (own > 0 && worn) return (Src(skFile, sk), Src(phFile, ph));
            // a hair you aren't wearing (or whose bones aren't read yet): as its mod has it
            var mod = was ?? HairWas.AsIs(root);
            int k = mod.Options.HairEst(race, set) ?? (ReadGameFile("", Est.HairPath) is { } t && Est.Read(t).TryGetValue((set, int.Parse(race[1..])), out int g) ? g : 0);
            if (k <= 0) return (null, null);
            string s2 = Est.SkeletonPath(race, k), p2 = Est.PhysicsPath(race, k);
            return (ReadGameFile(mod.FileFor(s2), s2), ReadGameFile(mod.FileFor(p2), p2));
        }
        return (mash, f) => mash.Finish(f, race, set, Read);
    }
    /// <summary>Takes one added section out again.</summary>
    public void RemoveAdded(MashAdd a)
    {
        if (!_merged.Remove(a)) return;
        Rebuild("taken out");
    }
    public string MashNote = "";

    /// <summary>0.2.34: the hairstyle the open hair is for (from its game path), or -1 when it isn't a hair.</summary>
    public int HairSet
    {
        get
        {
            var m = System.Text.RegularExpressions.Regex.Match((Item?.GamePaths.FirstOrDefault() ?? "").Replace('\\', '/'), @"/obj/hair/h(\d{4})/");
            return IsHair && m.Success ? int.Parse(m.Groups[1].Value) : -1;
        }
    }
    public string WearNote = "";
    /// <summary>Wears the open hair's hairstyle for now, so it shows on the character (opened from any mod, or a mashup).</summary>
    public void WearOpenHair()
    {
        int h = HairSet;
        if (h < 0) return;
        WearNote = _p.Glamourer.Wear(h, out var err) ? $"Wearing hairstyle {h} while it's open. Closing the piece puts your hair back." : err;
        if (err.Length == 0) { _p.Penumbra.RedrawPlayer(); ReadWornSoon(); }
    }
    public void PutHairBack() { _p.Glamourer.PutBack(); WearNote = "Your hair is back as it was."; ReadWornSoon(); }

    /// <summary>0.2.35: this hair's own sections that are parts of their own (moved, turned and sized like any part).</summary>
    public bool SectionOnItsOwn(int i) => _merged.Any(a => a.Section == i);
    public int SectionPart(int i) => _merged.FirstOrDefault(a => a.Section == i)?.Part ?? -1;
    public void SetSectionOnItsOwn(int i, bool on)
    {
        var secs = MashSections;
        if (i < 0 || i >= secs.Count || Item == null) return;
        var had = _merged.FirstOrDefault(a => a.Section == i);
        if (on == (had != null)) return;
        if (on)
        {
            var pristine = _beforeMerge ?? Original;
            if (pristine == null) return;
            var sc = secs[i];
            PutAdd(new MashAdd { Src = MdlFile.Read(pristine), GamePath = Item.GamePaths.FirstOrDefault() ?? "", Mesh = sc.Mesh, ModDir = Item.ModDir,
                                      Tris = sc.Tris, Name = sc.Name, Hair = true, Section = i });
        }
        else _merged.Remove(had!);
        Rebuild(on ? "made a part of its own" : "back in the hair");
    }

    /// <summary>Leaves an own section out (or puts it back).</summary>
    public void SetSectionKept(int i, bool keep)
    {
        if (keep ? !MashOff.Remove(i) : !MashOff.Add(i)) return;
        Rebuild(keep ? "put back" : "left out");
    }

    /// <summary>0.2.78: the added parts by number, as the settings have them (null: an opened project's, whose settings have them already).</summary>
    Dictionary<int, MashAdd>? _partsNow = new();
    /// <summary>The added sections that are parts, in their order.</summary>
    List<MashAdd> Parts() => _merged.Where(a => !a.Own || !MashOff.Contains(a.Section)).ToList();
    List<MashAdd>? _planned;                       // 0.3.2: the ones a project's settings were numbered for, until they're on the piece
    readonly List<AwayAdd> _away = new();          // 0.3.2: the project's sections whose file isn't in the mods now
    string _pickedNote = "";
    /// <summary>The open piece made again from how it was opened: its own sections that are left out folded away, then every
    /// added piece appended (the same order each time, so parts keep their numbers and their edits).</summary>
    void Rebuild(string what)
    {
        var item = Item;
        var pristine = _beforeMerge ?? Original;
        if (item == null || pristine == null) return;
        string gp = item.GamePaths.FirstOrDefault() ?? "";
        string modDirAll = _p.Penumbra.ModDirectory();
        var adds = Parts(); var offJewels = new HashSet<int>();
        var off = MashOff.Concat(adds.Where(a => a.Section >= 0).Select(a => a.Section)).Distinct().Where(i => i >= 0 && i < MashSections.Count).Select(i => MashSections[i]).ToList();
        // 0.2.38: picked strands come out of their own part (and go back in as a part of their own)
        foreach (var a in adds.Where(a => a.Picked && a.Tris != null)) off.Add(new AccessoryMerge.Piece(a.Mesh, "", a.Tris!.Length, Array.Empty<string>()) { Tris = a.Tris });
        int leftOut = MashOff.Count;
        // 0.4.0: jewellery an earlier save put on, taken off (or on again in another look)
        foreach (var j in SavedJewels.Where(j => JewelsOff.Contains(j.Mark))) offJewels.UnionWith(j.Parts);
        string tag = _tag, shapeFile = FitsShape is { } fitsNow ? FileOfShape(fitsNow) : "";
        var flags = adds.Select(a => (a.FrontOnly, a.ShortOnly, a.NoScalp, a.SideOnly)).ToList();
        var fromAdd = new List<int>();
        bool hair = IsHair;
        int ownParts = MdlFile.Read(pristine).LodMeshes(0).Count();
        var cuts = MashCuts.ToList();
        var froms = new List<AccessoryMerge.From>();
        // 0.2.67: added hair brings the bones it came with. 0.2.90: from the skeleton its own mod loads, under names of their own
        bool Self(MashAdd a) => a.ModDir == item.ModDir && a.GamePath == gp && a.SrcFile.Length == 0;
        bool Brings(MashAdd a) => hair && a.Hair && !a.Own && !a.OnBaseBones && !Self(a) && !Sways(a);
        var sway = adds.Where(a => hair && a.Hair && !a.Own && a.Sway).ToDictionary(a => a, a => a.SwayMuch); bool Sways(MashAdd a) => sway.ContainsKey(a);      // 0.3.0: made to sway on bones made for it
        string rigRace = Rig?.Race ?? "";
        var mash = new MashBones(MdlFile.Read(pristine).BoneNames);
        var join = adds.Any(Brings) || sway.Count > 0 ? MashJoin() : null; var swayRig = Rig; string swayRace = rigRace; var swaySays = new Dictionary<MashAdd, string>();
        var match = adds.Where(a => hair && a.Hair && !a.Own && a.OwnLook && a.Match).ToDictionary(a => a, a => (a.MatchShade, a.MatchHigh)); var matchSays = new Dictionary<MashAdd, string>();
        var brought = new Dictionary<MashAdd, (string says, bool all)>();
        var packs = _sizesPacks.Select(p => p.Dir).ToList(); var packPicks = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase);
        if (adds.Any(a => a.IsPiercing) && _p.Penumbra.PlayerCollection() is { } pc) foreach (var d in packs.Concat(adds.Where(a => a.IsPiercing).Select(a => a.ModDir)).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)) if (_p.Penumbra.ModSettings(pc.id, d) is { } ms) packPicks[d] = ms.choices;
        MergeBusy = true; MergeNote = "Making it..."; int run = _openRun;
        var ear = hair && Ear.On ? Ear.Clone() : null; var earRig = Rig; EarCover.Result? eared = null; var stop = NewExtras();     // 0.3.0: Stop, or closing the piece, ends the new steps
        Task.Run(() =>
        {
            AccessoryMerge.Result? r = null; byte[]? start = null; string err = "";
            byte[]? made = null; MdlFile? newModel = null; bool same = false, stopped = false; int[] sides = Array.Empty<int>();
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase); Dictionary<string, string> shown = new();
            try
            {
                start = pristine;
                // 0.2.33: each added section with its trims (measured from its own hair's head)
                var heads = new Dictionary<MdlFile, System.Numerics.Vector3>();
                var mainOf = new Dictionary<MdlFile, string>();
                string baseMat = hair ? AccessoryMerge.MainMaterial(MdlFile.Read(pristine)) : "";
                froms = new List<AccessoryMerge.From>();
                for (int i = 0; i < adds.Count; i++)
                {
                    var a = adds[i];
                    int[]? tris = a.Tris;
                    if (a.Jewel > 0)
                    {
                        a.All = a.Kept = -1; a.Part = -1; a.KeptTris = null;
                        foreach (var b in a.Bits) { froms.Add(new AccessoryMerge.From(a.Src, a.GamePath, b.Mesh, a.ModDir) { Tris = b.Tris, Attributes = Jewels.Names(Jewels.Mark(tag, a.Jewel, a.Group), a.Tags), Place = b.Place ?? a.Place, Whole = i + 1, Name = a.Name.Replace("Piercing: ", ""), Look = a.LookName, Others = a.Others }); fromAdd.Add(i); }
                        continue;
                    }
                    if (a.Hair && !a.Own && tris != null && (flags[i].FrontOnly || flags[i].ShortOnly || flags[i].NoScalp || flags[i].SideOnly))
                    {
                        if (!heads.TryGetValue(a.Src, out var h)) heads[a.Src] = h = HairMashup.HeadOf(a.Src);
                        tris = HairMashup.Trim(a.Src, a.Mesh, tris, flags[i].FrontOnly, flags[i].ShortOnly, h, flags[i].NoScalp, flags[i].SideOnly);
                    }
                    if (cuts.Count > 0)
                    {
                        var cut = HairMashup.CutTris(a.Src, a.Mesh, tris, cuts);
                        if (cut.Count > 0) tris = (tris ?? Enumerable.Range(0, a.Src.ReadIndices(a.Mesh).Length / 3).ToArray()).Where(t => !cut.Contains(t)).ToArray();
                    }
                    a.All = a.Tris?.Length ?? -1; a.Kept = tris?.Length ?? -1; a.Part = -1;
                    a.KeptTris = tris?.OrderBy(t => t).ToArray();      // the merge keeps them in this order
                    if (tris != null && tris.Length == 0) continue;           // trimmed away completely
                    // 0.2.66: added hair in the base hair's look - its hair (its model's main material) wears the base hair's
                    // main material; clips and other bits keep their own
                    string? use = null;
                    if (hair && a.Hair && !a.Own && !a.OwnLook && baseMat.Length > 0)
                    {
                        var me = a.Src.Meshes[a.Mesh];
                        string srcMat = me.MaterialIndex < a.Src.MaterialNames.Count ? a.Src.MaterialNames[me.MaterialIndex] : "";
                        if (!mainOf.TryGetValue(a.Src, out var srcMain)) mainOf[a.Src] = srcMain = AccessoryMerge.MainMaterial(a.Src);
                        if (srcMat.Length > 0 && srcMat == srcMain) use = baseMat;
                    }
                    froms.Add(new AccessoryMerge.From(a.Src, a.GamePath, a.Mesh, a.ModDir) { Tris = tris, Own = a.Own, UseMaterial = use });
                    fromAdd.Add(i);
                }
                // 0.2.37: cuts on this hair's own sections (the ones still on it)
                if (cuts.Count > 0)
                {
                    var pm = MdlFile.Read(pristine);
                    foreach (int mi in pm.LodMeshes(0))
                    {
                        var cut = HairMashup.CutTris(pm, mi, null, cuts);
                        if (cut.Count > 0) off.Add(new AccessoryMerge.Piece(mi, "", cut.Count, Array.Empty<string>()) { Tris = cut.ToArray() });
                    }
                }
                if (offJewels.Count > 0) { var pm = MdlFile.Read(pristine); var lod = pm.LodMeshes(0).ToList(); foreach (int k in offJewels.Where(k => k < lod.Count)) off.Add(new AccessoryMerge.Piece(lod[k], "", 0, Array.Empty<string>()) { Tris = Enumerable.Range(0, (int)pm.Meshes[lod[k]].IndexCount / 3).ToArray() }); }
                if (off.Count > 0) { var m = MdlFile.Read(pristine); HairMashup.LeaveOut(m, off); start = m.Write(); }
                if (froms.Count > 0)
                {
                    var opts = new Dictionary<string, ModOptions>(StringComparer.OrdinalIgnoreCase);
                    ModOptions Opts(string dir) { if (!opts.TryGetValue(dir, out var o)) opts[dir] = o = new ModOptions(Path.Combine(modDirAll, dir)); return o; }
                    byte[]? Game(string p) { try { return Plugin.Data.GetFile(p)?.Data; } catch { return null; } }
                    (byte[]?, bool) Get(string dir, string path)
                    {
                        if (Opts(dir).FileFor(path) is { } rel && File.Exists(Path.Combine(modDirAll, dir, rel))) return (File.ReadAllBytes(Path.Combine(modDirAll, dir, rel)), true);
                        return (Game(path), false);
                    }
                    var target = MdlFile.Read(start);
                    var homes = AccessoryMerge.Homes(target, gp, p => Opts(item.ModDir).FileFor(p) != null || (Game(p) != null));
                    if (join != null)
                        try
                        {
                            // each hair's bones, for what of it goes in (a hair with several sections: one set of bones)
                            foreach (var g in Enumerable.Range(0, froms.Count).Where(j => Brings(adds[fromAdd[j]])).GroupBy(j => (adds[fromAdd[j]].Src, adds[fromAdd[j]].ModDir)).ToList())
                            {
                                var a0 = adds[fromAdd[g.First()]]; string dir = Path.Combine(modDirAll, a0.ModDir);
                                var rides = g.ToDictionary(j => j, j => MashBones.Rides(froms[j].Model, froms[j].Mesh, froms[j].Tris).Where(n => HairRig.ExParts(n) != null).ToHashSet(StringComparer.Ordinal));
                                var all = rides.Values.SelectMany(x => x).ToHashSet(StringComparer.Ordinal);
                                if (all.Count == 0) continue;
                                string rel = a0.SrcFile.Length > 0 ? Path.GetRelativePath(dir, a0.SrcFile) : "";
                                var names = mash.Add(all, MashBones.KitsOf(Opts(a0.ModDir), dir, rel, a0.GamePath, rigRace, all, Game));
                                if (names.Count < all.Count) Plugin.Log.Information($"Tailor: {a0.Name}: {string.Join(", ", all.Where(n => !names.ContainsKey(n)))} aren't in any skeleton of its mod or the game's");
                                if (names.Count == 0) continue;
                                var model = MashBones.Renamed(a0.Src, names);
                                foreach (int j in g)
                                {
                                    froms[j] = froms[j] with { Model = model };
                                    string says = string.Join(", ", rides[j].Where(names.ContainsKey).Select(n => "h" + HairRig.ExParts(n)!.Value.num).Distinct().OrderBy(x => x));
                                    if (says.Length > 0) brought[adds[fromAdd[j]]] = (says, rides[j].All(names.ContainsKey));
                                }
                            }
                            if (mash.Any) join(mash, null);      // it can be made
                        }
                        catch (Exception e)
                        {
                            Plugin.Log.Warning(e, "Tailor: the added hair's own bones couldn't be brought - it rides this hair's");
                            mash = new MashBones(Array.Empty<string>()); brought.Clear();
                            for (int j = 0; j < froms.Count; j++) froms[j] = froms[j] with { Model = adds[fromAdd[j]].Src };
                        }
                    if (sway.Count > 0) MakeSway(adds, froms, fromAdd, sway, swayRig, swayRace, join, ref mash, brought, swaySays, stop);
                    r = AccessoryMerge.Merge(start, gp, froms, Get, homes);
                    if (adds.Any(a => a.Jewel > 0)) r.Model = Riding(r.Model, shapeFile);
                    if (match.Count > 0) MatchLooks(r, gp, item.ModDir, adds, fromAdd, match, Get, matchSays, stop);
                }
                // 0.3.0: the ear holes covered, from the hair as it is with everything above done
                if (ear != null) ExtraStep = "Covering the ear holes...";
                if (ear != null) start = WithEarCover(r?.Model ?? start, gp, item.ModDir, ear, earRig, stop, out eared, out sides);
                stop.ThrowIfCancellationRequested();
                // 0.2.95: the new model taken apart and its preview files written here, not on the game's frame
                same = off.Count == 0 && froms.Count == 0 && sides.Length == 0;
                made = same ? pristine : sides.Length > 0 ? start : r?.Model ?? start;
                newModel = MdlFile.Read(made);
                if (r != null) foreach (var (g, b) in r.Files) files[g] = b;
                if (adds.Any(a => a.IsPiercing)) foreach (var (g, b) in PierceLook(adds, modDirAll, packs, packPicks)) files.TryAdd(g, b);
                shown = WriteMergePreview(files);
            }
            catch (OperationCanceledException) { stopped = true; err = "stopped"; }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't make the mashup"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                MergeBusy = false;
                if (Item != item || _openRun != run) return;
                if (start == null || newModel == null || made == null || (froms.Count > 0 && r == null)) 
                {
                    MergeNote = "Not changed" + (err.Length > 0 ? ": " + err : "."); ExtraStep = ""; if (stopped) ExtrasStopped();
                    else if (IsGear && !_hold.Open) { (_made.Now ?? new Choices(null)).PutBack(this); PiercingNote = adds.Any(a => a.IsPiercing) ? MergeNote : PiercingNote; }
                    PartsAgain();
                    if (_hold.Open) MergeNote = ProjectNote = _hold.Said(stopped, stopped ? "" : err, hair); return;
                }
                // 0.4.0: a piece that doesn't fit any more: everything stays as it was, and the window says what's full (a project puts on what fits)
                if (r is { Refused.Count: > 0 } && !_hold.Open) { ExtraStep = ""; (_made.Now ?? new Choices(null)).PutBack(this); PartsAgain(); PiercingNote = JewelNote = string.Join(" ", r.Notes.Distinct()); PiercingSays = ""; MergeNote = "Not changed."; return; }
                ExtrasDone();
                var covers = CoversIn(sides, ownParts + (r?.NewMeshes.Count ?? 0)); var placed = adds.Concat(covers).ToList();
                int ownNow = adds.Count(a => a.Own && a.Part >= 0);
                Original = made;
                _beforeMerge = same ? null : pristine;
                Model = newModel;
                FreshCache();
                MergeFiles.Clear();
                foreach (var (g, b) in files) MergeFiles[g] = b;
                _mergePreview.Clear();
                foreach (var (g, f) in shown) _mergePreview[g] = f;
                ClearMergePreview(shown);
                ClearSelection();
                // added hair: its weights on the other hair's bones go onto this hair's (Moved), unless set already
                int parts = Model.LodMeshes(0).Count();
                // 0.2.35: which part each one is now (this hair's own sections keep their own weights)
                if (r != null) for (int j = 0; j < r.NewFrom.Count && j < r.NewMeshes.Count; j++) if (adds[fromAdd[r.NewFrom[j]]] is { Part: < 0 } first) first.Part = ownParts + j;      // (a piece of jewellery: its first)
                // 0.2.78: an added part was taken out: the others' settings and switches go along to their new numbers
                int Now(int n) => n < ownParts ? n : _partsNow!.TryGetValue(n, out var a) && placed.Contains(a) ? a.Part : -1;
                if (_partsNow != null) { Edit.Renumber(Now); Moves.Renumber(Now); }
                // 0.3.2: a project's settings have its parts' numbers; sections changed before it could be put back: they follow
                else if (_planned != null && !_planned.SequenceEqual(adds)) { var to = PutBack.Numbers(ownParts, _planned, adds.Where(a => a.Part >= 0).OrderBy(a => a.Part).ToList(), a => a.PartsWide); Edit.Renumber(to); Moves.Renumber(to); }
                _planned = null; _partsNow = placed.Where(a => a.Part >= 0).ToDictionary(a => a.Part);
                foreach (var a in adds.Where(a => a.Later != null && a.Part >= 0)) { PutBack.Onto(Edit, a.Later!, a.Part); a.Later = null; }
                if (hair) for (int k = ownParts; k < parts; k++)
                    if (!Edit.Meshes.ContainsKey(k) && !placed.Any(a => a.Own && a.Part == k)) Edit.Meshes[k] = new MeshEdit { Source = HairSource.Moved };
                // 0.2.67: added hair that brought its own bones keeps its own weights on them; the rest goes onto this hair's
                _mash = mash.Any ? mash : null; _mashNames = _mash?.Names();
                foreach (var a in adds.Where(a => !a.Own && a.Part >= 0))
                {
                    // 0.2.68: strands copied from this hair itself ride its bones as they are
                    bool self = Self(a), all = brought.TryGetValue(a, out var bs) && bs.all;
                    a.Brings = self ? "this hair's" : bs.says ?? "";
                    if (hair && Edit.Meshes.TryGetValue(a.Part, out var pe) && pe.Source is HairSource.Moved or HairSource.Own or HairSource.Same)
                        pe.Source = self ? HairSource.Same : all ? HairSource.Own : HairSource.Moved;
                }
                foreach (var a in adds) { a.SwaySays = swaySays.GetValueOrDefault(a, ""); a.MatchSays = matchSays.GetValueOrDefault(a, ""); }
                CoversLike(eared, covers);
                foreach (var k in Edit.Meshes.Keys.Where(k => k >= parts).ToList()) Edit.Meshes.Remove(k);
                PiercingsIn(adds, r?.Notes);
                int added = r?.NewMeshes.Count ?? 0;
                MergeNote = same ? $"The {(hair ? "hair" : "piece")} is as it was opened." :
                    $"{what[..1].ToUpperInvariant()}{what[1..]}: " + (leftOut > 0 ? $"{leftOut} section(s) left out" : "") + (leftOut > 0 && added - ownNow > 0 ? ", " : "") +
                    (added - ownNow > 0 ? $"{added - ownNow} added" : "") + (ownNow > 0 ? $"{(leftOut > 0 || added - ownNow > 0 ? ", " : "")}{ownNow} on its own" : "") + "." + (r?.Notes.Count > 0 ? " " + string.Join(" ", r.Notes) : "");
                EarSays = eared?.Says ?? "";
                if (r != null && added < froms.Count) MergeNote += $" {froms.Count - added} couldn't be added.";
                if (_pickLast) { _pickLast = false; var lastPicked = adds.LastOrDefault(a => a.Picked && a.Part >= 0); if (lastPicked != null) PickNext = lastPicked.Part; }
                Changed();
            });
        });
    }

    /// <summary>Nothing changed after all: each added section is still the part it was.</summary>
    void PartsAgain() { if (_partsNow != null) foreach (var (part, a) in _partsNow) a.Part = part; }

    /// <summary>Takes every added piece out again and puts left-out sections back (the piece as it was opened; its other edits stay).</summary>
    public void RemoveAddedPieces()
    {
        // 0.3.2: a project that isn't on the piece yet (stopped, or it failed) can be let go of too
        if (_beforeMerge == null && !_hold.Open || MergeBusy) return;
        Moves.Clear();
        int own = MdlFile.Read(_beforeMerge ?? Original).LodMeshes(0).Count();
        TakeMergeOff(); MergedLabels.Clear(); _merged.Clear(); _away.Clear(); MashOff.Clear(); JewelsOff.Clear(); Ear = new(); if (_hold.Open) { _hold.Made(); ProjectNote = ""; }
        Edit.Renumber(n => n < own ? n : -1);
        MergeNote = "The added pieces are out again.";
        Changed();
    }

    /// <summary>The model as it was opened again, without what was made of it (the choices stay as they are).</summary>
    void TakeMergeOff()
    {
        _made.Forget();      // 0.3.2: Stop went back to them after they were taken out
        if (_beforeMerge != null) { Original = _beforeMerge; Model = MdlFile.Read(Original); _beforeMerge = null; FreshCache(); ClearSelection(); }
        MergeFiles.Clear(); _mergePreview.Clear(); _partsNow = new(); _planned = null; EarSays = ""; _mash = null; _mashNames = null;
    }

    /// <summary>0.2.29: saves the open hair, as edited (mashup and all), as a new mod of its own - the base mod isn't touched.
    /// On: turns the new mod on and the base off for your character.</summary>
    public void SaveAsNewMod(string name, bool swapOn)
    {
        if (Item == null || !(IsHair || IsGear)) return;
        if (Busy || MergeBusy) { MashNote = "Still working on the preview - press it again in a moment."; return; }
        // 0.2.40: a hair with Tailor's bones on keeps them in the new mod (it used to refuse, and the only way left was
        // Save into mod - which wrote the mashup into the hair it was made from)
        var bones = ActiveBones;
        if (BonesOn && (BoneBusy || bones == null)) { MashNote = BoneBusy ? "Still working out the hair bones - press it again in a moment." : "The hair bones aren't made (Hair / Hats tab) - untick Add hair bones to save without them."; return; }
        // 0.2.42: a movement change that couldn't be made doesn't hold the save up forever (it said "still working" for good):
        // the mashup is saved without it, and says why
        string tuneNote = "";
        if (!BonesOn && Bones.Tuned && bones == null)
        {
            if (BoneBusy) { MashNote = "Still working out the hair's physics - press it again in a moment."; return; }
            tuneNote = " How it moves wasn't changed in it" + (BoneNote.Length > 0 ? $" ({BoneNote.TrimEnd('.')})." : " (the movement changes couldn't be made for it).");
            Plugin.Log.Information($"Tailor: mashup saved without its movement changes: {(BoneNote.Length > 0 ? BoneNote : "no physics made")}");
        }
        var was = Was; var mash = _mash; var join = mash != null ? MashJoin() : null;
        if (was != null && Rig == null) { MashNote = "Your hair bones aren't read yet - Hair / Hats tab."; return; }
        string race = Rig?.Race ?? "";
        var item = Item;
        var settings = Edit.Clone();
        var bytes = Original;
        var body = _p.Body;
        var donors0 = _p.Donors.Models.Count > 0 ? _p.Donors.For(item.Race) : null; var beforeMerge = _beforeMerge; int ownCount = OwnPartCount;
        var seams = Seams; var otherSkin = OtherSkin; var refit = Refit;
        var rig = WorkRig;
        if (settings.HairActive && rig == null) { MashNote = "Your hair bones aren't read yet - Hair / Hats tab."; return; }
        int hairSet = Est.HairSetOf(item.GamePaths);
        string modDirAll = _p.Penumbra.ModDirectory();
        string baseRoot = Path.Combine(modDirAll, item.ModDir);
        var merge = new Dictionary<string, byte[]>(MergeFiles, StringComparer.OrdinalIgnoreCase);
        name = name.Trim().Length > 0 ? name.Trim() : item.ModName + " mashup";
        var added = MashAdded.ToList(); int left = MashOff.Count;
        string desc = $"Made with Tailor from {item.ModName}" + (left > 0 ? $", {left} of its sections left out" : "") + (added.Count > 0 ? $", with {string.Join(", ", added)} added" : "") + ".";
        MashNote = "Making the new mod..."; int run = _openRun; var cache = _cache;
        var drape = Drape();       // 0.2.92: Held (large breasts) - built here, on the game's thread
        _task = Task.Run(() =>      // 0.2.95: counts as busy, as Save does: the preview was worked out beside it, with the same cache
        {
            string folder = "", shown = ""; string err = ""; List<string> notes = new();
            try
            {
                // 0.2.40: every save is a new version (name, name v2, name v3...) - nothing is overwritten
                var (vf, vname, ver) = HairMashup.NextVersion(modDirAll, name);
                folder = vf; shown = vname;
                // 0.2.78: on/off switches are named after the file they're in, so they're set for the new mod
                string newTag = settings.Switches.Count > 0 || Jewels.On(MdlFile.Read(bytes)).Count > 0 ? PartSwitches.Tag(folder, item.RelPath) : "";
                settings.SwitchTag = newTag;
                var donors = WithParts(donors0, bytes, settings, beforeMerge, ownCount);     // 0.2.95: off the game's frame, as the preview does
                var r = GearEditor.Apply(bytes, settings, body, default, cache, donors, seams, rig, otherSkin: otherSkin, refit: refit, drape: drape);
                if (!MdlFile.Read(r.Bytes).Write().AsSpan().SequenceEqual(r.Bytes)) throw new IOException("The edited model didn't read back the same - not saved.");
                var switches = newTag.Length > 0 ? PartSwitches.Attrs(MdlFile.Read(r.Bytes), newTag, settings.Switches) : new();
                var files = HairMashup.PlanMod(baseRoot, item.RelPath, item.GamePaths, hairSet, Jewels.Packed(r.Bytes), merge, vname, desc, out notes, ver);
                string bonesSay = "";
                BackupStore.NewFolder(Path.Combine(modDirAll, folder), root =>      // 0.2.95: whole or not at all (a failure on the way left half a mod in the mods folder)
                {
                    void Put(string rel, byte[] b)
                    {
                        var full = BackupStore.Within(root, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                        File.WriteAllBytes(full, b);
                    }
                    foreach (var (rel, b) in files) Put(rel, b);
                    if (newTag.Length > 0) foreach (var (f, b) in PartSwitches.Files(root, newTag, switches)) Put(f, b);
                    // the hair bones, written into the new mod the way Save into mod writes them into the hair's own
                    if (bones == null && was == null && join == null) return;
                    var bf = bones != null ? HeldHair.Pick(bones, r.Bytes) : null;
                    if (join != null) bf = join(mash!, bf);
                    var set = HairBoneSave.Files(root, item.RelPath, bf, out var boneNote, was, race, hairSet);
                    foreach (var (rel, b) in set)
                    {
                        if (string.Equals(rel.Replace('\\', '/'), item.RelPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) continue;
                        Put(rel, b);
                    }
                    bonesSay = "Its hair bones came with it (" + boneNote + ").";
                });
                if (bonesSay.Length > 0) notes.Add(bonesSay);
                Plugin.Log.Information($"Tailor: mashup saved as a new mod, {folder} ({files.Count} files)");
            }
            catch (Exception e) { err = e.Message; Plugin.Log.Warning(e, "Tailor: couldn't save the mashup as a new mod"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (err.Length > 0) { MashNote = "Not made: " + err; return; }
                string onNote = "";
                if (!_p.Penumbra.AddMod(folder, out var addErr)) { MashNote = $"Made the folder {folder} in your mods, but Penumbra didn't take it ({addErr}). Use Penumbra's Reload mods."; return; }
                if (swapOn)
                {
                    // the hair it was made from goes off, and so does every older version of this mashup (only one hair can win)
                    if (_p.Penumbra.PlayerCollection() is { } col && _p.Penumbra.SetModEnabled(col.id, folder, true, out var e1) && _p.Penumbra.SetModEnabled(col.id, item.ModDir, false, out e1))
                    {
                        int older = 0;
                        foreach (var v in HairMashup.Versions(_p.Penumbra.ModDirectory(), shown))
                            if (!string.Equals(v, folder, StringComparison.OrdinalIgnoreCase) && _p.Penumbra.SetModEnabled(col.id, v, false, out _)) older++;
                        onNote = $" It's on for your character in {col.name}, and {item.ModName}" + (older > 0 ? $" and the older version(s) are off." : " is off.");
                    }
                    else onNote = $" Turn it on (and {item.ModName} off) in Penumbra.";
                }
                bool here = Item == item && _openRun == run;
                if (here) { try { var sp = Snapshot(); sp.SavedTo = DateTime.UtcNow; sp.SavedWhere = shown; WriteProject(sp, wait: false); _projWritten = _projVer; } catch { } }
                MashNote = $"Made the new mod \"{shown}\". {item.ModName} isn't changed." + onNote + tuneNote + (notes.Count > 0 ? " " + string.Join(" ", notes) : "") +
                           " To add bones or brush it, open it from your outfit.";
                if (here) _p.Penumbra.StopPreview();      // (else it's another piece's)
                _p.Penumbra.RedrawPlayer();
            });
        });
    }

    string MergeDir => Path.Combine(_previewDir, "merge");     // its own folder: the piece's previews are cleaned up beside it

    /// <summary>Writes what the added pieces need for the preview, under new names (game path -> file). Any thread.</summary>
    Dictionary<string, string> WriteMergePreview(Dictionary<string, byte[]> files)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (files.Count == 0) return res;
        try
        {
            Directory.CreateDirectory(MergeDir);
            int n = 0, run = Interlocked.Increment(ref _mergeRun);
            foreach (var (g, b) in files)
            {
                string f = Path.Combine(MergeDir, $"m{_previewRun}_{run}_{++n}{Path.GetExtension(g)}");
                File.WriteAllBytes(f, b);
                res[g] = f;
            }
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't write the added pieces' preview files"); }
        return res;
    }

    void ClearMergePreview(Dictionary<string, string> keep)
    {
        try
        {
            if (!Directory.Exists(MergeDir)) return;
            var stay = keep.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in Directory.EnumerateFiles(MergeDir)) if (!stay.Contains(old)) { try { File.Delete(old); } catch { } }
        }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: clearing the old preview files"); }
    }

    // ---------------------------------------------------------------- 0.2.4: your hair tucked under this hat
    public bool TuckOn, TuckBusy, TuckOk;
    public string TuckNote = "";
    public HatTuck.Result? Tucked;
    readonly Dictionary<string, string> _tuckPreview = new(StringComparer.OrdinalIgnoreCase);
    string _tuckKey = "";
    static readonly System.Text.RegularExpressions.Regex HairRace = new(@"chara/human/(c\d{4})/obj/hair/", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    /// <summary>The hair you're wearing with this hat (from a mod), if any.</summary>
    public WornModel? TuckHairItem => _wearing.FirstOrDefault(x => x.SlotName == "Hair");
    string TuckKeyNow() { var e = Edit.Whole; return $"{e.Move}|{e.Rotate}|{e.Scale}|{TuckHairItem?.FullPath}"; }

    /// <summary>Tucks the hair you're wearing under this hat, as the hat is edited now (in the background), and shows the two
    /// together. Worked out again when the hat's size or place changes.</summary>
    public void TuckHair()
    {
        var item = Item; var model = Model; var w = TuckHairItem;
        if (item == null || model == null || w == null || TuckBusy) return;
        TuckOn = true;
        string key = TuckKeyNow();
        if (key == _tuckKey && Tucked != null) return;
        _tuckKey = key;
        TuckBusy = true; TuckOk = false; TuckNote = "Tucking your hair under the hat...";
        Matrix4x4 xf;
        try { (xf, _) = GearEditor.WholeXform(model, Edit.Whole); } catch { xf = Matrix4x4.Identity; }
        var tris = HatFit.Triangles(model, xf);
        var rm = w.GamePaths.Select(g => HairRace.Match(g.Replace('\\', '/'))).FirstOrDefault(x => x.Success);
        string race = rm != null ? rm.Groups[1].Value.ToLowerInvariant() : "";
        Task.Run(() =>
        {
            HatTuck.Result? r = null; string err = "";
            try
            {
                var hair = File.ReadAllBytes(w.FullPath);
                var head = race.Length > 0 ? HairSwap.Probe(race, gp => { try { return Plugin.Data.GetFile(gp)?.Data; } catch { return null; } }) : null;
                r = HatTuck.Tuck(tris, hair, head);
            }
            catch (Exception ex) { err = ex.Message; Plugin.Log.Warning(ex, "Tailor: couldn't tuck the hair"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item || !TuckOn) { TuckBusy = false; return; }
                TuckBusy = false; Tucked = r;
                _tuckPreview.Clear();
                if (r == null) { TuckNote = "Couldn't tuck the hair: " + err; return; }
                try
                {
                    string dir = Path.Combine(_previewDir, "tuck");     // its own folder: the hat's previews are cleaned up beside it
                    Directory.CreateDirectory(dir);
                    foreach (var old in Directory.EnumerateFiles(dir)) { try { File.Delete(old); } catch { } }
                    string f = Path.Combine(dir, $"tuck_{Interlocked.Increment(ref _previewN)}.mdl");
                    File.WriteAllBytes(f, r.Model);
                    foreach (var gp in w.GamePaths) _tuckPreview[gp] = f;
                }
                catch (Exception ex) { TuckNote = "Couldn't show the tucked hair: " + ex.Message; return; }
                TuckOk = true;
                TuckNote = r.PokingBefore == 0 ? "Your hair was already inside this hat - nothing to tuck."
                         : $"Tucked: {r.PokingBefore:N0} hair points poked through, {r.PokingAfter:N0} still do. Hair moved {r.MostCm:0.0} cm at most; what hangs below the hat is as it was.";
                Changed();
            });
        });
    }

    /// <summary>Stops showing the tucked hair (nothing was saved).</summary>
    public void StopTuck()
    {
        bool was = TuckOn || _tuckPreview.Count > 0;
        TuckOn = false; Tucked = null; _tuckKey = ""; _tuckPreview.Clear(); TuckNote = ""; TuckOk = false;
        if (was) Changed();
    }

    /// <summary>Saves the tucked hair into the hair's own mod as the option "Under (this hat's mod)" of the group "Under hats
    /// (Tailor)" (backed up), and turns that option on for your character.</summary>
    public void SaveTuck()
    {
        var w = TuckHairItem; var r = Tucked; var item = Item;
        if (w == null || r == null || item == null) return;
        string hat = item.ModName.Length > 0 ? item.ModName : "this hat";
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), w.ModDir);
        try
        {
            var plan = HatTuck.MakePlan(modRoot, w.GamePaths, r.Model, hat, BackupStore.Sha);
            _p.Backups.KeepPerFile = _p.Config.KeepBackups;
            _p.Backups.SaveSet(modRoot, w.ModDir, w.ModName, plan.Files, plan.Expect, $"hair tucked under {hat}");
            try { _p.Penumbra.ReloadMod(w.ModDir); } catch (Exception e) { Plugin.Log.Error(e, "Tailor: reloading the hair mod"); }
            bool on = false;
            if (_p.Penumbra.PlayerCollection() is { } col) on = _p.Penumbra.SetModChoices(col.id, w.ModDir, HatTuck.Group, new[] { plan.Option }, out _);
            TuckOn = false; Tucked = null; _tuckKey = ""; _tuckPreview.Clear();
            TuckOk = true;
            TuckNote = $"Saved into {w.ModName} as the option \"{plan.Option}\" (group \"{HatTuck.Group}\"). " +
                       (on ? "It's on now. Without the hat, pick \"No hat\" there in Penumbra." : "Turn it on in Penumbra when you wear this hat.") +
                       " To take it out again: Backups.";
            Changed();
            _p.Penumbra.RedrawPlayer();
        }
        catch (Exception e) { TuckNote = "Couldn't save the tucked hair: " + e.Message; TuckOk = false; Plugin.Log.Warning(e, "Tailor: saving the tucked hair"); }
    }

    /// <summary>Grows the hat from the middle of the head so the hair is inside it - by all it takes, or by no more than
    /// <paramref name="atMost"/> (1.08 = 8%).</summary>
    public void GrowHat(float atMost = HatFit.MaxScale)
    {
        if (HatOverHair() is not { } f || Model == null || f.Scale <= 1.0005f) return;
        var (_, pivot) = GearEditor.WholeXform(Model, Edit.Whole);
        (Edit.Whole.Move, Edit.Whole.Scale) = HatFit.Grow(Edit.Whole.Move, Edit.Whole.Scale, pivot, f.Centre, MathF.Min(f.Scale, atMost));
        Changed();
    }

    /// <summary>Looks for the installed bodies again.</summary>
    public void ReloadSizes()
    {
        if (Item is not { } item) return;
        Sizes = new(); MadeFor = new(); SizesDone = 0; YourSize = -1;
        LoadSizes(item);
    }

    /// <summary>The model file of a shape: in the worn body mod, or in another pack ("pack folder|path").</summary>
    static string ShapeFile(string wornRoot, string modDir, string key)
    {
        var (mod, rel) = SizeOptions.Split(key);
        return mod.Length == 0 ? Path.Combine(wornRoot, rel) : Path.Combine(modDir, mod, rel);
    }

    /// <summary>What a shape is called in the lists.</summary>
    public string ShapeLabel(string key) => key == RefitField.Self ? "the body inside this piece"
        : Sizes.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))?.Label ?? Path.GetFileNameWithoutExtension(SizeOptions.Split(key).rel);

    /// <summary>Picks the shapes to refit between (model paths in the body mod; "" = no refit) and loads them.</summary>
    public void SetRefit(string from, string to)
    {
        Edit.RefitFrom = from; Edit.RefitTo = to;
        Edit.RefitLabel = Edit.RefitOn ? $"{ShapeLabel(from)} -> {ShapeLabel(to)}" : "";
        Changed();
        if (!Edit.RefitOn || Refit != null) return;
        string key = RefitKey(Edit);
        if (_refitWant == key) return;
        _refitWant = key;
        var item = Item;
        string root = _sizesRoot, modDir = _sizesModDir, gamePath = _sizesGamePath;
        var piece = Model;
        var sizes = Sizes; var packs = _sizesPacks;
        // the new body's other piece (its legs for a top, its torso for bottoms): the one you wear when refitting to
        // the shape you wear, else the pack's piece that names the same body
        var toOpt = sizes.FirstOrDefault(o => string.Equals(o.Key, to, StringComparison.OrdinalIgnoreCase));
        string otherSlot = RefitPart == "Chest" ? "Legs" : RefitPart == "Legs" ? "Chest" : "";
        string wornOther = "";
        if (toOpt != null && toOpt.Mod.Length == 0 && YourSize >= 0 && YourSize < sizes.Count && ReferenceEquals(sizes[YourSize], toOpt) && _p.Config.BodyWorn)
            wornOther = _p.WornBody.FirstOrDefault(w => w.Slot == otherSlot)?.File ?? "";
        Task.Run(() =>
        {
            RefitField? f = null; string err = ""; float cover = 1f;
            try
            {
                string Bare(string k) => sizes.FirstOrDefault(o => string.Equals(o.Key, k, StringComparison.OrdinalIgnoreCase)) is { } so
                    ? RefitMod.Bare(so, so.Mod.Length > 0 ? so.Mod : Path.GetFileName(root.TrimEnd('\\', '/')), gamePath, sizes).Key : k;
                var fromM = from == RefitField.Self ? piece ?? throw new MdlException("the piece isn't open") : MdlFile.Read(File.ReadAllBytes(ShapeFile(root, modDir, Bare(from))));
                var toM = MdlFile.Read(File.ReadAllBytes(ShapeFile(root, modDir, Bare(to))));
                MdlFile? other = null;
                try
                {
                    string of = wornOther;
                    if (of.Length == 0 && toOpt != null) of = BodyFinder.OtherHalf(modDir, root, toOpt, gamePath, packs) ?? "";
                    if (of.Length > 0 && File.Exists(of)) other = MdlFile.Read(File.ReadAllBytes(of));
                }
                catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't read the new body's other piece - going on without it"); }
                f = RefitField.Build(fromM, toM, key, other);
                if (from == RefitField.Self && piece != null) cover = f.ClothNearSkin(piece);
            }
            catch (Exception e) { err = e.Message; }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                if (_refitWant == key) _refitWant = "";
                if (f == null) { Error = "Couldn't load the body shapes: " + err; return; }
                _refit = f; SelfCover = cover;
                if (f.LayoutMismatch || f.Matched < f.Points / 2)
                    Error = $"Those two bodies don't wear the same skin texture, so Tailor can't tell how one becomes the other ({f.Matched:N0} of {f.Points:N0} skin points found) - the refit only moves what it found.";
                Changed();
            });
        });
    }

    /// <summary>Reads the skin of the other body piece you're wearing (a legs piece: your top; a top: your legs piece), in the background.</summary>
    void LoadOtherSkin(WornModel item)
    {
        string other = item.SlotName == "Legs" ? "Chest" : item.SlotName == "Chest" ? "Legs" : "";
        if (other.Length == 0) return;
        var w = _wearing.FirstOrDefault(x => x.SlotName == other && !string.Equals(x.FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase));
        if (w == null) return;
        Task.Run(() =>
        {
            BodySurface? surf = null;
            try
            {
                var bs = new BodySurface();
                var wm = MdlFile.Read(File.ReadAllBytes(w.FullPath));
                if (bs.Add(wm, w.Label, BodySurface.SkinOf(wm)) > 0)
                {
                    bs.Build();
                    if (!bs.Empty) surf = bs;
                }
            }
            catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read the skin of {w.Label}"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                OtherSkin = surf;
                OtherSkinLabel = surf != null ? w.Label : "";
                if (surf != null && (Edit.FollowOtherBody || Edit.AnyTight)) Changed();
            });
        });
    }

    /// <summary>Reads the other body pieces you're wearing (top / bottom / gloves / shoes), in the background.</summary>
    void LoadSeams(WornModel item)
    {
        if (BodyView.CharSpaceSlot(item.SlotName)) return;          // accessories don't meet other pieces
        var others = _wearing.Where(w => !ReferenceEquals(w, item) && !BodyView.CharSpaceSlot(w.SlotName)
                                         && !string.Equals(w.FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count == 0) return;
        Task.Run(() =>
        {
            var g = new SeamGuide();
            foreach (var w in others)
            {
                try { g.Add(MdlFile.Read(File.ReadAllBytes(w.FullPath)), w.Label); }
                catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: seams - couldn't read {w.Label}"); }
            }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                if (Item != item) return;
                Seams = g.Empty ? null : g;
                if (Seams != null && Edit.Any) Changed();
            });
        });
    }

    /// <summary>Call after any edit: the preview updates a moment later.</summary>
    // ------------------------------------------------------------------ 0.2.41: active projects (work is never lost)
    public readonly ProjectStore Projects;
    /// <summary>Work kept on this piece from before (shown when it's opened: pick it up, or start fresh).</summary>
    public Project? ProjectWaiting;
    public string ProjectNote = "";
    Project? _pendingProject;
    int _projVer, _projWritten;
    bool _checkSaved;
    DateTime _projAt;
    string _openedSha = "";
    Task? _projTask;

    /// <summary>The work as it is now (on the game's thread; the copy is written in the background).</summary>
    Project Snapshot()
    {
        var item = Item!;
        return PutBack.Whole(new Project
        {
            Changed = DateTime.UtcNow, FullPath = item.FullPath, ModDir = item.ModDir, ModName = item.ModName, RelPath = item.RelPath, Slot = item.SlotName,
            GamePaths = item.GamePaths.ToList(), OpenedSha = _openedSha, Edit = Edit.Clone(), Hair = IsHair ? Saveable(new EditSettings()) : null,
            MashOff = MashOff.OrderBy(i => i).ToList(), Ear = Ear.On ? Ear.Clone() : null, JewelsOff = JewelsOff.Count > 0 ? JewelsOff.OrderBy(x => x).ToList() : null,
            Cuts = MashCuts.Select(c => new ProjectCut { X = c.At.X, Y = c.At.Y, Z = c.At.Z, Radius = c.Radius, Piece = c.Piece }).ToList(),
        }, OwnPartCount, _merged.Select(a => (new ProjectAdd { SrcFile = a.SrcFile, GamePath = a.GamePath, ModDir = a.ModDir, Name = a.Name, Mesh = a.Mesh, Section = a.Section,
                                                        Tris = a.Tris, Hair = a.Hair, FrontOnly = a.FrontOnly, ShortOnly = a.ShortOnly, NoScalp = a.NoScalp, SideOnly = a.SideOnly, Picked = a.Picked,
                                                        PickedFrom = a.PickedFrom, OwnLook = a.OwnLook, OnBaseBones = a.OnBaseBones, Piercing = a.Piercing, Jewel = a.Jewel, Bits = a.Jewel > 0 ? a.Bits.Select(b => new ProjectBits { Mesh = b.Mesh, Tris = b.Tris, Side = b.Side.Length > 0 ? b.Side : null, Place = b.Place is { } bp ? OwnJewels.ToList(bp) : null }).ToList() : null, Group = a.Group, Spot = a.Spot.Length > 0 ? a.Spot : null, Look = a.Look.Length > 0 ? a.Look : null, ModName = a.ModName.Length > 0 ? a.ModName : null, PieceName = a.PieceName.Length > 0 ? a.PieceName : null, Place = a.Place is { } at ? OwnJewels.ToList(at) : null, Tags = a.Tags.Length > 0 ? a.Tags : null, Match = a.Match ? new[] { a.MatchShade, a.MatchHigh } : null, Sway = a.Sway, SwayMuch = a.Sway && a.SwayMuch != 1f ? a.SwayMuch : null }, a.Later)).ToList(), _away);
    }

    /// <summary>0.2.51: keeps a copy of the work as it is now in the project's earlier copies (before Clear, Reset...).</summary>
    public void KeepCopy(string why)
    {
        if (Item == null) return;
        var pr = Snapshot();
        if (pr.Summary == "no changes") return;
        pr.Note = why;
        try { if (ProjectHold.Saves(ProjectWaiting != null, _pendingProject != null, true) == ProjectHold.Goes.Copies) Projects.WriteCopy(pr); else Projects.Write(pr, true); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't keep a copy of the project"); }
    }

    void WriteProject(Project pr, bool wait)
    {
        int ver = _projVer;
        if (pr.Summary == "no changes") { _projWritten = ver; return; }
        var prev = _projTask;
        _projTask = Task.Run(() =>
        {
            try { prev?.Wait(); } catch { }
            try { Projects.Write(pr); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't write the project"); }
        });
        _projWritten = ver;
        if (wait) _projTask.Wait(3000);
    }

    /// <summary>Opens a kept project: its piece, then (once the piece is read) the work on it.</summary>
    public void OpenProject(Project pr, IReadOnlyList<WornModel>? wearing = null)
    {
        string full = File.Exists(pr.FullPath) ? pr.FullPath : Path.Combine(_p.Penumbra.ModDirectory(), pr.ModDir, pr.RelPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full)) { ProjectNote = $"{pr.ModName}'s file isn't there any more ({pr.RelPath}) - the project can't open."; return; }
        var item = new WornModel { FullPath = full, ModDir = pr.ModDir, ModName = pr.ModName, RelPath = pr.RelPath, GamePaths = pr.GamePaths.ToList() };
        Open(item, wearing);
        if (Item == null) return;
        ProjectWaiting = null;
        _pendingProject = pr;
    }
    /// <summary>The work waiting on this piece: picked up (put back) or left (the next change starts a new one).</summary>
    public void PickUpWaiting(bool pickUp)
    {
        var pr = ProjectWaiting; ProjectWaiting = null;
        if (pickUp && pr != null) _pendingProject = pr;
    }

    Project? _addsFor; Dictionary<string, MdlFile?>? _adds;
    /// <summary>0.2.95: the models a project's added parts come from, read off the game's frame before it's put back; true once they are.</summary>
    bool AddsRead(Project pr)
    {
        if (ReferenceEquals(_addsFor, pr)) return _adds != null;
        _addsFor = pr; _adds = null;
        var files = pr.Adds.Select(a => a.SrcFile).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) { _adds = new(StringComparer.OrdinalIgnoreCase); return true; }
        Task.Run(() =>
        {
            var read = new Dictionary<string, MdlFile?>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files) { try { read[f] = File.Exists(f) ? MdlFile.Read(File.ReadAllBytes(f)) : null; } catch { read[f] = null; } }
            _p.Framework.RunOnFrameworkThread(() => { if (ReferenceEquals(_addsFor, pr)) _adds = read; });
        });
        return false;
    }

    void ApplyProject(Project pr)
    {
        var read = _adds ?? new(StringComparer.OrdinalIgnoreCase); _addsFor = null; _adds = null;
        if (Item == null) return;
        var notes = new List<string>();
        if (pr.OpenedSha.Length > 0 && pr.OpenedSha != DiskSha)
            notes.Add($"{pr.ModName}'s file has changed since this work began - it's put back on the file as it is now.");
        // 0.3.2: what was made before it was picked up goes: from here on the piece is as it was opened until the project is on it
        TakeMergeOff(); _merged.Clear(); _away.Clear();
        MdlFile? self = null; MdlFile? Src(ProjectAdd a) => a.SrcFile.Length == 0 ? self ??= Original != null ? MdlFile.Read(Original) : null : read.GetValueOrDefault(a.SrcFile);
        var (come, away, edit) = PutBack.Split(pr, OwnPartCount, a => Src(a) != null); Edit = edit; _away.AddRange(away);
        if (IsHair)
        {
            // 0.2.82: its bones too (a project from before kept only that it was Held)
            if (pr.Hair is { } h)
            {
                Bones = h.Bones.Clone(); BonesOn = h.On; KeepHairWeights = h.KeepWeights; GameSkelAuto = false; Placing = false;
                if (Bones.Manual && h.Locks.Count > 0) Locks = h.Locks.Select(HairLock.FromSave).Where(l => l.Points.Count >= 2).ToList();
            }
            else if (!BonesOn && Edit.Whole.Source == HairSource.Held) { UseHeld(false); BonesOn = true; }
            _boneWant = "";
        }
        MashOff.Clear(); foreach (int i in pr.MashOff) MashOff.Add(i);
        JewelsOff.Clear(); foreach (var j in pr.JewelsOff ?? new()) if (SavedJewels.Any(s => s.Mark == j)) JewelsOff.Add(j);
        MashCuts.Clear(); foreach (var c in pr.Cuts) MashCuts.Add(new HairMashup.CutMark(new System.Numerics.Vector3(c.X, c.Y, c.Z), c.Radius, c.Piece));
        _partsNow = null; Ear = pr.Ear?.Clone() ?? new(); EarSays = "";
        foreach (var (a, later) in come)
            PutAdd(new MashAdd { Src = Src(a)!, Later = later, SrcFile = a.SrcFile, GamePath = a.GamePath, ModDir = a.ModDir, Name = a.Name, Mesh = a.Mesh, Section = a.Section, Tris = a.Tris,
                                      Hair = a.Hair, FrontOnly = a.FrontOnly, ShortOnly = a.ShortOnly, NoScalp = a.NoScalp, SideOnly = a.SideOnly, Picked = a.Picked,
                                      PickedFrom = a.PickedFrom ?? "", OwnLook = a.OwnLook, OnBaseBones = a.OnBaseBones, Piercing = a.Piercing ?? "", Jewel = a.Jewel, Bits = a.Bits?.Select(b => new Piercings.Bits(b.Mesh, b.Tris) { Side = b.Side ?? "", Place = OwnJewels.FromList(b.Place) }).ToArray() ?? Array.Empty<Piercings.Bits>(), Group = a.Group, Spot = a.Spot ?? "", Look = a.Look ?? "", ModName = a.ModName ?? "", PieceName = a.PieceName ?? "", Place = OwnJewels.FromList(a.Place), Tags = a.Tags ?? Array.Empty<string>(), Sway = a.Sway, SwayMuch = a.SwayMuch ?? 1f, Match = a.Match is { Length: 2 }, MatchShade = a.Match is { Length: 2 } ? a.Match[0] : 1f, MatchHigh = a.Match is { Length: 2 } ? a.Match[1] : 1f });
        // (the file was saved over since: its own pieces keep their numbers)
        foreach (var a in _merged.Where(a => a.Jewel > 0 && SavedJewels.Any(j => !JewelsOff.Contains(j.Mark) && Jewels.NumberOf(j.Mark) == a.Jewel))) a.Jewel = NextJewel();
        _planned = Parts();
        if (away.Count > 0) notes.Add($"{away.Count} added section(s) couldn't come back: what they came from isn't in your mods any more. They stay in the project, and come back when it is.");
        ProjectNote = _pickedNote = $"Picked up where you left off ({pr.Changed.ToLocalTime():d MMM HH:mm}): {pr.Summary}." + (notes.Count > 0 ? " " + string.Join(" ", notes) : "");
        if (MashOff.Count > 0 || JewelsOff.Count > 0 || MashCuts.Count > 0 || _merged.Count > 0 || Ear.On) { _hold.Begin(); Rebuild("picked up"); }
        else Changed();
        if (IsHair && (BonesOn || Bones.Tuned)) UpdateBones();
    }

    public void Changed()
    {
        _projVer++;
        _changedAt = DateTime.UtcNow;
        EditedAt = _changedAt;
        if (Item != null) Projects.Edited(Item.ModDir, Item.RelPath, _changedAt);
        // 0.2.95: not as saved from the first moment (so closing the piece asks), and compared in full once the change has settled:
        // that writes every setting and stroke out, and it was done on every step of a drag
        AsSaved = false; _checkSaved = true;
        var c = _p.Config;
        c.FadeStartCm = Edit.Yas.FadeStart * 100; c.FadeEndCm = Edit.Yas.FadeEnd * 100; c.Allow8 = Edit.Yas.Allow8;
        c.MasterJiggle = Edit.Yas.Master;
        c.Strength = Edit.Yas.Strength.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
    }

    /// <summary>Runs every frame.</summary>
    public void Update()
    {
        if (Item == null || Busy) return;
        // 0.2.41: projects - put back work picked up, and keep the work a moment after each change
        if (_pendingProject != null && !RigBusy && !MergeBusy && AddsRead(_pendingProject)) 
        {
            var pr = _pendingProject; var had = Edit;
            try { ApplyProject(pr); _pendingProject = null; }
            catch (Exception e)
            {
                // 0.3.2: half put back isn't the project: it waits again, untouched
                Plugin.Log.Warning(e, "Tailor: couldn't put the project back"); _pendingProject = null; _merged.Clear(); _away.Clear(); MashOff.Clear(); JewelsOff.Clear(); MashCuts.Clear(); Ear = new(); _hold.Made(); _planned = null; _partsNow = new();
                Edit = had; ProjectWaiting = pr; ProjectNote = $"Your work couldn't be put back ({e.Message.TrimEnd('.')}). It's still kept, as it was.";
            }
            if (Item == null) return;
        }
        if (_projVer != _projWritten && ProjectHold.Saves(ProjectWaiting != null, _pendingProject != null, false) == ProjectHold.Goes.Project && !MergeBusy && (DateTime.UtcNow - _projAt).TotalSeconds > 2 &&
            EditedAt is { } ea && (DateTime.UtcNow - ea).TotalSeconds > 1.5)
        { _projAt = DateTime.UtcNow; try { WriteProject(Snapshot(), wait: false); } catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't keep the project"); } }
        if (TuckOn && !TuckBusy && Tucked != null && TuckKeyNow() != _tuckKey) TuckHair();      // the hat moved: tuck again
        if (_changedAt == DateTime.MaxValue || (DateTime.UtcNow - _changedAt).TotalMilliseconds < 250) return;
        _changedAt = DateTime.MaxValue;
        Build(preview: _p.Config.LivePreview && !ShowingOriginal);
    }

    void Build(bool preview)
    {
        if (_checkSaved) { _checkSaved = false; AsSaved = _savedState != null && State() == _savedState; }
        var item = Item!;
        var settings = Edit.Clone(); if (preview && SeamsHidden) foreach (var e in settings.Meshes.Values) { e.SeamClose = 0; e.SeamRest = 0; }      // 0.3.0: "Show without"
        var bytes = Original;
        var body = _p.Body;
        var donors0 = _p.Donors.Models.Count > 0 ? _p.Donors.For(item.Race) : null;
        var beforeMerge = _beforeMerge; int ownCount = OwnPartCount;
        var seams = Seams;
        var otherSkin = OtherSkin;
        var refit = Refit;
        if (settings.RefitOn && refit == null) { Status = "Loading the body shapes for the refit..."; return; }   // Changed() again once loaded
        var rig = IsHair ? WorkRig : null;
        var bones = IsHair ? ActiveBones : null;
        var mash = _mash; var join = mash != null ? MashJoin() : null;
        if (IsHair && (BonesOn || Bones.Tuned) && BoneBusy) { Status = "Working out the hair's bones and physics..."; _changedAt = DateTime.UtcNow; return; }
        if (!ReferenceEquals(body, _cacheBody)) { FreshCache(); _cacheBody = body; }
        // bones from before are in the mod: where new ones don't stand in for them, the preview shows the hair's own again
        bool asSaved = AsSaved;
        int hairSet = IsHair ? Est.HairSetOf(item.GamePaths) : -1;
        int ownSkel = Was != null && Rig != null && _wasSkel >= 0 && hairSet > 0 && Est.Names(Rig.Race) != null ? _wasSkel : -1;
        string ownRace = Rig?.Race ?? "", ownSk = ownSkel > 0 ? Est.SkeletonPath(ownRace, ownSkel) : "", ownPh = ownSkel > 0 ? Est.PhysicsPath(ownRace, ownSkel) : "";
        string ownSkFile = FileNow(ownSk), ownPhFile = FileNow(ownPh);
        // 0.2.82: a piece from a mod you aren't wearing: the preview needs the rest of it too
        bool off = !Wearing(item); string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir), rigRace = Rig?.Race ?? "";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token; var cache = _cache;
        Status = "Working...";
        var drape = Drape();       // 0.2.92: Held (large breasts) - built here, on the game's thread
        _task = Task.Run(() =>
        {
            try
            {
                var donors = WithParts(donors0, bytes, settings, beforeMerge, ownCount);     // 0.2.63: off the game's frame
                var r = GearEditor.Apply(bytes, settings, body, ct, cache, donors, seams, rig, otherSkin: otherSkin, refit: refit, drape: drape);
                if (ct.IsCancellationRequested) return;
                if (bones != null) bones = HeldHair.Pick(bones, r.Bytes);
                if (join != null) bones = join(mash!, bones);
                string? file = null;
                var extra = new Dictionary<string, string>();
                var along = off && preview ? AlongOf(item, modRoot, rigRace, hairSet) : (files: new Dictionary<string, string>(), est: (int?)null);
                if (preview)
                {
                    int n = Interlocked.Increment(ref _previewN);
                    string stem = Path.Combine(_previewDir, $"preview_{_previewRun}_{n}");
                    file = stem + ".mdl";
                    try
                    {
                        File.WriteAllBytes(file, Jewels.Packed(r.Bytes));
                        if (ownSkel > 0 && (bones == null || bones.PhybOnly))
                        {
                            if (ReadGameFile(ownSkFile, ownSk) is { } sk0) { var f0 = stem + ".sklb"; File.WriteAllBytes(f0, sk0); extra[ownSk] = f0; }
                            if (bones == null && ReadGameFile(ownPhFile, ownPh) is { } ph0) { var f0 = stem + ".phyb"; File.WriteAllBytes(f0, ph0); extra[ownPh] = f0; }
                        }
                        if (bones != null && !bones.EstOnly)
                        {
                            // the new skeleton and physics stand in for the hairstyle's (with the EST edit that loads them)
                            if (!bones.PhybOnly) { var sk = stem + ".sklb"; File.WriteAllBytes(sk, bones.Sklb); extra[bones.SklbPath] = sk; }
                            var ph = stem + ".phyb"; File.WriteAllBytes(ph, bones.Phyb); extra[bones.PhybPath] = ph;
                        }
                    }
                    catch { try { File.Delete(file); } catch { } foreach (var x in extra.Values) { try { File.Delete(x); } catch { } } throw; }   // e.g. a full disk: no half files left behind
                }
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    if (Item != item || ct.IsCancellationRequested) return;
                    Last = r; LastBones = bones; Error = "";
                    Status = settings.Any ? Summary(r, _merged.Count(a => a.Section < 0)) : NeedsRepair ? RepairHint : bones != null ? $"The hair as it is, {bones.BoneNoteShort}." : "No changes.";
                    if (preview && file != null)
                    {
                        var map = new Dictionary<string, string>(along.files, StringComparer.OrdinalIgnoreCase);
                        foreach (var g in item.GamePaths) map[g] = file;
                        foreach (var (g, f) in extra) map[g] = f;
                        foreach (var (g, f) in _tuckPreview) map[g] = f;          // 0.2.4: the hair tucked under this hat, shown with it
                        foreach (var (g, f) in _mergePreview) map[g] = f;         // 0.2.4: the added pieces' materials and textures
                        string manips = bones != null && bones.NeedsEst ? PenumbraBridge.Manips(new[] { Est.Manipulation(bones.Race, bones.HairSet, bones.Skel) })
                                      : ownSkel >= 0 ? PenumbraBridge.Manips(new[] { Est.Manipulation(ownRace, hairSet, ownSkel) })
                                      : along.est is { } modSkel && bones == null ? PenumbraBridge.Manips(new[] { Est.Manipulation(rigRace, hairSet, modSkel) }) : "";
                        if (asSaved && !off && join == null) { _p.Penumbra.StopPreview(); _p.Penumbra.RedrawPlayer(); }       // it's what the mod has
                        else if (!off && Was == null && !settings.Any && bones == null && _tuckPreview.Count == 0 && _mergePreview.Count == 0 && _beforeMerge == null) { _p.Penumbra.StopPreview(); _p.Penumbra.RedrawPlayer(); }
                        else if (_p.Penumbra.Preview(map, out var err, manips)) _p.Penumbra.RedrawPlayer();
                        else Error = "Preview failed: " + err;
                    }
                    CleanPreviews(file);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Plugin.Log.Warning(e, $"Tailor: couldn't work out {item.RelPath}");
                _p.Framework.RunOnFrameworkThread(() => { if (Item != item || ct.IsCancellationRequested) return; Error = e.Message; Status = ""; });
            }
        }, ct);
    }

    static string Summary(EditResult r, int added)
    {
        var bits = new List<string>();
        if (added > 0) bits.Add(added == 1 ? "1 part added" : $"{added} parts added");
        if (r.PointsMoved > 0) bits.Add($"{r.PointsMoved:N0} points moved");
        if (r.PointsReweighted > 0) bits.Add($"{r.PointsReweighted:N0} reweighted from the body");
        if (r.PointsWithYas > 0) bits.Add($"{r.PointsWithYas:N0} with YAS weight");
        if (r.TightPoints > 0) bits.Add($"{r.TightPoints:N0} copy the skin under them");
        if (r.SoftPoints > 0) bits.Add($"{r.SoftPoints:N0} soft");
        if (r.RefitPoints > 0) bits.Add($"refit: {r.RefitPoints:N0} points moved (up to {r.RefitMost * 100:0.0} cm)");
        if (r.HairShort > 0) bits.Add($"{r.HairShort:N0} points of short hair held");
        if (r.HairHeld > 0) bits.Add($"{r.HairHeld:N0} hair points held");
        if (r.HairFresh > 0) bits.Add($"{r.HairFresh:N0} hair points with fresh weights");
        if (r.HairPosed > 0) bits.Add($"{r.HairPosed:N0} reshaped by posed locks");
        if (r.HairMoved > 0) bits.Add($"{r.HairMoved:N0} moved onto your hair bones");
        return bits.Count > 0 ? string.Join(", ", bits) + "." : "Nothing changed with these settings.";
    }

    void CleanPreviews(string? keep)
    {
        // the preview's model and, with new hair bones, its skeleton and physics (the same name)
        string? stem = keep != null ? Path.Combine(Path.GetDirectoryName(keep)!, Path.GetFileNameWithoutExtension(keep)) : null;
        foreach (var f in Directory.EnumerateFiles(_previewDir))
        {
            if (stem != null && string.Equals(Path.Combine(Path.GetDirectoryName(f)!, Path.GetFileNameWithoutExtension(f)), stem, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(f); } catch { }
        }
    }

    bool Wearing(WornModel item) => _wearing.Any(w => string.Equals(w.FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>0.2.82: the open piece's materials, textures and hair skeleton from its own mod (read once per piece).</summary>
    (Dictionary<string, string> files, int? est) AlongOf(WornModel item, string modRoot, string race, int hairSet)
    {
        string key = $"{item.FullPath}|{race}|{hairSet}";
        lock (_previewRun)
        {
            if (_alongFor == key) return _along;
            var res = (files: new Dictionary<string, string>(), est: (int?)null);
            try
            {
                var mod = new ModOptions(modRoot);
                res.files = ModModels.Along(mod, item.RelPath, item.GamePaths);
                if (hairSet > 0 && Est.Names(race) != null) res.est = mod.HairEst(race, hairSet);
            }
            catch (Exception e) { Plugin.Log.Warning(e, $"Tailor: couldn't read {item.ModName}'s materials for the preview"); }
            _along = res; _alongFor = key;
            return res;
        }
    }

    public void ToggleOriginal()
    {
        if (Item == null) return;
        ShowingOriginal = !ShowingOriginal;
        if (ShowingOriginal)
        {
            // 0.2.82: the mod it's from may be off: then "as it was" is the mod's file with the rest of it, not the game's
            if (_p.Config.LivePreview && !Wearing(Item))
            {
                string race = Rig?.Race ?? ""; int set = IsHair ? Est.HairSetOf(Item.GamePaths) : -1;
                var (files, est) = AlongOf(Item, Path.Combine(_p.Penumbra.ModDirectory(), Item.ModDir), race, set);
                var map = new Dictionary<string, string>(files, StringComparer.OrdinalIgnoreCase);
                foreach (var g in Item.GamePaths) map[g] = Item.FullPath;
                if (!_p.Penumbra.Preview(map, out var err, est is { } sk ? PenumbraBridge.Manips(new[] { Est.Manipulation(race, set, sk) }) : "")) Error = "Preview failed: " + err;
            }
            else _p.Penumbra.StopPreview();
            _p.Penumbra.RedrawPlayer();
        }
        else Changed();
    }

    public void PreviewNow() { if (Item != null) { _changedAt = DateTime.UtcNow.AddSeconds(-1); } }

    // ------------------------------------------------------------------ 0.2.75: a refit to another body is a new mod
    string _crossKey = "\0"; bool _cross; string _crossBody = "", _crossShape = "", _crossInto = "";
    void ReadCross()
    {
        string key = $"{Item?.ModDir}|{Item?.RelPath}|{RefitKey(Edit)}|{Sizes.Count}";
        if (key == _crossKey) return;
        _crossKey = key; _cross = false; _crossBody = _crossShape = _crossInto = "";
        if (Item is not { } item || !Edit.RefitOn) return;
        string worn = Path.GetFileName(_sizesRoot.TrimEnd('\\', '/'));
        SizeOption? Opt(string k) => Sizes.FirstOrDefault(o => string.Equals(o.Key, k, StringComparison.OrdinalIgnoreCase));
        if (Opt(Edit.RefitTo) is not { } to) return;
        string Pack(SizeOption o) => o.Mod.Length > 0 ? o.Mod : worn;
        _crossBody = RefitMod.BodyType(Pack(to), to); _crossShape = RefitMod.ShapeName(Pack(to), to);
        // "the body inside this piece" is a body that isn't among the shapes: another one
        _cross = Opt(Edit.RefitFrom) is not { } from || RefitMod.BodyType(Pack(from), from) != _crossBody;
        _crossInto = RefitMod.BodyOf(Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir));
    }
    /// <summary>The refit goes to another body type (Neolithe to Bibo+), not another size of the same one.</summary>
    public bool RefitCrosses { get { ReadCross(); return _cross; } }
    /// <summary>...and this mod is already the one Tailor made for that body: the piece goes into it.</summary>
    public bool RefitIntoThis { get { ReadCross(); return _cross && _crossInto.Length > 0 && _crossInto == _crossBody; } }
    public string RefitShape { get { ReadCross(); return _crossShape; } }
    public string RefitModName => Item == null ? "" : RefitMod.NameFor(Item.ModName, RefitMod.BodyOf(Path.Combine(_p.Penumbra.ModDirectory(), Item.ModDir)).Length > 0, RefitShape);
    /// <summary>The refitted piece in its new mod, for the window to open next.</summary>
    public WornModel? OpenNext;
    public string OpenNextNote = "";

    /// <summary>Saves a refit to another body: as a new mod (the whole base mod in that body, the base untouched), or into
    /// this mod when Tailor already made it for that body. On: the new mod goes on in place of the base.</summary>
    public void SaveRefit(string name, bool swapOn)
    {
        if (Item == null || !RefitCrosses) return;
        if (Busy || MergeBusy) { Status = "Still working on the preview - press Save again in a moment."; return; }
        var refit = Refit;
        if (refit == null) { Status = "Still loading the body shapes - press Save again in a moment."; return; }
        bool into = RefitIntoThis; string bodyType = _crossBody, shape = _crossShape;
        var item = Item; var settings = Edit.Clone(); var bytes = Original; var body = _p.Body; var expect = DiskSha;
        var donors0 = _p.Donors.Models.Count > 0 ? _p.Donors.For(item.Race) : null; var beforeMerge = _beforeMerge; int ownCount = OwnPartCount;
        var seams = Seams; var otherSkin = OtherSkin;
        string modDirAll = _p.Penumbra.ModDirectory(), baseRoot = Path.Combine(modDirAll, item.ModDir);
        var merge = MergeFiles.Count > 0 ? new Dictionary<string, byte[]>(MergeFiles, StringComparer.OrdinalIgnoreCase) : null;
        bool hadSwitches = PartSwitches.InMod(baseRoot);
        string oldTag = _tag;
        var col = _p.Penumbra.PlayerCollection();
        var now = col is { } c0 ? _p.Penumbra.ModSettings(c0.id, item.ModDir) : null;
        name = name.Trim().Length > 0 ? name.Trim() : RefitModName;
        Status = into ? "Saving..." : "Making the new mod..."; Error = ""; var tell = new ModTeller(_p);
        int run = _openRun, ver = _projVer; var began = DateTime.UtcNow; var cache = _cache; bool whole = _hold.DoneBySaving(ProjectWaiting != null, _pendingProject != null, _away.Count); var rest = whole || _away.Count == 0 || _hold.Open ? null : Snapshot();
        var drape = Drape();       // 0.2.92: Held (large breasts) - built here, on the game's thread
        _task = Task.Run(() =>      // 0.2.95: counts as busy, as Save does (pressed twice, it made two mods)
        {
            string folder = item.ModDir, shown = item.ModName, err = ""; RefitMod.Plan? plan = null;
            try
            {
                var donors = WithParts(donors0, bytes, settings, beforeMerge, ownCount);     // 0.2.95: off the game's frame, as the preview does
                if (!into) { var v = HairMashup.NextVersion(modDirAll, name); folder = v.folder; shown = v.name; }
                byte[] Made(EditSettings e, byte[] from, bool full)
                {
                    var r = full ? GearEditor.Apply(from, e, body, default, cache, donors, seams, null, otherSkin: otherSkin, refit: refit, drape: drape) : GearEditor.Apply(from, e, null);
                    if (!MdlFile.Read(r.Bytes).Write().AsSpan().SequenceEqual(r.Bytes)) throw new IOException("The edited model didn't read back the same - not saved.");
                    return r.Bytes;
                }
                var model = Made(settings, bytes, true);
                // its on/off switches are named after the file they're in: the old names come off, the new ones go on below
                if (hadSwitches) model = Made(new EditSettings { Slot = settings.Slot, SwitchTag = oldTag }, model, false);
                plan = RefitMod.Make(baseRoot, item.RelPath, item.GamePaths, Jewels.Packed(model), into ? null : shown,
                                    $"{item.ModName} refitted to {shape} with Tailor.", now?.choices, bodyType, merge);
                string newTag = into && plan.ModelRel.Equals(item.RelPath, StringComparison.OrdinalIgnoreCase) ? oldTag : PartSwitches.Tag(folder, plan.ModelRel);
                var switches = new List<(string attr, string name)>();
                if (settings.Switches.Count > 0 || Jewels.On(MdlFile.Read(model)).Count > 0)
                {
                    model = Made(new EditSettings { Slot = settings.Slot, SwitchTag = newTag, Switches = new(settings.Switches) }, model, false);
                    switches = PartSwitches.Attrs(MdlFile.Read(model), newTag, settings.Switches); plan.Write[plan.ModelRel] = Jewels.Packed(model);
                }
                RefitMod.SetSwitches(plan, baseRoot, hadSwitches ? oldTag : null, newTag, switches);
                if (into)
                {
                    _p.Backups.KeepPerFile = _p.Config.KeepBackups;
                    _p.Backups.SaveSet(baseRoot, item.ModDir, item.ModName, plan.Write, new Dictionary<string, string> { [item.RelPath] = expect }, Describe(settings), plan.Gone);
                }
                else RefitMod.WriteNew(plan, baseRoot, Path.Combine(modDirAll, folder));
                Plugin.Log.Information($"Tailor: refit to {shape} saved {(into ? "into" : "as a new mod,")} {folder}");
            }
            catch (Exception e) { err = e is HalfWrittenException ? e.Message : "Not saved: " + e.Message; Plugin.Log.Warning(e, "Tailor: couldn't save the refit"); }
            _p.Framework.RunOnFrameworkThread(() =>
            {
                bool here = Item == item && _openRun == run;
                if (err.Length > 0) { if (!here) { Error = $"{item.Label}: {err}"; return; } Error = err; Status = ""; return; }
                string onNote = "";
                if (into) tell.Reload(folder);
                else if (!_p.Penumbra.AddMod(folder, out var addErr)) { Error = $"Made the folder {folder} in your mods, but Penumbra didn't take it ({addErr}). Use Penumbra's Reload mods."; Status = ""; return; }
                else if (swapOn)
                {
                    onNote = " " + SwapOn(col, folder, shown, item, now?.priority ?? 0);
                }
                string said = (into ? $"Saved into {item.ModName}. The old files are in Backups." : $"Saved as the new mod \"{shown}\". {item.ModName} isn't changed.") + onNote
                              + (plan!.Notes.Count > 0 ? " " + string.Join(" ", plan.Notes) : "");
                if (whole || rest != null) Projects.Done(item.ModDir, item.RelPath, began, rest);
                // 0.2.95: another piece was opened meanwhile: its preview and "saved" line are its own
                if (!here) { _p.Penumbra.RedrawPlayer(); Status = said; return; }
                _p.Penumbra.StopPreview();
                _p.Penumbra.RedrawPlayer();
                SavedAt = began;
                _projWritten = ver;      // (what was changed while it saved is kept as a project of the base)
                // carry on in the saved piece, so the next save goes there and not over the base
                OpenNext = new WornModel { ModDir = folder, ModName = shown, RelPath = plan.ModelRel, FullPath = Path.GetFullPath(Path.Combine(modDirAll, folder, plan.ModelRel)), GamePaths = item.GamePaths.ToList() };
                OpenNextNote = said;
                Status = said;
            });
        });
    }

    /// <summary>A mod just made goes on in place of the one it was made from (and of older versions of itself). Says what it did.</summary>
    public string SwapOn((Guid id, string name)? col, string folder, string shown, WornModel item, int priority)
    {
        if (!(col is { } c && _p.Penumbra.SetModEnabled(c.id, folder, true, out _) && _p.Penumbra.SetModPriority(c.id, folder, priority) && _p.Penumbra.SetModEnabled(c.id, item.ModDir, false, out _)))
            return $"Turn it on (and {item.ModName} off) in Penumbra.";
        int older = 0;
        foreach (var v in HairMashup.Versions(_p.Penumbra.ModDirectory(), shown))
            if (!string.Equals(v, folder, StringComparison.OrdinalIgnoreCase) && !string.Equals(v, item.ModDir, StringComparison.OrdinalIgnoreCase) && _p.Penumbra.SetModEnabled(c.id, v, false, out _)) older++;
        return $"It's on in {c.name}, and {item.ModName}" + (older > 0 ? " and the older version(s) are off." : " is off.");
    }

    /// <summary>What the switches of the open file are named after: a file keeps the tag an earlier save gave it.</summary>
    string _tag = "";

    /// <summary>0.2.91: Save pressed and nothing written: said in red under the piece, not in the small status line.</summary>
    void NotSaved(string why) { Error = "Not saved: " + why; Status = ""; Plugin.Log.Information("Tailor: not saved: " + why); }

    /// <summary>Writes the edited piece into the mod (backing the file up first).</summary>
    public void Save()
    {
        if (Item == null) return;
        if (RefitCrosses) { NotSaved("A refit to another body is saved as a new mod - press Save into mod again."); return; }
        if (Busy) { NotSaved("Still working on the preview - press Save again in a moment."); return; }
        var item = Item;
        var settings = Edit.Clone();
        var bytes = Original;
        // 0.2.74: on/off switches - their names go on the parts (and the "Show parts" group in the mod) only when saving
        string modRootS = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        bool hadSwitches = PartSwitches.InMod(modRootS);
        if (settings.Switches.Count > 0 || hadSwitches) settings.SwitchTag = _tag;
        var body = _p.Body;
        var donors0 = _p.Donors.Models.Count > 0 ? _p.Donors.For(item.Race) : null; var beforeMerge = _beforeMerge; int ownCount = OwnPartCount;
        var expect = DiskSha;
        var seams = Seams;
        var otherSkin = OtherSkin;
        var refit = Refit;
        if (settings.RefitOn && refit == null) { NotSaved("Still loading the body shapes - press Save again in a moment."); return; }
        var rig = IsHair ? WorkRig : null;
        if (settings.HairActive && rig == null) { NotSaved("Your hair bones aren't read yet - Hair / Hats tab."); return; }
        var bones = IsHair ? ActiveBones : null;
        // 0.2.91: a movement change that can't be made doesn't hold the save up (it wrote nothing, with only a small line to say so): the hair is saved without it, and says why
        string tuneNote = "";
        if (IsHair && !BonesOn && Bones.Tuned && bones == null)
        {
            if (BoneBusy) { NotSaved("still working out the hair's physics - press Save again in a moment."); return; }
            tuneNote = " How it moves wasn't changed" + (BoneNote.Length > 0 ? $": {BoneNote.TrimEnd('.')}." : ": the movement changes couldn't be made for it.");
            Plugin.Log.Information($"Tailor: saving without the movement changes: {(BoneNote.Length > 0 ? BoneNote : "no physics made")}");
        }
        if (IsHair && BonesOn && (BoneBusy || bones == null)) { NotSaved(BoneBusy ? "Still working out the new hair bones - press Save again in a moment." : "The new hair bones aren't made (see the Hair / Hats tab) - untick Add hair bones to save without them."); return; }
        var was = Was; var mash = _mash; var join = mash != null ? MashJoin() : null;
        if (was != null && Rig == null) { NotSaved("Your hair bones aren't read yet - Hair / Hats tab."); return; }
        string race = Rig?.Race ?? "";
        int hairSet = IsHair ? Est.HairSetOf(item.GamePaths) : 0;
        var keep = bones != null || was != null || join != null ? Saveable(settings) : null;
        string state = keep?.ToJson() ?? "";
        string modRoot = Path.Combine(_p.Penumbra.ModDirectory(), item.ModDir);
        var merge = MergeFiles.Count > 0 ? new Dictionary<string, byte[]>(MergeFiles, StringComparer.OrdinalIgnoreCase) : null;
        Status = "Saving..."; Error = ""; var tell = new ModTeller(_p);
        int run = _openRun, ver = _projVer; var began = DateTime.UtcNow; var cache = _cache; bool whole = _hold.DoneBySaving(ProjectWaiting != null, _pendingProject != null, _away.Count); var rest = whole || _away.Count == 0 || _hold.Open ? null : Snapshot();      // 0.2.95: what's changed from here on isn't in this save
        _cts = new CancellationTokenSource();
        var drape = Drape();       // 0.2.92: Held (large breasts) - built here, on the game's thread
        _task = Task.Run(() =>
        {
            try
            {
                var donors = WithParts(donors0, bytes, settings, beforeMerge, ownCount);     // 0.2.95: off the game's frame, as the preview does
                var r = GearEditor.Apply(bytes, settings, body, default, cache, donors, seams, rig, otherSkin: otherSkin, refit: refit, drape: drape);
                // the saved model must read back cleanly before it goes in the mod
                var switches = settings.SwitchTag.Length > 0 ? PartSwitches.Attrs(MdlFile.Read(r.Bytes), settings.SwitchTag, settings.Switches) : new(); var made = Jewels.Packed(r.Bytes);
                var check = MdlFile.Read(made);
                if (!check.Write().AsSpan().SequenceEqual(made)) throw new IOException("The edited model didn't read back the same - not saved.");
                _p.Backups.KeepPerFile = _p.Config.KeepBackups;
                var note = Describe(settings);
                if (r.Repaired) note = note == "saved" ? "8-bone fix" : note + ", 8-bone fix";   // shown in the Backups list
                string boneNote = "", sha = BackupStore.Sha(made);
                HairWas? wasNow = null;
                if (bones != null || was != null || join != null)
                {
                    // the hair, its new skeleton and physics, and the option file that loads them - one backup set
                    if (bones != null) bones = HeldHair.Pick(bones, r.Bytes);
                    if (join != null) bones = join(mash!, bones);
                    var set = HairBoneSave.Files(modRoot, item.RelPath, bones, out boneNote, was, race, hairSet);
                    set[item.RelPath] = made;
                    var expectSet = new Dictionary<string, string> { [item.RelPath] = expect };
                    // 0.2.23: skeleton files an earlier save added and this one doesn't use come out (they were left in the mod)
                    var unused = was?.AddedSkeletons.Where(r => !set.ContainsKey(r)).ToList();
                    var entry = _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, set, expectSet, note + ", " + (bones?.BoneNoteShort ?? "Tailor's hair bones taken off"), unused);
                    // the settings stay with the save: opened again, the hair is as it was left
                    try
                    {
                        keep!.Race = race; keep.Set = hairSet;
                        wasNow = HairMemory.Keep(entry, modRoot, item.RelPath, was, bones != null || settings.Any ? keep : null);
                    }
                    catch (Exception e) { Plugin.Log.Warning(e, "Tailor: couldn't keep the hair's settings with its save"); }
                }
                else
                {
                    var savedYas = SavedYas.From(settings);
                    if (!settings.Any && r.Repaired)
                    {
                        // a save that only repairs the 8-bone change: the YAS the file was last saved with stays on record
                        var prev = _p.Backups.List(item.ModDir, item.RelPath).FirstOrDefault(e => !e.IsSet && e.Settings != null && string.Equals(e.ShaAfter, expect, StringComparison.OrdinalIgnoreCase));
                        if (prev?.Settings != null) savedYas = prev.Settings;
                    }
                    if (merge != null)
                    {
                        // 0.2.4: the model with the added pieces, and their materials and textures - one backup set
                        var plan = AccessoryMerge.PlanSave(modRoot, item.RelPath, made, merge, BackupStore.Sha, settings.SwitchTag, switches);
                        plan.Expect[item.RelPath] = expect;
                        _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, plan.Files, plan.Expect, note + ", pieces added");
                    }
                    else if (settings.SwitchTag.Length > 0)
                    {
                        // 0.2.74: the model and the mod's option files with its "Show parts" switches - one backup set
                        var sw = PartSwitches.Files(modRoot, settings.SwitchTag, switches);
                        sw[item.RelPath] = made;
                        _p.Backups.SaveSet(modRoot, item.ModDir, item.ModName, sw, new Dictionary<string, string> { [item.RelPath] = expect },
                                           note + (settings.Switches.Count > 0 ? $", on/off switches for {settings.Switches.Count} part(s)" : ", on/off switches taken off"));
                    }
                    else _p.Backups.SaveInto(modRoot, item.ModDir, item.ModName, item.RelPath, made, expect, note, savedYas);
                }
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    Plugin.Log.Information($"Tailor: saved into {item.ModName}: {item.RelPath}");
                    if (whole || rest != null) Projects.Done(item.ModDir, item.RelPath, began, rest);
                    // 0.2.95: another piece was opened while this one saved: the file, its checksum and the preview kept here are that
                    // piece's (with this one's checksum on it, its own next save was refused as "changed on disk")
                    if (Item != item || _openRun != run)
                    {
                        tell.Reload(item.ModDir);
                        _p.Penumbra.RedrawPlayer();
                        Status = $"Saved into {item.ModName}. The old file is in Backups." + tuneNote;
                        return;
                    }
                    DiskSha = sha;
                    Last = r;
                    if (keep != null)
                    {
                        if (wasNow != null) { if (Was == null && _wasSkel < 0) _wasSkel = Math.Max(0, OwnHairSkel); Was = wasNow; _savedState = state; AsSaved = State() == state; }
                        OldBones = null; BonesFrom = null;
                    }
                    _repairSaved = true;
                    _p.Penumbra.StopPreview();
                    tell.Reload(item.ModDir);
                    _p.Penumbra.RedrawPlayer();
                    Status = bones != null ? $"Saved into {item.ModName} {(bones.EstOnly ? "on the game's skeleton" : bones.PhybOnly ? "with its physics changed" : bones.GameSkel > 0 ? "on its own copy of the game's skeleton" : "with its new bones")} ({boneNote}). Redraw or change zones if they don't show. The old files are in Backups."
                                           : was != null ? $"Saved into {item.ModName} without Tailor's bones: the hair is on what it had before. The old files are in Backups."
                                           : $"Saved into {item.ModName}. The old file is in Backups.";
                    Status += tuneNote;
                    SavedAt = began;
                    Error = "";
                    // 0.2.41: the work is in the mod now (and what was there before is in Backups): its project is done
                    _projWritten = ver; _openedSha = DiskSha;
                });
            }
            catch (Exception e)
            {
                Plugin.Log.Warning(e, $"Tailor: couldn't save {item.RelPath}");
                _p.Framework.RunOnFrameworkThread(() =>
                {
                    string said = e is HalfWrittenException ? e.Message : "Not saved: " + e.Message; if (Item != item || _openRun != run) Error = $"{item.Label}: {said}"; else { Error = said; Status = ""; }
                });
            }
        });
    }

    static string Describe(EditSettings s)
    {
        var bits = new List<string>();
        if (s.RefitOn) bits.Add("refit " + s.RefitLabel);
        if (s.HairActive) bits.Add("hair sway");
        if (s.HatHide.Count > 0) bits.Add("parts under hats");
        if (s.Yas.Enabled) bits.Add("YAS added");
        if (s.Yas.Enabled && s.Yas.Fit == ClothFit.Soft) bits.Add($"soft {s.Yas.Softness:P0}");
        if (s.Yas.Fit == ClothFit.Tight) bits.Add("tight");
        if (s.Meshes.Values.Any(m => m.Fit is ClothFit.Tight or ClothFit.Soft or ClothFit.AsMade)) bits.Add("own fit on some parts");
        if (s.RemoveYas) bits.Add("YAS taken off");
        if (s.Whole.MovesPoints || s.Meshes.Values.Any(m => m.MovesPoints)) bits.Add("moved/scaled");
        if (s.Fits) bits.Add("fitted onto another piece");
        if (s.Whole.Reweight || s.Meshes.Values.Any(m => m.Reweight)) bits.Add("reweighted");
        if (s.Follows) bits.Add("follows set");
        if (s.Strokes.Count > 0) bits.Add($"{s.Strokes.Count} brush fix(es)");
        return bits.Count > 0 ? string.Join(", ", bits) : "saved";
    }

    /// <summary>The file on disk changed in a way that keeps its parts (toggle names):
    /// read it again and keep the edits. The preview rebuilds on the next Changed().</summary>
    public void RefreshFromDisk()
    {
        if (Item == null) return;
        if (Was != null) { Reload(); return; }
        try
        {
            var bytes = File.ReadAllBytes(Item.FullPath);
            var m = MdlFile.Read(bytes);
            if (Model != null && m.LodMeshes(0).Count() != Model.LodMeshes(0).Count()) { Reload(); return; }   // not the same shape after all
            Original = bytes;
            Model = m;
            DiskSha = BackupStore.Sha(bytes);
            FreshCache();
        }
        catch (Exception e) { Error = "Couldn't read the piece again: " + e.Message; }
    }

    /// <summary>After a restore: start again from the file now on disk, edits cleared.</summary>
    public void Reload()
    {
        if (Item == null) return;
        Open(Item);
    }

    /// <summary>0.3.1: every size of the open piece's mod, refitted in one go.</summary>
    public readonly AllSizesTool EverySize;
    /// <summary>0.4.1: old piercings for the ones the body has now, on this piece's mod or all of them.</summary>
    public readonly OldPiercingsTool OldOnes;

    public void Dispose()
    {
        EverySize.Dispose(); OldOnes.Dispose();
        Close();
        CleanPreviews(null);
    }
}

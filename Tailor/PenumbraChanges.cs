// Tailor 0.2.91 - Penumbra telling that what you wear may look different now: a mod turned on or off, added, deleted or renamed, or your
// character drawn again. The outfit list looks again after these (before, only when the item in a slot changed).
using System;
using System.Collections.Generic;
using System.Threading;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace Tailor;

/// <summary>The handlers only count (they can run on any thread); the window reads the count.</summary>
public sealed class PenumbraChanges : IDisposable
{
    readonly List<Action> _off = new();
    readonly Func<bool> _pieceOpen;
    int _count;
    long _last, _lastMod;

    public PenumbraChanges(IDalamudPluginInterface pi, Func<bool> pieceOpen)
    {
        _pieceOpen = pieceOpen;
        // the change kind is Penumbra's own enum: taken as a plain object
        var setting = pi.GetIpcSubscriber<object, Guid, string, bool, object?>("Penumbra.ModSettingChanged.V5");
        var added = pi.GetIpcSubscriber<string, object?>("Penumbra.ModAdded");
        var deleted = pi.GetIpcSubscriber<string, object?>("Penumbra.ModDeleted");
        var moved = pi.GetIpcSubscriber<string, string, object?>("Penumbra.ModMoved");
        var drawn = pi.GetIpcSubscriber<nint, int, object?>("Penumbra.GameObjectRedrawn");
        Try(() => setting.Subscribe(OnSetting), () => setting.Unsubscribe(OnSetting));
        Try(() => added.Subscribe(OnMod), () => added.Unsubscribe(OnMod));
        Try(() => deleted.Subscribe(OnMod), () => deleted.Unsubscribe(OnMod));
        Try(() => moved.Subscribe(OnMoved), () => moved.Unsubscribe(OnMoved));
        Try(() => drawn.Subscribe(OnDrawn), () => drawn.Unsubscribe(OnDrawn));
    }

    /// <summary>Changes so far, once they've been quiet for a second (a new piece takes a moment to load); -1: still coming.</summary>
    public int Settled => DateTime.UtcNow.Ticks - Interlocked.Read(ref _last) < TimeSpan.TicksPerSecond ? -1 : Volatile.Read(ref _count);

    void Bump() { Interlocked.Exchange(ref _last, DateTime.UtcNow.Ticks); Interlocked.Increment(ref _count); }
    void Mod() { Interlocked.Exchange(ref _lastMod, DateTime.UtcNow.Ticks); Bump(); }
    void OnSetting(object kind, Guid collection, string dir, bool inherited) => Mod();
    void OnMod(string dir) => Mod();
    void OnMoved(string from, string to) => Mod();

    /// <summary>Your character drawn again. With a piece open that's mostly Tailor's own preview: then it counts only soon after a mod changed.</summary>
    void OnDrawn(nint address, int index)
    {
        if (index == 0 && (!_pieceOpen() || DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastMod) < 10 * TimeSpan.TicksPerSecond)) Bump();
    }

    void Try(Action on, Action off)
    {
        try { on(); _off.Add(off); }
        catch (Exception e) { Plugin.Log.Warning(e, "Tailor: a Penumbra change event isn't available"); }
    }

    public void Dispose()
    {
        foreach (var off in _off) { try { off(); } catch { } }      // Penumbra may be gone already
        _off.Clear();
    }
}

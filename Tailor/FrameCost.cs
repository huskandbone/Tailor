// Tailor - how long its work takes on the game's frame, by name (0.2.12). The house rule: time each piece before guessing
// at a fix. A frame where Tailor took longer than Slow ms is logged with its slowest pieces; the first frame of each
// opening of the window is logged once a game session whatever it took, so there's always a number to go on.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Tailor;

public sealed class FrameCost
{
    /// <summary>A frame where Tailor's work took longer than this is logged (ms).</summary>
    public const double Slow = 25;

    readonly List<(string name, double ms)> _parts = new();
    long _start;
    bool _on;
    bool _firstOpenLogged;
    /// <summary>Set when the main window opens: the next frame is logged (once a game session) even if it was quick.</summary>
    public bool OpeningFrame;

    public void Begin()
    {
        _parts.Clear();
        _start = Stopwatch.GetTimestamp();
        _on = true;
    }

    /// <summary>using (cost.Time("name")) { ... } - pieces may sit inside one another.</summary>
    public Piece Time(string name) => new(this, name);

    public readonly struct Piece : IDisposable
    {
        readonly FrameCost? _c;
        readonly string _name;
        readonly long _t0;

        public Piece(FrameCost c, string name) { _c = c._on ? c : null; _name = name; _t0 = Stopwatch.GetTimestamp(); }

        public void Dispose()
        {
            if (_c == null) return;
            _c._parts.Add((_name, Stopwatch.GetElapsedTime(_t0).TotalMilliseconds));
        }
    }

    /// <summary>Ends the frame's timing; logs it if it was slow (or the first opening frame).</summary>
    public void End(string where)
    {
        if (!_on) return;
        _on = false;
        double total = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        bool opening = OpeningFrame && where == "drawing";
        if (opening) OpeningFrame = false;
        bool logOpening = opening && !_firstOpenLogged;
        if (total < Slow && !logOpening) return;
        if (logOpening) _firstOpenLogged = true;
        var slowest = _parts.GroupBy(p => p.name).Select(g => (name: g.Key, ms: g.Sum(x => x.ms)))
                            .OrderByDescending(p => p.ms).Take(9).Select(p => $"{p.name} {p.ms:F1} ms");
        string line = $"Tailor took {total:F1} ms of a game frame ({where}{(opening ? ", the window opening" : "")}): {string.Join(", ", slowest)}";
        if (total >= Slow) Plugin.Log.Warning(line); else Plugin.Log.Information(line);
        ToFile(line);
    }

    /// <summary>0.2.62: the same line in Tailor's own folder too (frame-costs.log, newest 512 KB), so it can be read even
    /// when Dalamud's log has stopped (it stops at its size limit). Written off the game's frame.</summary>
    static readonly object FileLock = new();
    static void ToFile(string line)
    {
        string dir;
        try { dir = Plugin.PI.GetPluginConfigDirectory(); } catch { return; }
        string at = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        System.Threading.Tasks.Task.Run(() =>
        {
            lock (FileLock)
            {
                try
                {
                    var f = System.IO.Path.Combine(dir, "frame-costs.log");
                    if (System.IO.File.Exists(f) && new System.IO.FileInfo(f).Length > 512 * 1024)
                        System.IO.File.Move(f, f + ".old", true);
                    System.IO.File.AppendAllText(f, $"{at} {line}{Environment.NewLine}");
                }
                catch { }
            }
        });
    }
}

// Tailor 0.4.2 - whether the open piece is another than its file. The edits don't say it alone: taking off the last piercing, leaving a section out or
// cutting changes the piece with every slider where it was.
using System.Collections.Generic;
using System.Linq;

namespace Tailor.Core;

public static class PieceChanges
{
    /// <param name="switches">The on/off switches it had when it was opened: having them is no change.</param>
    public static bool Any(EditSettings edit, IReadOnlyDictionary<int, string> switches, int added, int sectionsOff, int jewelsOff, int cuts, bool ear) =>
        edit.AnyButHats || edit.HatHide.Count > 0 || added > 0 || sectionsOff > 0 || jewelsOff > 0 || cuts > 0 || ear
        || edit.Switches.Count != switches.Count || edit.Switches.Any(s => !switches.TryGetValue(s.Key, out var was) || was != s.Value);
}

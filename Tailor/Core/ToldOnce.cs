// Tailor 0.3.2 - a mod made in the background is told about once: by the frame it ends on, or, when Tailor is switched off just then, by the switching
// off. Whoever comes first takes it, so it's never a mod nobody mentioned, and never said twice.
using System.Threading;

namespace Tailor.Core;

public sealed class ToldOnce
{
    sealed record Made(string Folder, string Name);
    Made? _made;
    /// <summary>Its folder has its own name now: from here on it's done, whatever is pressed.</summary>
    public void Put(string folder, string name) => Interlocked.Exchange(ref _made, new Made(folder, name));
    public bool Take(out string folder, out string name) { var m = Interlocked.Exchange(ref _made, null); folder = m?.Folder ?? ""; name = m?.Name ?? ""; return m != null; }
}

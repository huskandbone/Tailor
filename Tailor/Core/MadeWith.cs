// Tailor 0.3.2 - what the piece on screen was made with, so Stop can go back to it: noted when making begins, true once it's done, forgotten when
// the piece is as it was opened again.
namespace Tailor.Core;

public sealed class MadeWith<T> where T : class
{
    T? _trying;
    /// <summary>What the piece on screen was made with; null: it's as it was opened.</summary>
    public T? Now { get; private set; }
    public void Begin(T with) => _trying = with;
    public void Done() { Now = _trying; _trying = null; }
    /// <summary>The piece is as it was opened again: nothing made before counts any more.</summary>
    public void Forget() => Now = _trying = null;
}

// Tailor 0.3.2 - a file from a stranger can hold a point very far off, or one that isn't a number. The sums that sort points into small cubes counted
// the cubes in between, which never ended and filled the memory. Such points are left out of them: nothing in the game is that far from its own middle.
using System.Numerics;

namespace Tailor.Core;

public static class Reach
{
    /// <summary>Metres from the middle. (Everything the game draws on a character is within three.)</summary>
    public const float Most = 100f;
    /// <summary>A place cubes can be counted to.</summary>
    public static bool Ok(Vector3 p) => p.X is > -Most and < Most && p.Y is > -Most and < Most && p.Z is > -Most and < Most;
    public static bool Ok(Vector3 a, Vector3 b, Vector3 c) => Ok(a) && Ok(b) && Ok(c);
    /// <summary>The cubes from one to another, both counted in. (In whole numbers of 32 bits this went round to less than none.)</summary>
    public static long Cubes((int x, int y, int z) lo, (int x, int y, int z) hi) => ((long)hi.x - lo.x + 1) * ((long)hi.y - lo.y + 1) * ((long)hi.z - lo.z + 1);
}

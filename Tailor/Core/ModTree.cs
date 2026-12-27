// Tailor 0.3.2 - every file of a mod, for a copy of the whole of it. A mod can hold links: a file or a folder that's really somewhere else. What a link
// leads to is copied like any other file when it's in the mods folder and leads round to nothing it's in. Any other link is named, with why.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Tailor.Core;

public sealed class ModTree
{
    /// <summary>Rel: where it is in the mod; From: the file to read.</summary>
    public sealed record Entry(string Rel, string From, long Bytes);
    public readonly List<Entry> Files = new();
    /// <summary>Links that can't come along: the path in the mod, and why.</summary>
    public readonly List<(string Rel, string Why)> Cannot = new();
    readonly Dictionary<string, Entry> _by = new(StringComparer.OrdinalIgnoreCase);
    public Entry? Find(string rel) => _by.GetValueOrDefault(rel);
    public long Room => Files.Sum(f => f.Bytes);
    public const int MostFiles = 200_000, Deepest = 40;

    /// <summary>One tidy path for a file of a mod, however it's written ("a//b.mdl", ".\\a\\b.mdl", "x\\..\\a\\b.mdl"): the key everywhere. Null: it
    /// leads out of the mod.</summary>
    public static string? Tidy(string root, string rel)
    {
        rel = rel.Replace('\\', '/').TrimStart('/'); if (rel.Length == 0) return null; var full = BackupStore.Inside(root, rel);
        return full == null ? null : Path.GetRelativePath(Path.GetFullPath(root), full).Replace('\\', '/');
    }

    public static ModTree Read(string root, System.Threading.CancellationToken ct = default)
    {
        var r = new ModTree(); string mods = Real(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd('\\', '/'))!) ?? Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd('\\', '/'))!;
        void Walk(DirectoryInfo dir, string rel, List<string> above)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var x in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
            {
                string at = rel.Length == 0 ? x.Name : rel + "/" + x.Name, from = x.FullName; bool folder = x is DirectoryInfo;
                if ((x.Attributes & FileAttributes.ReparsePoint) != 0 && x.LinkTarget != null)
                {
                    var (to, why) = Leads(Real(from), folder, mods, above); if (why.Length > 0) { r.Cannot.Add((at, why)); continue; } from = to;
                }
                if (!folder) { if (r.Files.Count >= MostFiles) throw new IOException($"This mod has more than {MostFiles:N0} files, counting what its links lead to."); var e = new Entry(at, from, new FileInfo(from).Length); r.Files.Add(e); r._by[at] = e; continue; }
                if (above.Count >= Deepest) { r.Cannot.Add((at, "it's too many folders deep.")); continue; }
                above.Add(Real(from) ?? from); Walk(new DirectoryInfo(from), at, above); above.RemoveAt(above.Count - 1);
            }
        }
        Walk(new DirectoryInfo(root), "", new() { Real(root) ?? Path.GetFullPath(root) }); return r;
    }

    /// <summary>Whether what a link leads to may be copied. to: where it really is (null: nowhere); above: the folders it was come to through.</summary>
    public static (string to, string why) Leads(string? to, bool folder, string mods, IReadOnlyList<string> above)
    {
        if (to == null || !(folder ? Directory.Exists(to) : File.Exists(to))) return ("", "it's a link that leads nowhere.");
        if (folder && above.Any(a => Under(a, to) || Same(a, to))) return ("", "it's a link that leads round in a circle.");
        if (!Under(to, mods)) return ("", "it's a link that leads out of your mods folder.");
        return (to, "");
    }
    static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    static bool Under(string a, string b) => a.StartsWith(b.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a path really is, every link on the way followed; null when one leads nowhere, or round.</summary>
    public static string? Real(string path)
    {
        try
        {
            string full = Path.GetFullPath(path); for (int links = 0; links < Deepest;)
            {
                string root = Path.GetPathRoot(full)!, at = root; bool again = false; var parts = full[root.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    at = Path.Combine(at, parts[i]); FileSystemInfo x = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at); if (!x.Exists && x.LinkTarget == null) return null;
                    if ((x.Attributes & FileAttributes.ReparsePoint) == 0 || x.LinkTarget is not { } to) continue;
                    full = Path.GetFullPath(Path.Combine(new[] { to }.Concat(parts.Skip(i + 1)).ToArray()), Path.GetDirectoryName(at)!); again = true; links++; break;
                }
                if (!again) return full;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }
}

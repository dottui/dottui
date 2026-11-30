// SPDX-License-Identifier: MIT

namespace DotTui.Internal;

/// <summary>
/// Shared symlink-escape detection used by <c>DotTui.Audio.FFmpeg</c> (rejecting a symlinked input
/// file) and <c>DotTui.Graphics</c> (sandboxing OBJ/MTL/texture asset-root resolution). Every check
/// here reads the filesystem entry's own link metadata via <see cref="FileSystemInfo.LinkTarget"/>,
/// so a symlinked entry is caught even when its target happens to resolve underneath an expected root.
/// This file is linked, not project-referenced, into both assemblies, so it compiles as an internal type
/// of each with no shared assembly and no public surface added to either package.
/// </summary>
internal static class PathSafety
{
    /// <summary>True when the filesystem entry at <paramref name="path"/> is itself a symbolic link
    /// (file or directory); false for a regular entry, or one that does not exist. Never follows the
    /// link and never inspects any other path component.</summary>
    /// <param name="path">A fully qualified path.</param>
    internal static bool IsSymlink(string path) => new FileInfo(path).LinkTarget is not null;

    /// <summary>Canonicalizes a sandbox root: <see cref="Path.GetFullPath(string)"/>, then, if the root
    /// directory itself is a symbolic link, its final resolved target via
    /// <see cref="FileSystemInfo.ResolveLinkTarget(bool)"/>. The returned path has no trailing directory
    /// separator unless it is itself a filesystem root.</summary>
    /// <param name="root">The configured sandbox root, exactly as supplied by the caller.</param>
    internal static string CanonicalizeRoot(string root)
    {
        var full = Path.GetFullPath(root);
        var info = new DirectoryInfo(full);
        var canonical = info.LinkTarget is not null ? info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? full : full;
        return Path.TrimEndingDirectorySeparator(canonical);
    }

    /// <summary>Walks every path component of <paramref name="fullPath"/> strictly below
    /// <paramref name="canonicalRoot"/> and returns the first one that is itself a symbolic link, or
    /// <see langword="null"/> if the path is symlink-free below the root. The root itself is never
    /// checked: a caller that must also reject the leaf passes that leaf's parent directory as the root.</summary>
    /// <param name="canonicalRoot">The canonicalized root; see <see cref="CanonicalizeRoot"/>.</param>
    /// <param name="fullPath">A fully qualified path already known to lie beneath
    /// <paramref name="canonicalRoot"/> by lexical containment.</param>
    internal static string? FindSymlinkComponent(string canonicalRoot, string fullPath)
    {
        var relative = Path.GetRelativePath(canonicalRoot, fullPath);
        if (relative == ".") return null;

        var current = canonicalRoot;
        foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (IsSymlink(current)) return current;
        }
        return null;
    }
}

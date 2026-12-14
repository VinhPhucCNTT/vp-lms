namespace Backend.Api.Core.Common;

internal static class FileStoragePath
{
    internal static string? Resolve(string root, string storagePath)
    {
        // Persisted paths use forward slashes. Accept legacy backslashes as separators on either host.
        var relative = storagePath.Replace('\\', '/');
        if (Path.IsPathRooted(relative) || relative.Split('/').Any(InvalidSegment))
            return null;

        try
        {
            var fullPath = Path.GetFullPath(relative, root);
            return IsBelow(root, fullPath) ? fullPath : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool InvalidSegment(string segment) =>
        segment.Length == 0 || segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') ||
        segment.Contains(':') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;

    internal static bool IsBelow(string directory, string path)
    {
        var relative = Path.GetRelativePath(directory, path);
        var firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return !Path.IsPathRooted(relative) && firstSegment is not ("." or "..");
    }

    internal static bool IsRegularFile(string root, string path)
    {
        // Storage is controlled by the API. Refuse to follow links or junctions below the configured root.
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return false;
            return IsRegularDirectory(root, Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsRegularDirectory(string root, string directory)
    {
        for (var current = directory; current is not null && IsBelow(root, current);
             current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                return false;
        }
        return true;
    }
}

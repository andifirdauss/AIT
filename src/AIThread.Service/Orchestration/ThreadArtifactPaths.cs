using System.Runtime.InteropServices;
using AIThread.Service.Desktop;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using Microsoft.Win32.SafeHandles;

namespace AIThread.Service.Orchestration;

public static class ThreadArtifactPaths
{
    // Also used before a command runs, when the output may not exist yet. Never follow a link to inspect its target.
    public static bool CanArchive(WorkspaceScope scope, string fullPath)
    {
        try
        {
            if (!Path.IsPathFullyQualified(fullPath) || Path.GetFullPath(fullPath) != fullPath ||
                SecretPaths.IsProtected(fullPath, null, null)) return false;
            // Alternate data streams, Windows name aliases and credentials must not bypass the normal path policy.
            var relative = scope.IsInside(fullPath) ? Path.GetRelativePath(scope.Root, fullPath) : fullPath[Path.GetPathRoot(fullPath)!.Length..];
            if (relative.Contains(':') || relative.Split(Path.DirectorySeparatorChar).Any(part =>
                part.EndsWith('.') || part.EndsWith(' ') || part.Any(c => char.IsControl(c) || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069') ||
                part.Equals(".git", StringComparison.OrdinalIgnoreCase) || part.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) || part.EndsWith(".env", StringComparison.OrdinalIgnoreCase) ||
                OperatingSystem.IsWindows() && IsShortName(part))) return false;

            DesktopStore.CheckPath(fullPath);
            DesktopStore.CheckPath(Path.Combine(scope.Root, ProjectKeyResolver.OverrideFile));
            if (!scope.TryResolveForWrite(fullPath, out var resolved, out _) || resolved != fullPath) return false;
            if (!File.Exists(fullPath)) return !Directory.Exists(fullPath);
            if (!OperatingSystem.IsWindows()) return true;
            using var handle = File.OpenHandle(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return SingleLink(handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or AppValidationException)
        {
            return false;
        }
    }

    private static bool IsShortName(string part)
    {
        var tilde = part.LastIndexOf('~');
        return tilde >= 0 && tilde + 1 < part.Length && char.IsAsciiDigit(part[tilde + 1]);
    }

    // ReparsePoint covers junctions and symlinks, but not a second NTFS name for a credential file.
    internal static bool SingleLink(SafeFileHandle handle) => !OperatingSystem.IsWindows() ||
        GetFileInformationByHandleEx(handle, 1 /* FileStandardInfo */, out var info, Marshal.SizeOf<FileStandardInfo>()) && info.NumberOfLinks == 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileStandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending, Directory;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out FileStandardInfo info, int size);
}

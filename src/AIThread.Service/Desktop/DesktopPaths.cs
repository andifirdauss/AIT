using System.Reflection;
using System.Security;
using Microsoft.Win32;

namespace AIThread.Service.Desktop;

// Only the running AIT host supplies the command. Never discover it via PATH or project settings.
public sealed record DesktopPaths(string Exe, string? EntryAssembly, string StateDirectory, bool CursorInstalled,
    string ClaudeConfig, bool ClaudeInstalled, bool ClaudeMcpAllowed = true)
{
    internal static DesktopPaths? Detect()
    {
        var entry = Assembly.GetEntryAssembly();
        if (entry?.GetName().Name is not ("AIThread" or "AIThread.UI") || Environment.ProcessPath is not { } exe)
            return null;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (local.Length == 0 || roaming.Length == 0) return null;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var cursor = Directory.Exists(Path.Combine(roaming, "Cursor")) ||
                     File.Exists(Path.Combine(local, "Programs", "cursor", "Cursor.exe")) ||
                     (programs.Length != 0 && File.Exists(Path.Combine(programs, "Cursor", "Cursor.exe")));
        var claude = Path.Combine(roaming, "Claude");
        if (OperatingSystem.IsWindows())
        {
            // The packaged desktop app can virtualize Roaming inside its own MSIX container.
            var packaged = Path.Combine(local, "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude");
            if (Directory.Exists(packaged)) claude = packaged;
        }
        var installed = Directory.Exists(claude) || File.Exists(Path.Combine(local, "AnthropicClaude", "claude.exe")) ||
                        File.Exists(Path.Combine(local, "Programs", "Claude", "Claude.exe"));
        var host = Path.GetFileNameWithoutExtension(exe);
        var dotnet = host.Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        if (!dotnet && !host.Equals(entry.GetName().Name, StringComparison.OrdinalIgnoreCase)) return null;
        return new(exe, dotnet ? entry.Location : null, Path.Combine(local, "AIThread", "desktop-links"),
            cursor, Path.Combine(claude, "claude_desktop_config.json"), installed, LocalMcpAllowed());
    }

    private static bool LocalMcpAllowed()
    {
        if (!OperatingSystem.IsWindows()) return true;
        const string policy = @"SOFTWARE\Policies\Claude";
        try
        {
            // Any machine policy takes precedence over the entire user policy, not just the same key.
            using var machine = Registry.LocalMachine.OpenSubKey(policy);
            using var user = machine is { ValueCount: > 0 } ? null : Registry.CurrentUser.OpenSubKey(policy);
            return (user ?? machine)?.GetValue("isLocalDevMcpEnabled", 1) is null or 1;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return false;
        }
    }
}

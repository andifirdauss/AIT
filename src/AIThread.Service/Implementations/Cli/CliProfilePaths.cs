namespace AIThread.Service.Implementations.Cli;

// Provider and adapter must target the same user profile, including when a launcher overrides it.
public static class CliProfilePaths
{
    public static string Home => Environment.GetEnvironmentVariable("USERPROFILE") is { } path && Path.IsPathFullyQualified(path)
        ? path : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string OpenCode(string home) => Environment.GetEnvironmentVariable("OPENCODE_CONFIG_DIR") is { Length: > 0 } directory
        ? directory : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg : Path.Combine(home, ".config"), "opencode");
}

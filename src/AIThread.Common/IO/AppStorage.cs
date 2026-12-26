namespace AIThread.Common.IO;

public static class AppStorage
{
    // Keep in sync with the standalone launcher in scripts/aithread.ps1.
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIThread");

    public static string CreateTempFolder(string category) =>
        Directory.CreateDirectory(Path.Combine(Root, "temp", category)).FullName;
}

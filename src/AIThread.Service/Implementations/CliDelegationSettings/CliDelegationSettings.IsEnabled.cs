namespace AIThread.Service.Implementations;

public sealed partial class CliDelegationSettings
{
    public bool IsEnabled()
    {
        try
        {
            using var stream = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Trim() == "true";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

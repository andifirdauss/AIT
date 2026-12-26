namespace AIThread.Service.Orchestration;

public sealed partial class TeamActivityService
{
    private string Safe(string value, int max)
    {
        var text = secrets.Redact(value).ReplaceLineEndings(" ").Replace('`', '\'');
        return text.Length > max ? text[..max] : text;
    }
}

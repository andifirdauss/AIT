namespace AIThread.Service.Orchestration;

public sealed partial class PromptInspectorService
{
    private string Mask(string value) => secrets.Redact(value);
}

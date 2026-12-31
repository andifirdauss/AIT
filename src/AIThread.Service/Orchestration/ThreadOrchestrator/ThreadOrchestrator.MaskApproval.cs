namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private string MaskApproval(string text) => secrets.Redact(testLogins.Redact(text)!);
}

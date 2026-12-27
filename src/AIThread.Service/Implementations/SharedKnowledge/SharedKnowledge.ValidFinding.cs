using AIThread.Common.Memory;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class SharedKnowledge
{
    private bool ValidFinding(SharedFinding? finding, string branch, string commit) => finding is { Line: > 0,
            Module.Length: > 0 and <= MemoryLabels.MaxModuleLength, Text.Length: > 0 and <= 800 }
        && finding.Branch == branch && finding.Commit == commit && IsObjectId(finding.Blob) && finding.Blob.Length == commit.Length
        && finding.Module.All(char.IsLetterOrDigit) && Clean(finding.Module) && ValidFile(finding.File)
        && !string.IsNullOrWhiteSpace(finding.Text) && !UnsafeText().IsMatch(finding.Text) && Clean(finding.Text);
}

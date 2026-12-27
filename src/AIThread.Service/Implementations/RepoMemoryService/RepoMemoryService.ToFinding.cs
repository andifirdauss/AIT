using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static RepoMemoryFindingDto ToFinding(RepoMemoryFindingState f) => new(f.Id, f.Text, f.File, f.Line, f.Commit,
        f.Model, string.IsNullOrWhiteSpace(f.Confidence) ? "unknown" : f.Confidence, f.State);
}

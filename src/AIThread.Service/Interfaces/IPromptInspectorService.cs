using AIThread.Common.DTOs;
using AIThread.Common.Entities;

namespace AIThread.Service.Interfaces;

public interface IPromptInspectorService
{
    string? SelectedInstructions(AiNode node);
    Task<PromptInspectorDto> PreviewAsync(Guid nodeId, Guid? revision, CancellationToken cancellationToken);
    Task<PromptRevisionDto> CreateAsync(Guid nodeId, SavePromptRevisionRequest request, CancellationToken cancellationToken);
    Task<Guid?> ActivateAsync(Guid nodeId, Guid? revision, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid nodeId, Guid revision, CancellationToken cancellationToken);
    Task<PromptComparisonDto> CompareAsync(Guid nodeId, ComparePromptRevisionsRequest request, CancellationToken cancellationToken);
}

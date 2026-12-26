using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IDeploymentService
{
    Task<DeploymentReceiptDto?> ReportAsync(Guid projectId, ReportDeploymentRequest request, CancellationToken cancellationToken = default);

    Task<ProjectDeploymentsDto?> GetAsync(Guid projectId, CancellationToken cancellationToken = default);

    Task<string?> BriefAsync(Guid projectId, string prompt, CancellationToken cancellationToken);
}

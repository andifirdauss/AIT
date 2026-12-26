using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Git;

public sealed partial class DeploymentService
{
    private static DeploymentReceiptDto Duplicate(DeploymentEvent prior, DeploymentEvent report)
    {
        if (prior.EventKey != report.EventKey || prior.Commit != report.Commit || prior.Status != report.Status || prior.Version != report.Version ||
            prior.Source != report.Source || prior.OccurredAt != report.OccurredAt || prior.Note != report.Note)
            throw new DeploymentConflictException(Lang.T("ID event sudah dipakai untuk laporan lain.", "Event ID already used for a different report."));
        return new DeploymentReceiptDto(true);
    }
}

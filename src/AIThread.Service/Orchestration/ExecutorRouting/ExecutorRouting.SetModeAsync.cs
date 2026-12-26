using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    public async Task SetModeAsync(string mode, CancellationToken cancellationToken = default)
    {
        if (mode is not (ExecutorRoutingMode.Capacity or ExecutorRoutingMode.Recommendation or ExecutorRoutingMode.Adaptive))
            throw new AppValidationException(Lang.T("Mode pemilihan Executor tidak valid.", "Invalid executor routing mode."));
        // Use the standard initializer if the singleton has not been created yet. Mode is not in RuntimeSettings.
        await settings.GetRuntimeAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.SystemSettings.SingleAsync(s => s.Id == SystemSetting.SingletonId, cancellationToken);
        if (row.ExecutorRoutingMode == mode) return;
        row.ExecutorRoutingMode = mode;
        row.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        var label = mode switch
        {
            ExecutorRoutingMode.Adaptive => Lang.T("Adaptif", "Adaptive"),
            ExecutorRoutingMode.Recommendation => Lang.T("Rekomendasi", "Recommendation"),
            _ => Lang.T("Kapasitas", "Capacity")
        };
        activity.Info("node", Lang.T($"Mode pemilihan Executor untuk semua proyek: {label}.", $"Executor routing mode for all projects: {label}."));
    }
}

using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Implementations;

public sealed partial class SettingService
{
    public async Task<SystemSettingDto> UpdateAsync(UpdateSystemSettingRequest request, string proxyBaseUrl, CancellationToken cancellationToken = default)
    {
        var baseUrl = ValidateRouterUrl(request.NineRouterBaseUrl);
        CliOutputPreferences.Validate(request.CliOutputDetail, request.CliOutputStyle);

        EnsureRange(request.PlannerMaxSteps, 3, 100, "Planner max steps");
        EnsureRange(request.ExecutorMaxRetries, 0, 5, "Executor max retries");
        EnsureRange(request.MaxParallelTasks, 1, 64, "Max parallel tasks");
        EnsureRange(request.RequestTimeoutSeconds, 30, 3600, "Request timeout");
        EnsureRange(request.BuildTimeoutSeconds, 30, 3600, "Build timeout");
        EnsureRange(request.MaxFixRounds, 0, 5, Lang.T("Putaran perbaikan", "Fix rounds"));
        EnsureRange(request.CommandTimeoutSeconds, 5, 600, Lang.T("Batas waktu perintah", "Command timeout"));

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var entity = await LoadTrackedAsync(db, cancellationToken);

        var routerChanged = entity.NineRouterBaseUrl != baseUrl || request.ClearNineRouterApiKey || !string.IsNullOrWhiteSpace(request.NineRouterApiKey);
        entity.NineRouterBaseUrl = baseUrl;
        if (request.ClearNineRouterApiKey)
            entity.NineRouterApiKeyProtected = null;
        else if (!string.IsNullOrWhiteSpace(request.NineRouterApiKey))
            entity.NineRouterApiKeyProtected = _protector.Protect(request.NineRouterApiKey.Trim());

        entity.ProxyApiKey = string.IsNullOrWhiteSpace(request.ProxyApiKey) ? null : request.ProxyApiKey.Trim();
        entity.PassthroughModel = string.IsNullOrWhiteSpace(request.PassthroughModel) ? null : request.PassthroughModel.Trim();
        entity.OrchestrationEnabled = request.OrchestrationEnabled;
        entity.StreamProgressToClient = request.StreamProgressToClient;
        if (request.CliOutputDetail is { } detail) entity.CliOutputDetail = detail;
        if (request.CliOutputStyle is { } style) entity.CliOutputStyle = style;
        entity.PlannerMaxSteps = request.PlannerMaxSteps;
        entity.ExecutorMaxRetries = request.ExecutorMaxRetries;
        entity.MaxParallelTasks = request.MaxParallelTasks;
        entity.RequestTimeoutSeconds = request.RequestTimeoutSeconds;
        entity.BuildEnabled = request.BuildEnabled;
        entity.BuildTimeoutSeconds = request.BuildTimeoutSeconds;
        entity.MaxFixRounds = request.MaxFixRounds;
        entity.PlannerCanAsk = request.PlannerCanAsk;
        entity.CommandToolEnabled = request.CommandToolEnabled;
        entity.CommandTimeoutSeconds = request.CommandTimeoutSeconds;
        entity.GitPublishEnabled = request.GitPublishEnabled;
        entity.WebFetchEnabled = request.WebFetchEnabled;
        entity.SilentNotifications = request.SilentNotifications;
        entity.EarlyExecution = request.EarlyExecution;
        entity.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);
        _cache = ToRuntime(entity);
        if (routerChanged) health.RouterChanged();
        return ToDto(entity, proxyBaseUrl);
    }
}

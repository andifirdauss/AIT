using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

// "Penyimpanan memory" tab of the Setting page: which provider (and server) holds short and long memory.
[ApiController]
[Route("api/settings/memory-storage")]
public class MemoryStorageController(IMemoryStorageService memoryStorage, IActivityLogService activityLog, IEventBus events) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<MemoryStorageSettingsDto>>> Get(CancellationToken cancellationToken) =>
        ApiResponse<MemoryStorageSettingsDto>.Ok(await memoryStorage.GetAsync(cancellationToken));

    [HttpPut]
    // Tujuan: mengganti provider short/long memory, menyalin data bila diminta service, dan mencatat peringatan.
    // Edge case: hasil tanpa data yang disalin tidak menambahkan teks salinan pada pesan.
    public async Task<ActionResult<ApiResponse<MemoryStorageUpdateResultDto>>> Update(UpdateMemoryStorageRequest request, CancellationToken cancellationToken)
    {
        var result = await memoryStorage.UpdateAsync(request, cancellationToken);
        var copied = result.CopiedShort + result.CopiedLong > 0
            ? Lang.T($" {result.CopiedShort} short & {result.CopiedLong} long memory disalin ke penyimpanan baru.", $" {result.CopiedShort} short & {result.CopiedLong} long memories copied to the new storage.")
            : string.Empty;
        activityLog.Info("setting",
            Lang.T($"Penyimpanan memory disimpan: short = {result.Settings.ShortStatus.Description}, long = {result.Settings.LongStatus.Description}.{copied}", $"Memory storage saved: short = {result.Settings.ShortStatus.Description}, long = {result.Settings.LongStatus.Description}.{copied}"));
        foreach (var warning in result.Warnings) activityLog.Warn("memory", warning);

        return ApiResponse<MemoryStorageUpdateResultDto>.Ok(result, Lang.T($"Penyimpanan memory tersimpan.{copied}", $"Memory storage saved.{copied}"));
    }

    private static string Changed => Lang.T(
        "Konflik atau penyimpanannya berubah. Muat ulang lalu bandingkan lagi sebelum menyimpan.",
        "The conflict or storage changed. Reload and compare again before saving.");

    [HttpGet("conflicts/{level}/{key}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<ActionResult<ApiResponse<MemoryConflictDto>>> CompareConflict(MemoryLevel level, string key, CancellationToken ct)
    {
        try
        {
            var preview = await memoryStorage.CompareConflictAsync(level, key, ct);
            return preview is null ? Conflict(ApiResponse<MemoryConflictDto>.Fail(Changed)) : ApiResponse<MemoryConflictDto>.Ok(preview);
        }
        catch (MemoryConflictUnavailableException ex) { return StatusCode(503, ApiResponse<MemoryConflictDto>.Fail(ex.Message)); }
    }

    [HttpPost("conflicts/{level}/{key}/resolve")]
    public async Task<ActionResult<ApiResponse<bool>>> ResolveConflict(MemoryLevel level, string key, ResolveMemoryConflictRequest request, CancellationToken ct)
    {
        try
        {
            if (!await memoryStorage.ResolveConflictAsync(level, key, request, ct)) return Conflict(ApiResponse<bool>.Fail(Changed));
            events.Publish(AppEvent.Create(AppEventTypes.MemoryChanged, new { id = (Guid?)null, action = "resolved" }));
            activityLog.Info("memory", Lang.T($"Konflik {level} memory diselesaikan.", $"{level} memory conflict resolved."));
            return ApiResponse<bool>.Ok(true);
        }
        catch (MemoryConflictUnavailableException ex) { return StatusCode(503, ApiResponse<bool>.Fail(ex.Message)); }
    }

    [HttpPost("test")]
    public async Task<ActionResult<ApiResponse<MemoryStoreTestResultDto>>> Test(TestMemoryStoreRequest request, CancellationToken cancellationToken) =>
        ApiResponse<MemoryStoreTestResultDto>.Ok(await memoryStorage.TestAsync(request, cancellationToken));
}

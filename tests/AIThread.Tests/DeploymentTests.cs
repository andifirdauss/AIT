using System.Net;
using System.Text.Json;
using AIThread.API.Controllers;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed class DeploymentTests
{
    private const string Key = "example.org/discounts";
    private const string Main = "origin/main";
    private const string Token = "test-only-deployment-authentication-token";
    private static readonly ReportDeploymentRequest First = new("prod", "job.1", new string('a', 40), "1.0", "deployed",
        "GitHub Actions", "2025-03-02T10:00:00Z", Ref: Main);

    [Theory]
    [InlineData(null, "Bearer " + Token, 503)]
    [InlineData("weak", "Bearer weak", 503)]
    [InlineData(Token, null, 401)]
    [InlineData(Token, "Bearer " + Token + "wrong", 401)]
    [InlineData(Token, "Basic " + Token, 401)]
    public async Task Loopback_must_authenticate_before_body_parsing(string? configured, string? header, int status)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        if (header is not null) context.Request.Headers.Authorization = header;
        var controller = new DeploymentsController(null!, new DeploymentWebhook(configured))
        {
            ControllerContext = new ControllerContext { HttpContext = context }
        };

        var response = await controller.Report(Guid.NewGuid(), default);
        var result = Assert.IsAssignableFrom<ObjectResult>(response.Result);
        Assert.Equal(status, result.StatusCode);
        Assert.DoesNotContain(Token, JsonSerializer.Serialize(result.Value));
    }

    [Fact]
    public async Task Webhook_rejects_embedded_token_masks_notes_and_acknowledges_only_identical_retries()
    {
        await using var harness = await CreateAsync();
        var service = harness.Service<IDeploymentService>();
        var webhook = new DeploymentWebhook(Token);
        async Task<ActionResult<ApiResponse<DeploymentReceiptDto>>> Send(ReportDeploymentRequest request)
        {
            var context = new DefaultHttpContext { RequestServices = harness.Services };
            context.Request.Headers.Authorization = "Bearer " + Token;
            context.Request.ContentType = "application/json";
            context.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web));
            var controller = new DeploymentsController(service, webhook) { ControllerContext = new ControllerContext { HttpContext = context } };
            return await controller.Report(harness.ProjectId, default);
        }

        Assert.IsType<BadRequestObjectResult>((await Send(First with { Version = "release-" + Token })).Result);
        var report = First with { Note = "Password=not-for-the-store; ready", OccurredAt = "2025-03-02T10:00:00.1234567+00:00" };
        Assert.False((await Send(report)).Value!.Data!.Duplicate);
        Assert.True((await Send(report)).Value!.Data!.Duplicate);
        Assert.IsType<ConflictObjectResult>((await Send(report with { Status = "failed" })).Result);
        Assert.IsType<NotFoundObjectResult>((await Send(report with { Environment = "missing" })).Result);

        await using var db = await harness.CreateDbAsync();
        var saved = await db.DeploymentEvents.SingleAsync();
        Assert.DoesNotContain(Token, saved.Version);
        Assert.DoesNotContain("not-for-the-store", saved.Note!);
        Assert.Equal("deployed", saved.Status);
        Assert.Equal(DateTimeKind.Utc, saved.OccurredAt.Kind);
    }

    [Fact]
    public async Task Late_success_cannot_override_rollback_and_repeated_failures_cannot_hide_last_confirmation()
    {
        await using var harness = await CreateAsync();
        var service = harness.Service<IDeploymentService>();
        var id = harness.ProjectId;
        var next = First with { EventId = "job.2", Commit = new string('B', 64), Version = "2.0", OccurredAt = "2025-03-03T10:00:00Z" };
        await service.ReportAsync(id, next);
        await service.ReportAsync(id, First);
        var overview = await service.GetAsync(id);
        Assert.Equal(new string('b', 64), Assert.Single(overview!.Environments).LastConfirmed!.Commit);
        await service.ReportAsync(id, First with { EventId = "restore", Status = "rolled_back", OccurredAt = "2025-03-04T10:00:00Z" });
        for (var i = 10; i >= 0; i--)
            await service.ReportAsync(id, next with { EventId = $"failed-{i}", Status = "failed", OccurredAt = $"2025-03-05T10:{i:00}:00Z",
                Note = "Do not put job logs into the prompt" });

        var prod = Assert.Single((await service.GetAsync(id))!.Environments);
        Assert.Equal("failed-10", prod.History[0].EventId);
        Assert.All(prod.History, e => Assert.Equal("failed", e.Status));
        Assert.Equal("rolled_back", prod.LastConfirmed!.Status);
        Assert.Equal(First.Commit, prod.LastConfirmed.Commit);
        var brief = await service.BriefAsync(id, "Versi apa yang ada di produksi?", default);
        Assert.Contains("local ref origin/main = unknown", brief);
        Assert.Contains("last confirmed: rolled_back 1.0", brief);
        Assert.Contains("latest attempt: failed 2.0", brief);
        Assert.Contains("2025-03-05T10:10", brief);
        Assert.DoesNotContain("job logs", brief);
        Assert.Null(await service.BriefAsync(id, "Rename the discount method", default));
    }

    [Fact]
    public async Task Project_key_and_registered_binding_isolate_reports_and_ref_change_resets_evidence()
    {
        await using var harness = await CreateAsync();
        var service = harness.Service<IDeploymentService>();
        var tracker = harness.Service<IGitEnvironmentTracker>();
        var id = harness.ProjectId;
        using var clone = new TempWorkspace();
        using var other = new TempWorkspace();
        var cloneId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        await using (var db = await harness.CreateDbAsync())
        {
            db.Projects.Add(new Project { Id = cloneId, Name = "Clone", RootPath = clone.Root, ProjectKey = Key });
            db.Projects.Add(new Project { Id = otherId, Name = "Other", RootPath = other.Root, ProjectKey = "other" });
            await db.SaveChangesAsync();
        }
        await tracker.SaveAsync(otherId, [new SaveProjectEnvironment("prod", Main, true)]);
        await service.ReportAsync(id, First);
        Assert.True((await service.ReportAsync(cloneId, First))!.Duplicate);
        Assert.False((await service.ReportAsync(otherId, First with { Status = "failed" }))!.Duplicate);
        Assert.Contains("last confirmed: unknown", await service.BriefAsync(otherId, "What is in production?", default));
        Assert.Null(await service.ReportAsync(Guid.NewGuid(), First));
        Assert.Null(await service.ReportAsync(id, First with { Environment = "origin/main" }));

        await tracker.SaveAsync(id, [new SaveProjectEnvironment("prod", "origin/release", true)]);
        Assert.Empty(Assert.Single((await service.GetAsync(cloneId))!.Environments).History);
        await Assert.ThrowsAsync<DeploymentConflictException>(() => service.ReportAsync(id, First));
        Assert.False((await service.ReportAsync(id, First with { Ref = "origin/release" }))!.Duplicate);
        await tracker.SaveAsync(id, []);
        Assert.Contains("Deployment unknown", await service.BriefAsync(id, "Is it deployed?", default));
        await using var current = await harness.CreateDbAsync();
        Assert.Equal("other", (await current.DeploymentEvents.SingleAsync()).ProjectKey);
    }

    [Fact]
    public async Task Builds_short_hashes_ambiguous_times_and_secret_metadata_are_not_evidence()
    {
        await using var harness = await CreateAsync();
        var service = harness.Service<IDeploymentService>();
        foreach (var invalid in new[] { First with { Status = "built" }, First with { Commit = "baadf00d" },
            First with { Commit = new string('0', 40) }, First with { OccurredAt = "2025-03-02T10:00:00" },
            First with { OccurredAt = "2025-03-02T10:00:00+03:00" }, First with { OccurredAt = "9999-01-01T00:00:00Z" },
            First with { EventId = "" }, First with { Version = "Password=not-valid" }, First with { Source = "Bearer secret-text" } })
            await Assert.ThrowsAsync<AppValidationException>(() => service.ReportAsync(harness.ProjectId, invalid));
        Assert.Empty(Assert.Single((await service.GetAsync(harness.ProjectId))!.Environments).History);
    }

    private static async Task<OrchestrationHarness> CreateAsync()
    {
        var harness = await OrchestrationHarness.CreateAsync();
        await using var db = await harness.CreateDbAsync();
        await db.Projects.Where(p => p.Id == harness.ProjectId).ExecuteUpdateAsync(p => p.SetProperty(x => x.ProjectKey, Key));
        await harness.Service<IGitEnvironmentTracker>().SaveAsync(harness.ProjectId, [new SaveProjectEnvironment("prod", Main, true)]);
        return harness;
    }
}

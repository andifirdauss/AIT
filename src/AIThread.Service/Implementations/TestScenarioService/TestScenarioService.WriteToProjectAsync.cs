using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using AIThread.Service.Models;
using AIThread.Service.Testing;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class TestScenarioService
{
    public async Task<ScenarioOutput> WriteToProjectAsync(ProjectContext project, Guid scenarioId, CancellationToken cancellationToken = default)
    {
        await using var db = await longStore.CreateTestingAsync(cancellationToken);
        var key = project.Key;
        var scenario = await db.TestingScenarios.AsNoTracking().FirstOrDefaultAsync(s => s.Id == scenarioId && s.ProjectKey == key, cancellationToken)
                       ?? throw new AppValidationException(Lang.T("Skenario tidak ditemukan.", "Scenario not found."));
        var relative = $"{SheetFolder}/{scenario.Slug}.xlsx";
        var scope = new WorkspaceScope(project.RootPath);
        if (scenario.Slug.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !scope.TryResolve(relative, out var full, out _) ||
            !ThreadArtifactPaths.CanArchive(scope, full))
            throw new AppValidationException(Lang.T("Periksa nama skenario dan izin .aithread/testing. Gunakan folder lokal tanpa tautan.",
                "Check the scenario name and .aithread/testing permissions. Use a local folder without links."));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var content = ScenarioSheet.Write(scenario, await accounts.GetAsync(key, cancellationToken));
        await File.WriteAllBytesAsync(full, content, cancellationToken);
        return new ScenarioOutput(content, relative);
    }
}

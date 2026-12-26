using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class MemoryService
{
    // Unlike a change awaiting promotion, a lesson belongs with the shared test catalog immediately. Commit the
    // whole set once; retrying a completed thread must not append a second copy of the same evidence.
    public async Task<int> SaveLessonsAsync(Guid threadId, string projectKey, IReadOnlyList<SaveMemoryRequest> lessons, CancellationToken cancellationToken)
    {
        if (lessons.Count == 0) return 0;
        await using var main = await dbFactory.CreateDbContextAsync(cancellationToken);
        var source = await main.Threads.AsNoTracking().Where(t => t.Id == threadId && t.Status == ThreadStatus.Completed
                && t.RolledBackAt == null && t.Project != null && t.UnitTestJson != null && t.VerificationJson != null)
            .Select(t => new { t.ProjectId, t.Project!.ProjectKey, t.Project.Name, t.GitAuthor, t.GitBranch, t.GitBaseCommit })
            .SingleOrDefaultAsync(cancellationToken);
        if (source?.ProjectId is not Guid id || string.IsNullOrWhiteSpace(source.ProjectKey) || source.ProjectKey != projectKey) return 0;
        var owner = new ProjectScope(id, source.ProjectKey, source.Name);
        await using var store = await longStore.CreateAsync(cancellationToken);
        if (await store.LongMemories.AnyAsync(m => m.Kind == MemoryKind.Lesson && m.SourceThreadId == threadId, cancellationToken)) return 0;
        var count = 0;
        foreach (var lesson in lessons.DistinctBy(l => l.Description))
        {
            if (lesson.ProjectId != id || lesson.Type != MemoryType.Project || lesson.Kind != MemoryKind.Lesson) continue;
            var label = await PrepareLabelAsync(lesson, owner, cancellationToken);
            var row = new LongMemory
            {
                Type = MemoryType.Project, ProjectId = id, ProjectKey = owner.Key, ProjectName = owner.Name,
                Description = lesson.Description, SourceThreadId = threadId,
                GitAuthor = source.GitAuthor, GitBranch = source.GitBranch, GitCommit = source.GitBaseCommit
            };
            ApplyLabel(row, label);
            store.LongMemories.Add(row);
            count++;
        }
        if (count > 0)
        {
            await store.SaveChangesAsync(cancellationToken);
            Publish("learned", null);
        }
        return count;
    }
}

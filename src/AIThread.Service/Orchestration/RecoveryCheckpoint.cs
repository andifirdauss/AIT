using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Desktop;
using AIThread.Service.Models;
using AIThread.Service.Workspace;
using Microsoft.AspNetCore.DataProtection;

namespace AIThread.Service.Orchestration;

// Only the orchestrator adds this property to the persisted JSON, never the planner. The protected payload
// authenticates the accepted plan (including contracts and permissions) and holds hashes, not file contents.
internal sealed class RecoveryCheckpoint(ProjectContext project, ThreadRun thread, IDataProtectionProvider protection)
{
    private const string Property = "_recovery";
    private const string Trailer = ",\"" + Property + "\":\"";
    private sealed record Stamp(string Plan, bool Direct, bool DocumentationOnly, Dictionary<string, string?> Files);
    internal sealed record Write(string Path, string? Original, string? After, bool Removed, DateTime? WrittenAt);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly ConcurrentDictionary<string, string?> _expected = new(Paths);
    private readonly HashSet<string> _targets = new(Paths);
    private readonly Dictionary<string, HashSet<string>> _dependencies = new(Paths);
    private Dictionary<string, string?>? _baseline;
    internal IReadOnlySet<string> Targets => _targets;
    internal bool Direct { get; private set; }
    internal bool DocumentationOnly { get; private set; }

    private IDataProtector Protector() => protection.CreateProtector("AIT.ThreadRecovery.v1", thread.Id.ToString("N"),
        EvidenceFile.Hash(JsonSerializer.Serialize(new
        {
            project.ProjectId, project.Key, Root = EvidenceFile.PathKey(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.RootPath))),
            thread.Source, thread.SessionId, thread.GitBranch, thread.GitBaseCommit, Prompt = EvidenceFile.Hash(thread.Prompt)
        })));

    internal static bool Available(string? json) => json?.Contains(Trailer, StringComparison.Ordinal) == true;

    // The detail endpoint is polled frequently. Remove only AIT's appended token, without re-parsing the plan.
    internal static string? PublicPlan(string? json)
    {
        if (json is null) return null;
        var at = json.LastIndexOf(Trailer, StringComparison.Ordinal);
        if (at >= 0 && json.EndsWith("\"}", StringComparison.Ordinal)) return string.Concat(json.AsSpan(0, at), "}");
        if (!json.Contains("\"" + Property + "\"", StringComparison.Ordinal)) return json;
        return ThreadPlan.TryParse(json, out var plan, out _) ? plan?.ToJson() : null;
    }

    internal async Task<string> StoreAsync(ThreadPlan plan, WorkspaceScope scope, ThreadRecorder recorder, CancellationToken token)
    {
        var json = plan.ToJson();
        try
        {
            // A planner can resume after a question. Never re-baseline an earlier batch against today's files.
            if (_baseline is null)
            {
                if (thread.PlanJson is not { } previous) _baseline = new(Paths);
                else if (ThreadPlan.TryParse(previous, out var earlier, out _) && earlier is not null)
                    _baseline = new(Read(earlier).Files, Paths);
                else throw Invalid();
            }
            foreach (var path in Inputs(plan, scope))
                if (!_baseline.ContainsKey(path)) _baseline.Add(path, await HashAsync(scope, path, token));

            var stamp = new Stamp(EvidenceFile.Hash(json), plan.Direct, recorder.Workflow.DocumentationOnly, _baseline);
            var payload = Protector().Protect(JsonSerializer.Serialize(stamp));
            // Keep the normal top-level tasks and contract for existing plan readers. The token is base64url.
            return string.Concat(json.AsSpan(0, json.Length - 1), Trailer, payload, "\"}");
        }
        catch (Exception ex) when (ex is AppValidationException or CryptographicException)
        {
            // Existing runs on unsupported paths can still finish, but cannot be reopened unsafely.
            recorder.Log(ActivityLevel.Warning, Lang.T("Checkpoint tidak tersedia. Jika terhenti, buat rencana baru.",
                "Checkpoint unavailable. If interrupted, create a new plan."));
            return json;
        }
    }

    private Stamp Read(ThreadPlan plan)
    {
        try
        {
            using var document = JsonDocument.Parse(thread.PlanJson!);
            if (!document.RootElement.TryGetProperty(Property, out var value) || value.ValueKind != JsonValueKind.String) throw Invalid();
            var stamp = JsonSerializer.Deserialize<Stamp>(Protector().Unprotect(value.GetString()!));
            if (stamp is null || stamp.Plan != EvidenceFile.Hash(plan.ToJson())) throw Invalid();
            return stamp;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { throw Invalid(); }
    }

    internal async Task ValidateAsync(ThreadPlan plan, IReadOnlyList<ThreadTask> rows, IReadOnlyList<Write> journal, CancellationToken token)
    {
        var stamp = Read(plan);
        Direct = stamp.Direct;
        DocumentationOnly = stamp.DocumentationOnly;
        if (!Directory.Exists(project.RootPath)) throw Invalid();
        var scope = new WorkspaceScope(project.RootPath, ProjectLocator.IgnoredDirectoriesFor(project.Stacks));
        scope.AllowWrites(plan.OutsideFolders ?? []);
        var files = new Dictionary<string, string?>(stamp.Files, Paths);
        foreach (var path in Inputs(plan, scope))
            if (!files.ContainsKey(path)) throw Invalid();

        var byKey = new Dictionary<string, ThreadTask>(StringComparer.OrdinalIgnoreCase);
        var planned = plan.Tasks.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
            if (!byKey.TryAdd(row.TaskKey, row) || !planned.Contains(row.TaskKey) && !FinalReport.IsFixTask(row.TaskKey)) throw Invalid();
        foreach (var task in plan.Tasks)
        {
            if (!byKey.TryGetValue(task.Id, out var row)) continue; // interrupted before creating the batch rows
            var dependencies = task.DependsOn is { Count: > 0 } ids ? string.Join(',', ids) : null;
            if (row.FilePath != task.File || row.TargetPath != task.To || row.Action != task.Action || row.Instruction != task.Instruction ||
                row.DependsOn != (dependencies is { Length: > 300 } ? dependencies[..300] : dependencies) ||
                row.Title != task.Title[..Math.Min(300, task.Title.Length)]) throw Invalid();
            if (row.Status != ThreadTaskStatus.Succeeded) continue;
            if ((task.DependsOn ?? []).Any(id => !byKey.TryGetValue(id, out var dependency) || dependency.Status != ThreadTaskStatus.Succeeded))
                throw Invalid();
            // After is an ordering barrier, not a required success. A later same-file repair may have already
            // succeeded despite its predecessor's failure. Replaying the old edit over that repair is unsafe.
            if ((task.After ?? []).Any(id => !byKey.TryGetValue(id, out var earlier) || earlier.Status != ThreadTaskStatus.Succeeded))
                throw new AppValidationException(Lang.T("Tugas berikutnya sudah mengubah file yang sama. Buat rencana baru agar hasilnya tidak tertimpa.",
                    "A later task already changed the same file. Create a new plan to avoid overwriting its work."));
        }

        // A persisted write without a corresponding completed task can be a crash between writing and recording
        // success. Never apply it twice or infer success from the file alone (especially a two-file operation).
        var completed = new Dictionary<string, DateTime>(Paths);
        foreach (var row in rows.Where(r => r.Status == ThreadTaskStatus.Succeeded))
        {
            if (row.CompletedAt is not { } ended) throw Invalid();
            Record(row.FilePath);
            if (row.TargetPath is { } destination) Record(destination);
            void Record(string name)
            {
                if (!scope.TryResolveForWrite(name, out var path, out _)) throw Invalid();
                if (completed.GetValueOrDefault(path) < ended) completed[path] = ended;
            }
        }
        foreach (var write in journal)
        {
            if (!scope.TryResolveForWrite(write.Path, out var path, out _) || scope.ToDisplay(path) != write.Path) throw Invalid();
            if (files.TryGetValue(path, out var baseline) && baseline != write.Original) throw Conflict();
            if (write.After is null && !write.Removed) continue; // interrupted before writing; baseline must still match
            if (!completed.Remove(path, out var ended) || write.WrittenAt is null || write.WrittenAt > ended) throw Invalid();
            // Prior verification may have written a file outside the plan. Check it, but do not authorize new edits to it.
            files[path] = write.Removed ? null : write.After;
        }
        if (completed.Count != 0) throw Invalid();
        foreach (var (path, expected) in files)
        {
            if (await HashAsync(scope, path, token) != expected) throw Conflict();
            _expected[path] = expected;
        }
        // Only rehash the prerequisites of the target being written while holding its file lock. A retry can
        // finish dependencies itself, so compare those against the latest journaled hash, not the old baseline.
        var byId = plan.Tasks.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var task in plan.Tasks)
        {
            var dependencies = new HashSet<string>(Paths) { scope.FromStored(ProjectKeyResolver.OverrideFile) };
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(task);
            Add(task.File);
            if (task.To is { } to) Add(to);

            void Collect(PlanTask current)
            {
                if (!visited.Add(current.Id)) return;
                foreach (var reference in current.Context ?? [])
                {
                    if (!scope.TryResolveForRead(reference.File, out var path, out _)) throw Invalid();
                    dependencies.Add(path);
                }
                foreach (var id in (current.DependsOn ?? []).Concat(current.After ?? []))
                {
                    if (!byId.TryGetValue(id, out var parent)) throw Invalid();
                    dependencies.Add(scope.FromStored(parent.File));
                    if (parent.To is { } destination) dependencies.Add(scope.FromStored(destination));
                    Collect(parent);
                }
            }
            void Add(string name)
            {
                var path = scope.FromStored(name);
                if (!_dependencies.TryGetValue(path, out var paths)) _dependencies[path] = paths = new(Paths);
                paths.UnionWith(dependencies);
                paths.Remove(path);
            }
        }
    }

    private IEnumerable<string> Inputs(ThreadPlan plan, WorkspaceScope scope)
    {
        yield return Path.Combine(scope.Root, ProjectKeyResolver.OverrideFile.Replace('/', Path.DirectorySeparatorChar));
        foreach (var task in plan.Tasks)
        {
            yield return Target(task.File);
            if (task.To is { } to) yield return Target(to);
            foreach (var reference in task.Context ?? [])
            {
                if (!scope.TryResolveForRead(reference.File, out var path, out _)) throw Invalid();
                yield return path;
            }
        }
        string Target(string name)
        {
            if (!scope.TryResolveForWrite(name, out var full, out _) || scope.IsIgnoredPath(name) || scope.ToDisplay(full) != name) throw Invalid();
            _targets.Add(full);
            return full;
        }
    }

    private async Task<string?> HashAsync(WorkspaceScope scope, string path, CancellationToken token)
    {
        try
        {
            if (_targets.Contains(path))
            {
                if (!ThreadArtifactPaths.CanArchive(scope, path)) throw Conflict();
            }
            else
            {
                DesktopStore.CheckPath(path);
                if (!scope.TryResolveForRead(path, out _, out _) || Directory.Exists(path)) throw Conflict();
            }
            await using var input = File.OpenRead(path);
            if (!ThreadArtifactPaths.SingleLink(input.SafeFileHandle)) throw Conflict();
            return Convert.ToHexString(await SHA256.HashDataAsync(input, token));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { throw Conflict(); }
    }

    internal async Task BeforeWriteAsync(WorkspaceScope scope, string path)
    {
        try
        {
            if (!_targets.Contains(path) || !_expected.TryGetValue(path, out var hash)) throw Conflict();
            if (_dependencies.TryGetValue(path, out var inputs))
                foreach (var dependency in inputs)
                    if (await HashAsync(scope, dependency, CancellationToken.None) != _expected[dependency]) throw Conflict();
            if (await HashAsync(scope, path, CancellationToken.None) != hash) throw Conflict();
        }
        catch (AppValidationException ex) { throw new OrchestrationException(ex.Message); }
    }

    internal void Written(string path, string? hash) => _expected[path] = hash;

    private static AppValidationException Conflict() => new(Lang.T(
        "File target atau dependensi berubah di luar thread atau tidak dapat diperiksa. Buat rencana baru.",
        "A target or dependency changed outside this thread or cannot be checked. Create a new plan."));

    private static AppValidationException Invalid() => new(Lang.T(
        "Checkpoint tidak tersedia atau tidak cocok dengan proyek, rencana, atau hasil tugas. Buat rencana baru.",
        "The checkpoint is missing or does not match the project, plan, or task results. Create a new plan."));
}

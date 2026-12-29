using System.Text.RegularExpressions;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Structure;

namespace AIThread.Service.Orchestration;

// No project walk, semantic solution load, DB, scanner queue, command or model. Work only on the
// prompt's indexed candidates. Normal tool calls never wait for (or trust the freshness of) a hint.
internal sealed class PlannerPreparation : IAsyncDisposable
{
    private const int MaxFileBytes = 128 * 1024;
    private static readonly SemaphoreSlim Slots = new(2, 2);
    private readonly CancellationTokenSource _stop;
    private readonly Task _worker;
    private readonly WorkspaceScope _scope;

    private PlannerPreparation(PlannerInput input, WorkflowContext workflow, ISecretGuard secrets, StructureSnapshot? snapshot, CancellationToken token)
    {
        _scope = input.Scope;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        _stop.CancelAfter(TimeSpan.FromSeconds(2));
        _worker = Task.Run(async () =>
        {
            try { await PrepareAsync(input, workflow, secrets, snapshot, _stop.Token); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            finally { Slots.Release(); }
        });
    }

    internal static PlannerPreparation? Start(PlannerInput input, WorkflowContext workflow, ISecretGuard secrets,
        ICodeStructureService structure, CancellationToken cancellationToken)
    {
        if (input.LabelsFromSession is not null || (input.Files is not { Count: > 0 } && input.CodeMap is not { Count: > 0 }) ||
            cancellationToken.IsCancellationRequested || secrets.EvidenceScope is null) return null;
        var snapshot = structure.CurrentSnapshot(input.Project.ProjectId);
        return Slots.Wait(0) ? new(input, workflow, secrets, snapshot, cancellationToken) : null;
    }

    internal static async Task PrepareAsync(PlannerInput input, WorkflowContext workflow, ISecretGuard secrets,
        StructureSnapshot? snapshot, CancellationToken cancellationToken)
    {
        var scope = input.Scope;
        cancellationToken.ThrowIfCancellationRequested();
        scope.PreparedOutlines ??= new();
        var max = workflow.Path switch { WorkflowPath.Fast => 1, WorkflowPath.Deep => 6, _ => 3 };
        var candidates = (input.Files ?? []).Take(max).Concat((input.CodeMap ?? []).Take(max).Select(h => h.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(max);
        var prompt = input.Request.Prompt;
        var names = CodeMapHeuristics.References(prompt[..Math.Min(4_000, prompt.Length)], 8).Identifiers;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var epoch = workflow.Evidence.Epoch;
            try
            {
                if (OutlineLanguages.Of(candidate) is not { } language ||
                    EvidenceFile.Open(scope, candidate, secrets, MaxFileBytes) is not { } file || file.Version.Guard is null) continue;
                var indexed = snapshot?.Files.GetValueOrDefault(file.Display);
                if (indexed?.ThirdParty == true) continue;
                string content;
                await using (var stream = File.OpenRead(file.Full))
                {
                    if (stream.Length is <= 0 or > MaxFileBytes) continue;
                    var bytes = new byte[(int)stream.Length];
                    await stream.ReadExactlyAsync(bytes, cancellationToken);
                    if (Array.IndexOf(bytes, (byte)0) >= 0 || FileJournal.Hash(bytes) != file.Version.Content) continue;
                    var offset = bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble) ? 3 : 0;
                    content = System.Text.Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
                }
                var normalized = TextFileIo.NormalizeNewLines(content);
                var keys = file.Version.Policy.Length == 0 ? SecretPolicy.Empty.Keys : SecretPolicy.Load(scope.Root).Keys;
                if (normalized.Length == 0 || !secrets.CanPrepare(file.Full, normalized, keys) || !secrets.CanPrepare(file.Full, file.Full, keys)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                var hash = StructureFile.Stamp(content);
                var outline = indexed is { Outline: { } known } && indexed.Language == language && indexed.ContentHash == hash
                    ? known : OutlineLanguages.Outline(language, content);
                cancellationToken.ThrowIfCancellationRequested();
                var lines = WorkspaceTools.SplitLines(normalized);
                var name = names.FirstOrDefault(n => content.Contains(n, StringComparison.Ordinal))
                    ?? outline.Types.FirstOrDefault()?.Name ?? outline.Functions.FirstOrDefault()?.Name;
                var references = language == OutlineLanguages.CSharp && name is not null
                    ? CSharpSymbols.FindReferences(normalized, name) : null;
                cancellationToken.ThrowIfCancellationRequested();
                if (workflow.Evidence.Epoch != epoch || EvidenceFile.Open(scope, candidate, secrets, MaxFileBytes) != file) continue;
                scope.PreparedOutlines.TryAdd(file.Full, (hash, outline));
                if (references is { Count: > 0 and <= 120 } && name is not null)
                {
                    scope.PreparedReferences ??= new();
                    scope.PreparedReferences.TryAdd(file.Full, (ReferenceEquals(normalized, content) ? hash : StructureFile.Stamp(normalized), name, references));
                }
                // Warm the first window and up to two named declarations outside it. Split long
                // windows rather than claiming that a truncated tool result covered all of its lines.
                var last = Math.Min(lines.Length, WorkspaceTools.MaxReadLines);
                Save(1, last);
                if (lines.Length > last && names.Count != 0)
                    foreach (var span in FunctionSpans.Of(outline).Where(s => s.Line > last && names.Contains(s.Name)).Take(2))
                        Save(span.Line, Math.Min(lines.Length, Math.Min(span.EndLine, span.Line + 249)));

                void Save(int start, int end)
                {
                    var length = 0;
                    for (var i = start; i <= end; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var cost = lines[i - 1].Length + 10;
                        if (length + cost > WorkspaceTools.MaxOutputChars)
                        {
                            if (i > start) workflow.Evidence.Save(file, new(start, lines.Length, false, lines[(start - 1)..(i - 1)], length), epoch);
                            start = cost > WorkspaceTools.MaxOutputChars ? i + 1 : i;
                            length = 0;
                        }
                        if (i >= start) length += cost;
                    }
                    if (start <= end) workflow.Evidence.Save(file, new(start, lines.Length, false,
                        start == 1 && end == lines.Length ? lines : lines[(start - 1)..end], length), epoch);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or RegexMatchTimeoutException or ArgumentException)
            {
                // An unusable hint leaves the normal planner read path intact.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _stop.CancelAsync();
            await _worker;
        }
        finally
        {
            _scope.PreparedOutlines = null;
            _scope.PreparedReferences = null;
            _stop.Dispose();
        }
    }
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.CliBackend;
using AIThread.Service.Desktop;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Desktop;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

// A paired, one-shot executor probe, not a thread rerun. The only scratch workspace is an immutable,
// masked TextFileState. EditApplier returns a new string which never feeds another call or leaves this method.
internal static partial class WorkflowLiveComparison
{
    private const int MaxFileBytes = 32 * 1024;
    private const int MaxInstructionChars = 8_192;
    private const int MaxResponseChars = 32 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Sample(string Prompt, TextFileState Original);

    internal static async Task<WorkflowLiveDto> RunAsync(IDbContextFactory<AIThreadDbContext> dbFactory,
        INodeService nodes, INineRouterService router, INodeConcurrencyLimiter limiter, ISecretGuard secrets,
        WorkflowLiveRequest request, CancellationToken cancellationToken)
    {
        if (!request.Consent)
            throw new AppValidationException(Lang.T("Setujui pengiriman tugas tersamarkan ke kedua model dan kemungkinan biaya terlebih dahulu.",
                "First consent to sending masked tasks to both models and possible charges."));
        if (request.MaxTasks is < 1 or > 3)
            throw new AppValidationException(Lang.T("Pilih 1 hingga 3 tugas.", "Choose 1 to 3 tasks."));
        if (request.FirstNodeId == request.SecondNodeId)
            throw new AppValidationException(Lang.T("Pilih dua node berbeda.", "Choose two different nodes."));

        var active = await nodes.GetActiveAsync(NodeRole.Executor, cancellationToken);
        AiNode Select(Guid id) => active.FirstOrDefault(n => n.Id == id && !string.IsNullOrWhiteSpace(n.Model)
            && !CliModelId.IsCli(n.Model.Trim()) && secrets.Redact(n.Model) == n.Model
            && SecretRules.Redact(n.Model, true, null, static (_, _) => "") == n.Model)
            ?? throw new AppValidationException(Lang.T("Pilih dua node Executor aktif dengan model 9router, bukan CLI.",
                "Choose two active Executor nodes with 9router models, not CLI models."));
        var first = Select(request.FirstNodeId);
        var second = Select(request.SecondNodeId);
        var samples = await ReadSamplesAsync(dbFactory, request, secrets, cancellationToken);
        if (samples.Count == 0)
            throw new AppValidationException(Lang.T("Tidak ada tugas edit atau pembuatan file dengan snapshot asli yang aman untuk dibandingkan.",
                "No edit or create task has a safe original snapshot to compare."));

        // Same prompt and output budget for both models. Do not load node instructions, skills, plan references,
        // memory, follow-up edits or the original answer. Sequential calls avoid making the two compete for slots.
        var maxTokens = Math.Min(2048, Math.Min(first.MaxTokens, second.MaxTokens));
        var a = await MeasureAsync(first, samples, maxTokens, router, limiter, cancellationToken);
        var b = await MeasureAsync(second, samples, maxTokens, router, limiter, cancellationToken);
        return new(request.ThreadId, samples.Count, [a, b]);
    }

    private static async Task<List<Sample>> ReadSamplesAsync(IDbContextFactory<AIThreadDbContext> dbFactory,
        WorkflowLiveRequest request, ISecretGuard secrets, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (!secrets.Enabled || !await db.SystemSettings.AsNoTracking().AnyAsync(s => s.Id == SystemSetting.SingletonId
            && s.SecretMaskingEnabled, cancellationToken))
            throw new AppValidationException(Lang.T("Aktifkan penyamaran secret sebelum membandingkan.",
                "Enable secret masking before comparing."));
        var root = await db.Threads.AsNoTracking().Where(t => t.Id == request.ThreadId && t.Status == ThreadStatus.Completed
                && t.CompletedAt != null && t.RolledBackAt == null && t.ProjectId != null)
            .Select(t => t.Project!.RootPath).SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(root))
            throw new AppValidationException(Lang.T("Pilih thread proyek yang sudah selesai.", "Select a completed project thread."));

        // The current project supplies only the secret policy; never open a target or reference in the checkout.
        DesktopStore.CheckPath(Path.Combine(root, ProjectKeyResolver.OverrideFile));
        if (!Directory.Exists(root))
            throw new AppValidationException(Lang.T("Folder proyek tidak tersedia untuk memeriksa aturan secret.",
                "The project folder is unavailable for checking secret rules."));
        var policy = SecretPolicy.Load(root);
        var mask = new ScratchMask(policy, secrets);
        var tasks = db.ThreadTasks.AsNoTracking().Where(t => t.ThreadRunId == request.ThreadId && t.Status == ThreadTaskStatus.Succeeded);
        var rows = from task in tasks
                   join snapshot in db.ThreadFileSnapshots.AsNoTracking()
                       on new { task.ThreadRunId, task.FilePath } equals new { snapshot.ThreadRunId, snapshot.FilePath }
                   where task.Instruction.Length <= MaxInstructionChars
                       && ((task.Action == PlanTask.Create && !snapshot.Existed && snapshot.OriginalContent == null)
                           || (task.Action == PlanTask.Edit && snapshot.Existed && snapshot.OriginalContent != null
                               && snapshot.OriginalContent.Length <= MaxFileBytes))
                       // The journal contains the state before the first write, never a later fix's input.
                       && !tasks.Any(prior => prior.Order < task.Order && (prior.FilePath == task.FilePath || prior.TargetPath == task.FilePath))
                   orderby task.Order, task.Id
                   select new { task.FilePath, task.Title, task.Instruction, snapshot.Existed, snapshot.OriginalContent, snapshot.OriginalHash };
        var samples = new List<Sample>(request.MaxTasks);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await foreach (var row in rows.Take(100).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var path = row.FilePath;
            if (!seen.Add(path) || path.Contains('\\') || !HubWatchPaths.IsCandidate(path) || policy.Denies(path)
                || SecretPaths.IsProtected(Path.Combine(root, path), null, null) || string.IsNullOrWhiteSpace(row.Instruction)) continue;
            var bytes = row.OriginalContent;
            if (bytes != null && (bytes.AsSpan().Contains((byte)0) || row.OriginalHash != null
                && !string.Equals(FileJournal.Hash(bytes), row.OriginalHash, StringComparison.OrdinalIgnoreCase))) continue;
            try
            {
                var text = bytes == null ? "" : TextFileIo.NormalizeNewLines(Utf8.GetString(bytes).TrimStart('\uFEFF'));
                var content = mask.Apply(text);
                var instruction = mask.Apply(row.Instruction);
                var title = mask.Apply(row.Title);
                if (mask.Apply(path) != path || content.Length > MaxFileBytes * 2 || instruction.Length > MaxInstructionChars * 2) continue;
                var action = row.Existed ? "edit an existing file" : "create a new file";
                var source = row.Existed ? $"```\n{content}\n```" : "(the file does not exist yet)";
                var prompt = $"Target file: {path}\nAction: {action}\n# Task: {title}\n## Instruction\n{instruction}\n\n## Current content\n{source}";
                samples.Add(new(prompt, new TextFileState(row.Existed, content, false, "\n")));
                if (samples.Count == request.MaxTasks) break;
            }
            catch (Exception ex) when (ex is DecoderFallbackException or RegexMatchTimeoutException)
            {
                // An undecodable or unmaskable sample must never reach either model.
                continue;
            }
        }
        // A distinctive value identified by the last snapshot might also occur in the first instruction.
        // Mask these before either node sees a prompt, even if the machine allow-list would expose them.
        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            samples[i] = new(mask.Finish(sample.Prompt), sample.Original with { Content = mask.Finish(sample.Original.Content) });
        }
        return samples;
    }

    // Never add historical credentials to the process-wide vault. The opaque identifiers below are valid
    // only in this comparison; mapping and all input strings go out of scope before the first model call.
    private sealed class ScratchMask(SecretPolicy policy, ISecretGuard secrets)
    {
        private readonly Dictionary<string, string> _tokens = new(StringComparer.Ordinal);

        private string Token(string label, string value)
        {
            if (_tokens.TryGetValue(value, out var token)) return token;
            if (_tokens.Count >= 128)
                throw new AppValidationException(Lang.T("Terlalu banyak nilai sensitif untuk dibandingkan.",
                    "Too many sensitive values for comparison."));
            return _tokens[value] = SecretRules.Placeholder(label, Guid.NewGuid().ToString("N")[..10]);
        }

        public string Apply(string text)
        {
            var masked = SecretRules.Redact(text, true, policy.Keys, Token);
            masked = Authorization().Replace(masked, m => Token("authorization", m.Value));
            return InlineSecret().Replace(masked, m =>
            {
                if (!m.Groups["key"].Success) return m.Value;
                var key = m.Groups["key"].Value;
                var value = m.Groups["value"].Value;
                if (!SecretRules.IsSecretKey(key, policy.Keys) || value.Contains(SecretRules.PlaceholderPrefix, StringComparison.Ordinal)) return m.Value;
                return m.Value[..^value.Length] + Token(key, value);
            });
        }

        private KeyValuePair<string, string>[]? _distinctive;

        public string Finish(string text)
        {
            _distinctive ??= _tokens.Where(pair => SecretRules.IsDistinctive(pair.Key))
                .OrderByDescending(pair => pair.Key.Length).ToArray();
            foreach (var (value, token) in _distinctive) text = text.Replace(value, token, StringComparison.Ordinal);
            return secrets.Redact(text);
        }
    }

    [GeneratedRegex("""\{\{AIT_SECRET:[\w.-]+:[0-9a-f]{10}\}\}|\b(?<key>[\w.-]{1,128})["']?[ \t]*[=:][ \t]*(?<value>"[^"\r\n]*"|'[^'\r\n]*'|[^\s]+)""", RegexOptions.CultureInvariant, 500)]
    private static partial Regex InlineSecret();

    [GeneratedRegex(@"\b(?:Bearer|Basic)[ \t]+[a-zA-Z0-9_.~+/=-]{4,}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 500)]
    private static partial Regex Authorization();

    private static async Task<WorkflowLiveNodeDto> MeasureAsync(AiNode node, List<Sample> samples, int maxTokens,
        INineRouterService router, INodeConcurrencyLimiter limiter, CancellationToken cancellationToken)
    {
        int applicable = 0, errors = 0;
        long tokens = 0;
        var elapsed = new Stopwatch();
        foreach (var sample in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            ChatCompletionResult reply;
            elapsed.Start();
            try
            {
                using var slot = await limiter.AcquireAsync(node, timeout.Token);
                reply = await router.ChatAsync(new ChatCompletionRequest
                {
                    Model = node.Model,
                    Messages = [ChatMessages.System(AgentPrompts.Executor), ChatMessages.User(sample.Prompt)],
                    MaxTokens = maxTokens,
                    Temperature = node.Temperature,
                    IsolatedComparison = true
                }, cancellationToken: timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
            }
            catch (Exception ex) when (ex is NineRouterException or HttpRequestException or IOException or JsonException
                or TimeoutException or OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                errors++;
                continue;
            }
            finally { elapsed.Stop(); }
            cancellationToken.ThrowIfCancellationRequested();
            tokens += (long)reply.PromptTokens + reply.CompletionTokens;
            if (Applicable(sample.Original, reply)) applicable++;
        }
        return new(node.Id, node.Model, applicable, errors, elapsed.ElapsedMilliseconds, tokens);
    }

    private static bool Applicable(TextFileState original, ChatCompletionResult reply)
    {
        if (reply.ToolCalls.Count != 0 || reply.FinishReason is "length" or "content_filter" || reply.Content.Length > MaxResponseChars
            || reply.Content.Contains('\0')) return false;
        // EditApplier can copy a matching line's indentation to each inserted line. Bound that expansion
        // as well as the number and size of blocks accepted from the provider.
        foreach (var line in original.Content.AsSpan().EnumerateLines())
            if (line.Length - line.TrimStart().Length > 256) return false;
        var lines = 0;
        foreach (var line in reply.Content.AsSpan().EnumerateLines())
            if (++lines > 1024 || line.Length > 4096 || line.Length - line.TrimStart().Length > 256) return false;
        var edit = EditBlockParser.Parse(reply.Content);
        if (edit.Errors.Count != 0 || edit.Blocks.Count is 0 or > 32) return false;
        if (!original.Exists && (edit.Blocks.Count != 1 || !edit.Blocks[0].IsWholeFile || string.IsNullOrWhiteSpace(edit.Blocks[0].Replace))) return false;
        var result = EditApplier.Apply(original, edit.Blocks);
        if (!result.Success || result.Content == original.Content) return false;
        // Never restore secrets, and do not count a patch which lost, invented or duplicated a placeholder.
        if (!result.Content.Contains(SecretRules.PlaceholderPrefix, StringComparison.Ordinal))
            return !original.Content.Contains(SecretRules.PlaceholderPrefix, StringComparison.Ordinal);
        return !SecretRules.ReplacePlaceholders(result.Content, static (_, _) => "").Contains(SecretRules.PlaceholderPrefix, StringComparison.Ordinal)
            && SecretRules.Placeholders(original.Content).OrderBy(p => p.Placeholder, StringComparer.Ordinal)
                .SequenceEqual(SecretRules.Placeholders(result.Content).OrderBy(p => p.Placeholder, StringComparer.Ordinal));
    }
}

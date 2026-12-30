using System.Text;
using System.Text.RegularExpressions;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

// Append-only clients get one summary per completed stage. A live observer renders those stages
// out of band, but the anchor, warnings and answer still belong in the conversation.
public sealed partial class ClientProgress(IThreadObserver observer, bool showProgress)
{
    public ClientProgress(IThreadObserver observer, RuntimeSettings settings)
        : this(observer, settings.StreamProgressToClient) { }

    private const int Width = 78;
    private const string Fence = "````";
    private readonly bool _showStages = showProgress && observer is not ILiveProgressObserver;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly StringBuilder _transcript = new();
    private bool _anyOutput;
    private bool _fenceOpen;
    private bool _finalStarted;

    public string Transcript
    {
        get
        {
            lock (_transcript) return _transcript.ToString();
        }
    }

    // Written even when progress is hidden: the context keeper finds earlier threads through this line (ThreadAnchor).
    public Task AnchorAsync(string projectName, Guid threadId, CancellationToken cancellationToken)
    {
        if (observer is ILiveProgressObserver live)
        {
            try { live.Bind(threadId); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Correlation is optional. A broken monitor must not interrupt the answer.
            }
        }
        return WriteAsync(ThreadAnchor.Line(projectName, threadId) + "\n", isFinal: false, cancellationToken);
    }

    public Task TransientAsync(string text, CancellationToken cancellationToken) =>
        _showStages ? NoticeAsync(text, cancellationToken) : Task.CompletedTask;

    public Task NoticeAsync(string text, CancellationToken cancellationToken) =>
        WriteAsync(Clean(text) + "\n", isFinal: false, cancellationToken, isProgress: true);

    internal Task StageAsync(string title, string result, long ms, CancellationToken token) =>
        _showStages ? NoticeAsync($"{title,-13}{result} · {ThreadProgress.Duration(ms)}", token) : Task.CompletedTask;

    internal Task ExecutionAsync(ExecutionSummary execution, CancellationToken token)
    {
        if (!_showStages) return Task.CompletedTask;
        var total = execution.Results.Count;
        var succeeded = execution.Results.Count(t => t.Status == ThreadTaskStatus.Succeeded);
        var title = Lang.T("Eksekusi", "Execution").PadRight(13);
        var result = Lang.T($"{succeeded}/{total} berhasil", $"{succeeded}/{total} succeeded");
        var tasks = execution.Results.Select(t => ThreadProgress.TaskOf(t.TaskKey, t.File, t.Status, t.StartedAt, t.CompletedAt)).ToArray();
        var output = new StringBuilder(title).Append(result).Append(" · ").Append(ThreadProgress.Duration(execution.WallMs));
        foreach (var line in ThreadProgress.Timeline(tasks, Width - 3, DateTime.UtcNow))
            output.Append("\n   ").Append(line);
        return NoticeAsync(output.ToString(), token);
    }

    public Task FinalAsync(string delta, CancellationToken cancellationToken) =>
        string.IsNullOrEmpty(delta) ? Task.CompletedTask : WriteAsync(delta, isFinal: true, cancellationToken);

    // Closes the progress block when the thread ends without a final answer (cancelled), so the client's
    // Markdown is not left inside an open block.
    public async Task CloseAsync()
    {
        await _lock.WaitAsync(CancellationToken.None);
        try
        {
            if (_fenceOpen && !_finalStarted)
            {
                _fenceOpen = false;
                await EmitAsync(Fence + "\n", isFinal: false, CancellationToken.None);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    // Preserve alignment from the common timeline. Never wrap a task into another row, or allow a
    // file name or diagnostic to close the progress block or inject terminal controls.
    private static string Clean(string text)
    {
        var clean = text.Replace("`", string.Empty).Replace("\r", string.Empty).Replace('\t', ' ');
        return clean.Contains('\x1b') ? EscapeSequence().Replace(clean, string.Empty) : clean;
    }

    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~])?")]
    private static partial Regex EscapeSequence();

    private async Task WriteAsync(string text, bool isFinal, CancellationToken cancellationToken, bool isProgress = false)
    {
        await _lock.WaitAsync(CancellationToken.None);
        try
        {
            if (isFinal)
            {
                if (!_finalStarted)
                {
                    _finalStarted = true;
                    if (_anyOutput) await EmitAsync(_fenceOpen ? Fence + "\n\n" : "\n", isFinal: true, cancellationToken);
                    _fenceOpen = false;
                }
                await EmitAsync(text, isFinal: true, cancellationToken);
                return;
            }

            // The answer is being written; a late progress line would land inside it.
            if (_finalStarted) return;
            _anyOutput = true;
            if (!isProgress && _fenceOpen)
            {
                text = Fence + "\n\n" + text;
                _fenceOpen = false;
            }
            if (isProgress && !_fenceOpen)
            {
                _fenceOpen = true;
                text = Fence + "text\n" + text;
            }
            await EmitAsync(text, isFinal: false, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task EmitAsync(string text, bool isFinal, CancellationToken cancellationToken)
    {
        lock (_transcript) _transcript.Append(text);
        try
        {
            if (isFinal) await observer.OnFinalDeltaAsync(text, cancellationToken);
            else await observer.OnProgressAsync(text, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The client stopped listening; the thread keeps its own record.
        }
    }
}

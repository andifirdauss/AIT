using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Orchestration;

namespace AIThread.UI.Hosting.Chat;

// One follow owns one snapshot. Opening /progress changes only the view, not the subscription or its clocks.
public sealed class ChatThreadState(Guid threadId, bool history = false)
{
    private const string Command = "/progress";
    private DateTime _observed;
    private DateTime _lastWork;
    private DateTime _lastDraw;
    private DateTime _requestAt;
    private bool _immediate = true;
    private bool _shown;

    public Guid ThreadId { get; } = threadId;
    public ThreadProgressDto? Progress { get; private set; }
    public ThreadStatus Status => Progress?.Status ?? ThreadStatus.Pending;
    public bool IsFinal => IsFinalStatus(Status);
    public bool History { get; } = history;
    public bool Overlay { get; private set; } = history;
    public string Input { get; private set; } = string.Empty;
    public string? Notice
    {
        get;
        set
        {
            field = value;
            _immediate = true;
        }
    }
    public bool Disconnected { get; private set; }
    public DateTime AsOf { get; private set; }
    public int Scroll { get; private set; }

    public static bool IsFinalStatus(ThreadStatus status) => ThreadProgress.IsFinal(status);

    public static ThreadProgressDto Snapshot(ThreadDetailDto detail) =>
        ThreadProgress.FromDetail(detail.Progress is { } p && p.ThreadId != detail.Summary.Id ? detail with { Progress = null } : detail);

    public bool Apply(ThreadProgressDto snapshot, DateTime now)
    {
        if (snapshot.ThreadId != ThreadId) return false;
        var entered = Progress is null || Status != snapshot.Status;
        if (Progress is null) _requestAt = snapshot.CreatedAt == default ? now : snapshot.CreatedAt;
        if (entered) _observed = now;
        if (snapshot.Activity is { Urgent: true }) _shown = true;
        if (entered || Disconnected || snapshot.Activity is { Urgent: true } && snapshot.Activity != Progress?.Activity)
            _immediate = true;
        Progress = snapshot;
        Disconnected = false;
        AsOf = now;
        _lastWork = snapshot.Activity?.At ?? _observed;
        foreach (var task in snapshot.Tasks)
        {
            if (task.StartedAt is { } start && start > _lastWork) _lastWork = start;
            if (task.CompletedAt is { } end && end > _lastWork) _lastWork = end;
        }
        return true;
    }

    public void Disconnect()
    {
        if (!Disconnected) _immediate = true;
        Disconnected = true;
    }

    // Changes within a stage are coalesced. Keys, urgent events and transitions bypass the half-second gate.
    public bool ShouldDraw(DateTime now)
    {
        if (!_immediate)
        {
            if (IsFinal || Disconnected) return false;
            bool Crossed(DateTime at) => _lastDraw < at && at <= now;
            if (now - _lastDraw < TimeSpan.FromMilliseconds(500) && !Crossed(_requestAt.AddSeconds(2))
                && !Crossed(_requestAt.AddSeconds(5)) && !Crossed(_lastWork.AddSeconds(30))) return false;
        }
        _lastDraw = now;
        _immediate = false;
        return true;
    }

    public bool ShowStage(DateTime now) => Overlay || !IsFinal && Progress is { Enabled: true } &&
        (_shown || Disconnected || now - _requestAt >= TimeSpan.FromSeconds(2));

    public string StageTime(DateTime now)
    {
        var start = Progress?.Activity?.StageStartedAt;
        if (start is { } at && at != default) return Elapsed(at, now);
        var observed = Elapsed(_observed, now);
        return Lang.T($"dipantau {observed}", $"observed {observed}");
    }

    public string? Detail(DateTime now)
    {
        if (Progress is not { } p || IsFinal || Disconnected) return null;
        if (!Overlay && p.Activity is not { Urgent: true } && now - _requestAt < TimeSpan.FromSeconds(5)) return null;
        var detail = p.Activity?.Detail;
        if (p.Activity is { Urgent: true }) return detail;
        if (Status == ThreadStatus.Verifying && p.FixRounds > 0 && string.IsNullOrWhiteSpace(detail))
            detail = Lang.T($"Putaran perbaikan {p.FixRounds}", $"Fix round {p.FixRounds}");
        if (Status == ThreadStatus.Planning && p.Tasks.Any(t => !t.Fix && t.StartedAt.HasValue))
        {
            var done = p.Tasks.Count(t => !t.Fix && t.Status == ThreadTaskStatus.Succeeded);
            var active = p.Tasks.Count(t => !t.Fix && t.Status == ThreadTaskStatus.Running);
            detail = Lang.T($"Eksekusi paralel · {active} berjalan · {done} berhasil", $"Parallel execution · {active} running · {done} succeeded");
        }
        if (now - _lastWork < TimeSpan.FromSeconds(30)) return detail;
        var elapsed = Elapsed(_lastWork, now);
        var last = detail ?? p.Activity?.Text;
        return Lang.T($"Aktivitas terakhir {elapsed} lalu", $"Last activity {elapsed} ago") + (string.IsNullOrWhiteSpace(last) ? "" : $" · {last}");
    }

    internal static string Elapsed(DateTime from, DateTime to) => ThreadProgress.Duration(Math.Max(0, (long)(to - from).TotalMilliseconds));

    // Return true only when the key belongs to the local command or overlay. In particular the first Esc closes it;
    // a second Esc belongs to the follower (detach). An invalid slash command is discarded, never sent to the model.
    public bool HandleKey(ConsoleKeyInfo key)
    {
        if (Overlay)
        {
            switch (key.Key)
            {
                case ConsoleKey.Escape:
                    if (History) return false;
                    CloseOverlay();
                    break;
                case ConsoleKey.UpArrow: Scroll++; break;
                case ConsoleKey.DownArrow: Scroll = Math.Max(0, Scroll - 1); break;
                default: return false;
            }
        }
        else if (Input.Length == 0)
        {
            if (key.KeyChar != '/') return false;
            Input = "/";
        }
        else if (key.Key == ConsoleKey.Enter)
        {
            Overlay = string.Equals(Input, Command, StringComparison.OrdinalIgnoreCase);
            Input = string.Empty;
        }
        else if (key.Key == ConsoleKey.Escape) Input = string.Empty;
        else if (key.Key == ConsoleKey.Backspace) Input = Input[..^1];
        else if (key.Key == ConsoleKey.Tab && Command.StartsWith(Input, StringComparison.OrdinalIgnoreCase)) Input = Command;
        else if (!char.IsControl(key.KeyChar) && Input.Length <= Command.Length) Input += key.KeyChar;
        _immediate = true;
        return true;
    }

    internal void CloseOverlay()
    {
        Overlay = false;
        Scroll = 0;
        _immediate = true;
    }

    internal void ClampScroll(int maximum) => Scroll = Math.Min(Scroll, maximum);

    // API reports may use either JSON or .NET casing.
    internal static string? Text(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    _ => property.Value.GetRawText()
                };
        return null;
    }
}

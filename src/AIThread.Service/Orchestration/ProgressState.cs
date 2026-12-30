using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

// Lifetime is one registry registration, not the process or project. Events need no disk writes.
internal sealed class ProgressState
{
    private readonly Lock _gate = new();
    private readonly DateTime _started = DateTime.UtcNow;
    private ProgressActivityDto? _activity;
    private ThreadStatus _stage = ThreadStatus.Pending;

    internal bool IsStarting { get { lock (_gate) return _stage == ThreadStatus.Pending; } }

    internal ProgressActivityDto? Snapshot(ThreadStatus status)
    {
        lock (_gate) return _stage == status ? _activity : null;
    }

    internal void Transition(ThreadRun thread, ThreadStatus previous, DateTime now)
    {
        lock (_gate)
        {
            // Preserve elapsed time even if a failed/cancelled stage never reached its normal closing code.
            if (thread.Status is ThreadStatus.Failed or ThreadStatus.Cancelled && previous == _stage && _activity is { } last)
            {
                var elapsed = Math.Max(0, (long)(now - last.StageStartedAt).TotalMilliseconds);
                switch (previous)
                {
                    case ThreadStatus.Planning: thread.PlanningMs ??= elapsed; break;
                    case ThreadStatus.Executing: thread.ExecutionWallMs ??= elapsed; break;
                    case ThreadStatus.Verifying: thread.VerificationMs ??= elapsed; break;
                    case ThreadStatus.Testing: thread.TestingMs ??= elapsed; break;
                    case ThreadStatus.Wrapping: thread.WrappingMs ??= elapsed; break;
                }
            }
            _stage = thread.Status;
            var text = _stage switch
            {
                ThreadStatus.Planning => Lang.T("Menganalisis permintaan", "Analyzing the request"),
                ThreadStatus.Executing => Lang.T("Menjalankan tugas", "Running tasks"),
                ThreadStatus.Verifying => Lang.T("Memeriksa perubahan", "Checking changes"),
                ThreadStatus.Testing => Lang.T("Menjalankan pengujian", "Running tests"),
                ThreadStatus.Wrapping => Lang.T("Menyusun jawaban", "Preparing the answer"),
                ThreadStatus.AwaitingInput => Lang.T("Menunggu jawaban", "Waiting for input"),
                _ => null
            };
            _activity = text is null ? null : new(now, now, text, Urgent: _stage == ThreadStatus.AwaitingInput);
        }
    }

    internal ProgressActivityDto? Update(string text, string? detail, bool urgent)
    {
        lock (_gate)
        {
            if (ThreadProgress.IsFinal(_stage)) return null;
            return _activity = new(_activity?.StageStartedAt ?? _started, DateTime.UtcNow, text, detail, urgent);
        }
    }

    // Output bytes indicate real work, not a heartbeat. Never forward them to the progress panel.
    internal ProgressActivityDto? Touch()
    {
        lock (_gate)
        {
            if (_activity is not { } current) return null;
            var now = DateTime.UtcNow;
            if (now - current.At < TimeSpan.FromSeconds(1)) return null;
            return _activity = current with { At = now };
        }
    }
}

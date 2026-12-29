using AIThread.Common.DTOs;
using AIThread.Data.Messaging;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;

namespace AIThread.Tests;

public sealed class SidebarActivityTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Overlapping_leases_invalidate_work_without_flickering_the_area()
    {
        var bus = new InProcessEventBus();
        var clock = new Clock();
        ISidebarActivity tracker = new SidebarActivity(bus, clock);
        using var subscription = bus.Subscribe();
        using var scan = tracker.Begin(SidebarArea.Memory, SidebarOperation.ScanRepository);
        using var extract = tracker.Begin(SidebarArea.Memory, SidebarOperation.ExtractMemory);

        Assert.Equal(["memory"], tracker.Snapshot());
        var initial = tracker.WorkSnapshot();
        Assert.Equal(2, initial.Count);
        var first = Assert.Single(initial, work => work.Operation == "ScanRepository");
        var second = Assert.Single(initial, work => work.Operation == "ExtractMemory");
        Assert.True(first.Id < second.Id);
        Assert.Equal(clock.Now.UtcDateTime, first.StartedAt);
        Assert.All(initial, work => Assert.Null(work.EndedAt));

        clock.Now += TimeSpan.FromSeconds(3);
        scan.Dispose();
        var stoppedAt = clock.Now.UtcDateTime;
        clock.Now += TimeSpan.FromSeconds(1);
        scan.Dispose();
        Assert.Equal(["memory"], tracker.Snapshot());
        var overlap = tracker.WorkSnapshot();
        Assert.Equal(stoppedAt, Assert.Single(overlap, work => work.Id == first.Id).EndedAt);
        Assert.Null(Assert.Single(overlap, work => work.Id == second.Id).EndedAt);
        Assert.All(initial, work => Assert.Null(work.EndedAt));

        extract.Dispose();
        Assert.Empty(tracker.Snapshot());
        var signals = new List<string>();
        while (subscription.Reader.TryRead(out var evt))
        {
            Assert.Null(evt.Data);
            signals.Add(evt.Type);
        }
        Assert.Equal([
            AppEventTypes.SidebarActivity, AppEventTypes.SidebarWork, AppEventTypes.SidebarWork,
            AppEventTypes.SidebarWork, AppEventTypes.SidebarActivity, AppEventTypes.SidebarWork
        ], signals);
    }

    [Fact]
    public void One_lease_spans_three_areas_and_only_ended_work_expires()
    {
        var clock = new Clock();
        ISidebarActivity tracker = new SidebarActivity(new InProcessEventBus(), clock);
        using var thread = tracker.Begin(SidebarArea.Dashboard | SidebarArea.MyTasks | SidebarArea.Cli, SidebarOperation.RunThread);
        var work = Assert.Single(tracker.WorkSnapshot());
        Assert.Equal(["dashboard", "myTasks", "cli"], work.Areas);
        Assert.Equal(work.Areas, tracker.Snapshot());
        using var other = tracker.Begin(SidebarArea.Node, SidebarOperation.CallNode);
        thread.Dispose();

        clock.Now += TimeSpan.FromMilliseconds(59_999);
        Assert.Equal(work.Id, Assert.Single(tracker.WorkSnapshot(), item => item.EndedAt is not null).Id);
        clock.Now += TimeSpan.FromMilliseconds(1);
        var remaining = Assert.Single(tracker.WorkSnapshot());
        Assert.Equal("CallNode", remaining.Operation);
        Assert.Null(remaining.EndedAt);
        Assert.Equal(["node"], tracker.Snapshot());
    }

    [Fact]
    public void Exception_unwinds_the_lease_and_records_its_end()
    {
        var clock = new Clock();
        ISidebarActivity tracker = new SidebarActivity(new InProcessEventBus(), clock);
        void Fail()
        {
            using var work = tracker.Begin(SidebarArea.Skill, SidebarOperation.ImportSkill);
            clock.Now += TimeSpan.FromSeconds(2);
            throw new InvalidOperationException("Failure does not leak into the work snapshot");
        }
        Assert.Throws<InvalidOperationException>(Fail);

        Assert.Empty(tracker.Snapshot());
        var ended = Assert.Single(tracker.WorkSnapshot());
        Assert.Equal("ImportSkill", ended.Operation);
        Assert.Equal(clock.Now.UtcDateTime, ended.EndedAt);
    }
}

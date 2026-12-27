using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;

namespace AIThread.Tests;

public sealed class KnowledgeReminderTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task ConcurrentClientsShareOneClaimAndRestartDoesNotResetEightHours()
    {
        using var folder = new TempWorkspace();
        var clock = new Clock();
        IKnowledgeReminder Client() => new KnowledgeReminder(clock, folder.Root);
        async Task<bool[]> Race() => await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Client().TryClaimAsync(CancellationToken.None)));

        Assert.Single(await Race(), claimed => claimed);
        clock.Now += TimeSpan.FromHours(8) - TimeSpan.FromTicks(1);
        Assert.False(await Client().TryClaimAsync(CancellationToken.None));
        clock.Now += TimeSpan.FromTicks(1);
        Assert.Single(await Race(), claimed => claimed);
        Assert.False(await Client().TryClaimAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CancellationDoesNotConsumeTheNextReminder()
    {
        using var folder = new TempWorkspace();
        var gate = new KnowledgeReminder(new Clock(), folder.Root);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.TryClaimAsync(new CancellationToken(true)));
        Assert.True(await gate.TryClaimAsync(CancellationToken.None));
    }
}

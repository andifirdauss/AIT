using AIThread.Service.Memory;

namespace AIThread.Tests;

public sealed class LearningBudgetTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 23, 59, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void RestartKeepsInterruptedCallsAndRefundsOnlyTheOwnersKnownUsage()
    {
        using var temp = new TempWorkspace();
        var id = Guid.NewGuid();
        var clock = new Clock();
        LearningBudget Open() => new(id, 100, clock, temp.Root);
        Assert.True(Open().TryReserve(40)); // Crash before settlement.
        var owner = Open();
        Assert.True(owner.TryReserve(60));
        Open().Settle(40, 1);
        Assert.False(Open().TryReserve(1));
        owner.Settle(60, 25);
        owner.Settle(60, 1);
        Assert.False(Open().TryReserve(36));
        var unknown = Open();
        Assert.True(unknown.TryReserve(35));
        unknown.Settle(35, 0);
        Assert.False(Open().TryReserve(1));
        Assert.True(new LearningBudget(Guid.NewGuid(), 100, clock, temp.Root).TryReserve(100));
    }

    [Fact]
    public void ActualOverageAndLateResponsesCannotReleaseAnotherDaysReservations()
    {
        using var temp = new TempWorkspace();
        var id = Guid.NewGuid();
        var clock = new Clock();
        var budget = new LearningBudget(id, 100, clock, temp.Root);
        Assert.True(budget.TryReserve(20));
        budget.Settle(20, 40);
        Assert.False(budget.TryReserve(61));
        Assert.True(budget.TryReserve(60));
        clock.Now = clock.Now.AddMinutes(1);
        var today = new LearningBudget(id, 100, clock, temp.Root);
        Assert.True(today.TryReserve(100));
        budget.Settle(60, 5);
        Assert.False(today.TryReserve(1));
        clock.Now = clock.Now.AddMinutes(-1);
        Assert.False(budget.TryReserve(1));
    }

    [Fact]
    public void EqualReservationsSettledOutOfOrderAcrossMidnightNeverCreditTheWrongDay()
    {
        using var temp = new TempWorkspace();
        var clock = new Clock();
        var budget = new LearningBudget(Guid.NewGuid(), 100, clock, temp.Root);
        Assert.True(budget.TryReserve(100));
        clock.Now = clock.Now.AddMinutes(1);
        Assert.True(budget.TryReserve(100));
        budget.Settle(100, 100); // Today's response arrived first.
        budget.Settle(100, 5);
        Assert.False(budget.TryReserve(1));
    }

    [Fact]
    public async Task ConcurrentScansCannotExceedOneSharedAllowance()
    {
        using var temp = new TempWorkspace();
        var id = Guid.NewGuid();
        var clock = new Clock();
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() =>
            new LearningBudget(id, 100, clock, temp.Root).TryReserve(20))));
        Assert.Equal(5, results.Count(accepted => accepted));
        Assert.False(new LearningBudget(id, 100, clock, temp.Root).TryReserve(1));
    }

    [Fact]
    public void UnavailableLedgerCannotEnableUnmeteredCalls()
    {
        using var temp = new TempWorkspace();
        var unavailable = temp.Write("not-a-directory", "blocked");
        Assert.False(new LearningBudget(Guid.NewGuid(), 100, new Clock(), unavailable).TryReserve(1));
    }
}

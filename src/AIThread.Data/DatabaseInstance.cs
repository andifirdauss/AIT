using AIThread.Common.Localization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AIThread.Data;

public sealed class InstanceConflictException() : InvalidOperationException(Lang.T(
    "Database utama ini sedang digunakan oleh AIT lain. Hentikan instance tersebut atau gunakan database utama lain.",
    "Another AIT instance is using this main database. Stop that instance or use a different main database."));

// A private session owns the lock until DI disposal, after workers finish draining. Neither pooling nor
// transparent reconnection may preserve the connection object while changing the owning SQL session.
internal sealed class DatabaseInstance(string connectionString) : IAsyncDisposable
{
    private readonly SqlConnection _session = new(new SqlConnectionStringBuilder(connectionString)
    {
        Pooling = false, ConnectRetryCount = 0, Enlist = false, ApplicationName = "AIT instance guard"
    }.ConnectionString);

    public async Task AcquireAsync(CancellationToken cancellationToken)
    {
        await _session.OpenAsync(cancellationToken);
        using var command = _session.CreateCommand();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource=N'AIThread.Main', @LockMode='Exclusive',
                @LockOwner='Session', @LockTimeout=0;
            SELECT @result;
            """;
        var result = (int)(await command.ExecuteScalarAsync(cancellationToken))!;
        if (result == -1) throw new InstanceConflictException();
        if (result < 0) throw new InvalidOperationException(Lang.T(
            $"Gagal mengunci database AIT ({result}).", $"Could not lock the AIT database ({result})."));
    }

    public async Task VerifyAsync(CancellationToken cancellationToken)
    {
        using var command = _session.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = "SELECT APPLOCK_MODE('public', 'AIThread.Main', 'Session')";
        if (await command.ExecuteScalarAsync(cancellationToken) is not "Exclusive")
            throw new InvalidOperationException(Lang.T("Kunci database utama AIT terlepas.", "The main AIT database lock was lost."));
    }

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}

internal sealed class DatabaseInstanceMonitor(DatabaseInstance instance, IHostApplicationLifetime lifetime,
    ILogger<DatabaseInstanceMonitor> logger) : BackgroundService
{
    // StartAsync, unlike ExecuteAsync, runs before the other hosted services can recover threads.
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await instance.VerifyAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) await instance.VerifyAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException && !stoppingToken.IsCancellationRequested)
        {
            logger.LogCritical(ex, "Lost exclusive ownership of the main database. Stopping AIT.");
            lifetime.StopApplication();
        }
    }
}

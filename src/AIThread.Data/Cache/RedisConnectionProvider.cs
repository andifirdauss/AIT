using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace AIThread.Data.Cache;

// Lazily connects so a missing Redis never blocks startup; the multiplexer keeps retrying in the background.
public sealed class RedisConnectionProvider(string connectionString, ILogger<RedisConnectionProvider> logger) : IDisposable
{
    private readonly Lazy<ConnectionMultiplexer?> _multiplexer = new(() =>
    {
        try
        {
            var options = ConfigurationOptions.Parse(connectionString);
            options.AbortOnConnectFail = false;
            options.ConnectRetry = 1;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            options.ConnectTimeout = 2000;
            options.SyncTimeout = 3000;
            options.AsyncTimeout = 3000;
            return ConnectionMultiplexer.Connect(options);
        }
        catch (Exception ex)
        {
            // Parser exceptions can quote the offending option, including credentials.
            logger.LogWarning("Could not initialize Redis ({ErrorType}).", ex.GetType().Name);
            return null;
        }
    });

    public bool IsConnected => _multiplexer.Value?.IsConnected == true;

    public IDatabase GetDatabase() =>
        _multiplexer.Value?.GetDatabase() ?? throw new InvalidOperationException("Redis is not configured.");

    public void Dispose()
    {
        if (_multiplexer.IsValueCreated) _multiplexer.Value?.Dispose();
    }
}

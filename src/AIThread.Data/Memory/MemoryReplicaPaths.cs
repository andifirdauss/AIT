using System.Data.Common;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Common.IO;
using Microsoft.Data.SqlClient;
using StackExchange.Redis;

namespace AIThread.Data.Memory;

// A different AIT database, account, or target must never see (or replay) another store's offline data.
public sealed class MemoryReplicaPaths(string root)
{
    public string DiscoveryDirectory => Path.Combine(root, "repository-discovery");

    internal static MemoryReplicaPaths ForMainDatabase(string connectionString)
    {
        var main = new SqlConnectionStringBuilder(connectionString) { Password = string.Empty };
        return new MemoryReplicaPaths(Path.Combine(AppStorage.Root, "memory-replicas", Key(main.ConnectionString)));
    }

    public MemoryStoreConnection Local(string level, MemoryStoreConnection connection, string? defaultRedis = null)
    {
        // Do not change the replica when the password field is rotated. Include options: they can override the database.
        var redisId = defaultRedis;
        if (defaultRedis is not null)
        {
            try
            {
                var redis = ConfigurationOptions.Parse(defaultRedis);
                redis.Password = null;
                redisId = redis.ToString();
            }
            catch (ArgumentException)
            {
                // An invalid default Redis configuration must not block startup or selecting another store.
                redisId = Key(defaultRedis);
            }
        }
        var id = Key(JsonSerializer.Serialize(new
        {
            level, connection.Provider, connection.Host, Port = connection.Port ?? MemoryStoreConnection.DefaultPort(connection.Provider),
            connection.Database, connection.Username, connection.Options, DefaultRedis = redisId
        }));
        Directory.CreateDirectory(root);
        return new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(root, id + ".db"), Options: "Pooling=False");
    }

    private static string Key(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static bool IsStoreFailure(Exception ex)
    {
        for (Exception? cause = ex; cause is not null; cause = cause.InnerException)
        {
            if (cause is OperationCanceledException) return false;
            if (cause is DbException or RedisException or TimeoutException or IOException or SocketException or UnauthorizedAccessException) return true;
        }
        return false;
    }
}

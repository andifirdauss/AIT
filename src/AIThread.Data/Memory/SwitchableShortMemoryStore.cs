using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Cache;
using Microsoft.Extensions.Logging;

namespace AIThread.Data.Memory;

// The IShortMemoryStore everyone uses. It forwards to the store chosen in the Setting menu, which can be swapped at
// runtime: the built-in Garnet/Redis at ConnectionStrings:Redis (Default), an external Redis, or a relational database.
public sealed class SwitchableShortMemoryStore(
    RedisConnectionProvider defaultRedis,
    string defaultRedisConnectionString,
    ILoggerFactory loggerFactory,
    MemoryReplicaPaths? replicas = null) : IShortMemoryStore, IDisposable
{
    private readonly Lock _gate = new();
    private volatile Backend _current = WithReplica(
        new Backend(MemoryStoreConnection.Default, new RedisShortMemoryStore(defaultRedis), null), replicas, defaultRedisConnectionString);

    public MemoryStoreConnection Connection => _current.Connection;

    // The store in use, named without credentials.
    public string Description => _current.Connection.Provider == MemoryStoreProvider.Default
        ? Lang.T($"Garnet bawaan · {DefaultEndpoint}", $"Built-in Garnet · {DefaultEndpoint}")
        : _current.Connection.Describe();

    private string DefaultEndpoint => defaultRedisConnectionString.Split(',').FirstOrDefault(s => !s.Contains('=')) ?? "Redis";

    public bool HasReplica => _current.Store is ShortMemoryReplica;
    public bool RemoteConnected => _current.Store is ShortMemoryReplica replica ? replica.RemoteConnected : IsConnected;
    public int SyncConflicts => (_current.Store as ShortMemoryReplica)?.SyncConflicts ?? 0;
    public DateTime? LastSynchronizedAtUtc => (_current.Store as ShortMemoryReplica)?.LastSynchronizedAtUtc;
    public IReadOnlyList<string> ConflictDetails => (_current.Store as ShortMemoryReplica)?.ConflictDetails ?? [];
    public Task<MemoryConflictDto?> ReviewConflictAsync(string key, ResolveMemoryConflictRequest? request, CancellationToken ct) =>
        _current.Store is ShortMemoryReplica replica && Guid.TryParse(key, out var id)
            ? replica.ReviewAsync(id, request, ct) : Task.FromResult<MemoryConflictDto?>(null);
    public Task SyncAsync(CancellationToken cancellationToken) =>
        (_current.Store as ShortMemoryReplica)?.SyncAsync(cancellationToken) ?? Task.CompletedTask;

    public bool IsConnected => _current.Store.IsConnected;

    public Task SaveAsync(ShortMemoryRecord record) => _current.Store.SaveAsync(record);
    public Task<ShortMemoryRecord?> GetAsync(Guid id) => _current.Store.GetAsync(id);
    public Task<IReadOnlyList<ShortMemoryRecord>> GetAllAsync() => _current.Store.GetAllAsync();
    public Task<IReadOnlyList<ShortMemoryRecord>> GetCreatedBeforeAsync(DateTime cutoffUtc) => _current.Store.GetCreatedBeforeAsync(cutoffUtc);
    public Task<bool> DeleteAsync(Guid id) => _current.Store.DeleteAsync(id);

    // Switches to the given store. Invalid settings throw before anything changes.
    public void Configure(MemoryStoreConnection connection)
    {
        lock (_gate)
        {
            if (connection == _current.Connection) return;

            var next = WithReplica(Create(connection, live: replicas is not null), replicas, defaultRedisConnectionString);
            var previous = _current;
            _current = next;

            // Calls still running on the old store finish on their own connection before it is closed.
            if (previous.OwnedRedis is { } redis) _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => redis.Dispose(), TaskScheduler.Default);
        }

        if (_current.Store is SqlShortMemoryStore sql) _ = sql.ProbeAsync();
    }

    // A store for the given settings that is not put in use, e.g. to copy memories into it or to test it.
    // Dispose the result when done.
    public IShortMemoryStore Open(MemoryStoreConnection connection) =>
        connection.Provider == MemoryStoreProvider.Default
            ? new RedisShortMemoryStore(defaultRedis)
            : Create(connection).AsDisposable();

    public void Dispose()
    {
        lock (_gate) _current.OwnedRedis?.Dispose();
    }

    private static Backend WithReplica(Backend backend, MemoryReplicaPaths? paths, string defaultRedis)
    {
        if (paths is null) return backend;
        var local = paths.Local("short", backend.Connection,
            backend.Connection.Provider == MemoryStoreProvider.Default ? defaultRedis : null);
        return backend with { Store = new ShortMemoryReplica(local, backend.Store) };
    }

    private Backend Create(MemoryStoreConnection connection, bool live = false)
    {
        switch (connection.Provider)
        {
            case MemoryStoreProvider.Default:
                return new Backend(connection, new RedisShortMemoryStore(defaultRedis), null);
            case MemoryStoreProvider.Redis:
                var redis = new RedisConnectionProvider(connection.BuildRedisConfiguration(), loggerFactory.CreateLogger<RedisConnectionProvider>());
                return new Backend(connection, new RedisShortMemoryStore(redis), redis);
            default:
                return new Backend(connection, new SqlShortMemoryStore(connection, loggerFactory.CreateLogger<SqlShortMemoryStore>(), live), null);
        }
    }

    private sealed record Backend(MemoryStoreConnection Connection, IShortMemoryStore Store, RedisConnectionProvider? OwnedRedis)
    {
        public IShortMemoryStore AsDisposable() => OwnedRedis is null ? Store : new OwningStore(Store, OwnedRedis);
    }

    // Closes the Redis connection of a store returned by Open.
    private sealed class OwningStore(IShortMemoryStore inner, IDisposable owned) : IShortMemoryStore, IDisposable
    {
        public bool IsConnected => inner.IsConnected;
        public Task SaveAsync(ShortMemoryRecord record) => inner.SaveAsync(record);
        public Task<ShortMemoryRecord?> GetAsync(Guid id) => inner.GetAsync(id);
        public Task<IReadOnlyList<ShortMemoryRecord>> GetAllAsync() => inner.GetAllAsync();
        public Task<IReadOnlyList<ShortMemoryRecord>> GetCreatedBeforeAsync(DateTime cutoffUtc) => inner.GetCreatedBeforeAsync(cutoffUtc);
        public Task<bool> DeleteAsync(Guid id) => inner.DeleteAsync(id);
        public void Dispose() => owned.Dispose();
    }
}

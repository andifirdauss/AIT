using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIThread.Common.Entities;
using AIThread.Common.IO;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Memory;

// A machine-local preference, never a mutation of the team's shared memory. Only IDs, fingerprints and dates go to disk.
internal sealed class SmartMemoryReviews(string? directory)
{
    private readonly string _root = directory ?? Path.Combine(AppStorage.Root, "smart-memory");
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal record Review(string Content, DateTime At, bool Retired);
    internal sealed class Snapshot : Dictionary<Guid, Review>
    {
        public Review? Current(LongMemory row, string fingerprint) => TryGetValue(row.Id, out var review) && review.Content == fingerprint ? review : null;
        public bool IsRetired(LongMemory row) => TryGetValue(row.Id, out var review) && review.Retired && review.Content == Fingerprint(row);
    }

    internal static string Fingerprint(LongMemory row) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        row.Id, row.ProjectKey, row.Type, row.Label, row.Module, row.ExtraModules, row.Layers, row.Area, row.Kind, row.Keywords,
        row.Description, row.SourceThreadId, row.GitCommit, row.CreatedAt.Ticks, Updated = row.UpdatedAt?.Ticks
    })));

    internal static string Version(string fingerprint, Review? review) => FormattableString.Invariant($"{fingerprint}:{review?.At.Ticks}:{review?.Retired}");

    private string Location(string? key, Guid id) => Path.Combine(_root,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key ?? $"legacy:{id:N}"))) + ".json");

    public async Task<Snapshot> ReadAsync(string? key, Guid id, CancellationToken cancellationToken)
    {
        var path = Location(key, id);
        if (!File.Exists(path)) return new Snapshot();
        // Windows permits replacing this snapshot while another request is still reading the previous version.
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return await JsonSerializer.DeserializeAsync<Snapshot>(file, cancellationToken: cancellationToken) ?? throw new JsonException();
    }

    public async Task SaveAsync(LongMemory row, string? key, Guid projectId, string version, bool retired, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var reviews = await ReadAsync(key, projectId, cancellationToken);
            var fingerprint = Fingerprint(row);
            if (Version(fingerprint, reviews.Current(row, fingerprint)) != version)
                throw new AppValidationException(Lang.T("Memory berubah. Jalankan analisis lagi.", "Memory changed. Analyze again."));
            reviews[row.Id] = new Review(fingerprint, DateTime.UtcNow, retired);
            Directory.CreateDirectory(_root);
            var path = Location(key, projectId);
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var file = File.Create(temp))
                    await JsonSerializer.SerializeAsync(file, reviews, cancellationToken: cancellationToken);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        finally { _gate.Release(); }
    }
}

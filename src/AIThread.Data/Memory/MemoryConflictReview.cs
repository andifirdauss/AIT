using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Cache;
using AIThread.Service.Security;

namespace AIThread.Data.Memory;

public sealed class MemoryConflictValidationException(string message) : Exception(message);
public sealed class MemoryConflictUnavailableException() : Exception(Lang.T(
    "Tidak bisa memeriksa kedua salinan. Periksa koneksi dan izin, lalu muat ulang konflik.",
    "Cannot check both copies. Check the connection and permissions, then reload the conflict."));

// The client sees an allowlist of display fields. The token covers the full, unmasked state, including
// tombstones, internal metadata and the active store binding. Never accept replacement entities from the UI.
internal static partial class MemoryConflictReview
{
    public static string Version<T>(T state) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state)));

    public static MemoryConflictDto Preview<T>(string entity, string version, T[] local, T[] server) where T : class
    {
        var editable = (local, server) switch
        {
            ([ShortMemoryRecord a], [ShortMemoryRecord b]) => a.Type == b.Type && a.ProjectKey == b.ProjectKey &&
                (a.ProjectKey is not null || a.ProjectId == b.ProjectId) && a.Kind != MemoryKind.Lesson && b.Kind != MemoryKind.Lesson,
            ([LongMemory a], [LongMemory b]) => a.Type == b.Type && a.ProjectKey == b.ProjectKey &&
                (a.ProjectKey is not null || a.ProjectId == b.ProjectId) && a.Kind != MemoryKind.Lesson && b.Kind != MemoryKind.Lesson &&
                a.SummaryReplayJson is null && b.SummaryReplayJson is null,
            ([ProjectModule a], [ProjectModule b]) => a.ProjectKey == b.ProjectKey && a.MergedInto == b.MergedInto,
            _ => false
        };
        return new(entity, version, local.Select(row => Display(row)).ToArray(), server.Select(row => Display(row)).ToArray(),
            editable, editable && local[0] is ProjectModule ? 500 : null);
    }

    public static void Validate(MemoryConflictDto preview, ResolveMemoryConflictRequest request)
    {
        if (request.Choice is (MemoryConflictChoice.Local or MemoryConflictChoice.Server) && request.Description is null) return;
        if (request.Choice != MemoryConflictChoice.Merge || !preview.CanMerge || string.IsNullOrWhiteSpace(request.Description)
            || request.Description.Length > preview.MaxDescriptionLength || request.Description.Contains('\0'))
            throw new MemoryConflictValidationException(Lang.T("Pilihan atau isi gabungan tidak valid.", "Invalid choice or merged content."));
        if (Mask(request.Description) != request.Description || request.Description.Contains("[redacted]", StringComparison.Ordinal)
            || request.Description.Contains(SecretRules.PlaceholderPrefix, StringComparison.Ordinal))
            throw new MemoryConflictValidationException(Lang.T("Hapus secret dan penanda penyamaran dari isi gabungan.",
                "Remove secrets and redaction markers from the merged content."));
    }

    private static MemoryConflictRowDto Display(object row)
    {
        var fields = new Dictionary<string, string>();
        void Add(string name, object? value)
        {
            if (value is DateTime date) fields[name] = date.ToString("O");
            else if (value?.ToString() is { Length: > 0 } text) fields[name] = Mask(text);
        }
        void Project(string? key) => Add(Lang.T("Kunci project", "Project key"), key);
        void Memory(MemoryType type, string? projectKey, string? projectName, string? module, string? extra, string? layers,
            MemoryKind? kind, string? area, string? keywords, string? review, Guid? thread)
        {
            Add(Lang.T("Tipe", "Type"), type);
            Project(projectKey);
            Add("Project", projectName);
            Add(Lang.T("Modul", "Module"), module);
            Add(Lang.T("Modul lain", "Other modules"), extra);
            Add("Layer", layers);
            Add(Lang.T("Jenis", "Kind"), kind);
            Add("Area", area);
            Add(Lang.T("Kata kunci", "Keywords"), keywords);
            Add(Lang.T("Alasan tinjauan", "Review reason"), review);
            Add("Thread", thread);
        }
        MemoryConflictRowDto Result(Guid id, string label, string? description = null) =>
            new(id, Mask(label), description is null ? null : Mask(description), fields);

        if (row is BaseEntity entity)
        {
            Add(Lang.T("Dibuat", "Created"), entity.CreatedAt);
            Add(Lang.T("Diubah", "Updated"), entity.UpdatedAt);
        }
        switch (row)
        {
            case ShortMemoryRecord s:
                Add(Lang.T("Dibuat", "Created"), s.CreatedAt);
                Memory(s.Type, s.ProjectKey, s.ProjectName, s.Module, s.ExtraModules, s.Layers, s.Kind, s.Area, s.Keywords, s.ReviewReason, s.SourceThreadId);
                Add(Lang.T("Label lama", "Previous label"), s.LegacyLabel);
                Add(Lang.T("Versi label", "Label version"), s.LabelVersion);
                Add("Project ID", s.ProjectId);
                return Result(s.Id, s.Label, s.Description);
            case LongMemory m:
                Memory(m.Type, m.ProjectKey, m.ProjectName, m.Module, m.ExtraModules, m.Layers, m.Kind, m.Area, m.Keywords, m.ReviewReason, m.SourceThreadId);
                Add(Lang.T("Label lama", "Previous label"), m.LegacyLabel);
                Add(Lang.T("Versi label", "Label version"), m.LabelVersion);
                Add("Project ID", m.ProjectId);
                Add(Lang.T("Penulis commit", "Commit author"), m.GitAuthor);
                Add("Commit", m.GitCommit);
                Add("Branch", m.GitBranch);
                Add(Lang.T("Jumlah akses", "Hits"), m.HitCount);
                Add(Lang.T("Akses terakhir", "Last access"), m.LastAccessedAt);
                Add(Lang.T("Promosi", "Promoted"), m.PromotedAt);
                return Result(m.Id, m.Label, m.Description);
            case ProjectModule module:
                Project(module.ProjectKey);
                Add("Alias", module.Aliases);
                Add(Lang.T("Digabung ke", "Merged into"), module.MergedInto);
                return Result(module.Id, module.Name, module.Description);
            case CodeMapEntry map:
                Project(map.ProjectKey);
                Add(Lang.T("Modul", "Module"), map.Module);
                Add("Layer", map.Layer);
                Add("Area", map.Area);
                Add(Lang.T("Sumber", "Source"), map.Source);
                return Result(map.Id, map.Path);
            case ModuleMergeLog log:
                Project(log.ProjectKey);
                Add("Status", log.Status);
                Add(Lang.T("Diputuskan oleh", "Decided by"), log.DecidedBy);
                Add(Lang.T("Waktu keputusan", "Decided at"), log.DecidedAt);
                Add(Lang.T("Keyakinan", "Confidence"), log.Confidence);
                return Result(log.Id, $"{log.FromModule} → {log.IntoModule}", log.Reason);
            case SharedKnowledgeSnapshot publication:
                // This view does not check per-project permission to read shared findings.
                return Result(publication.Id, Lang.T("Publikasi pengetahuan bersama", "Shared knowledge publication"));
            case RepositoryIntegration integration:
                if (RepositoryRegistry.ReadLink(integration) is not { } link)
                    return Result(integration.Id, Lang.T("Metadata integrasi tidak valid, disembunyikan", "Invalid integration metadata hidden"));
                Project(link.SourceKey);
                Add(Lang.T("Tujuan", "Target"), link.TargetKey);
                Add("Remote", link.Remote);
                Add(Lang.T("Kontrak", "Contracts"), string.Join(", ", link.Contracts));
                Add(Lang.T("Modul", "Modules"), string.Join(", ", link.Modules));
                Add(Lang.T("Verifikasi", "Verification"), link.Verification);
                return Result(integration.Id, link.Name);
            default: throw new ArgumentOutOfRangeException(nameof(row));
        }
    }

    private static string Mask(string text)
    {
        var masked = SecretRules.Redact(text, true, null, static (_, _) => "[redacted]");
        masked = UrlUserInfo().Replace(masked, "://[redacted]@");
        return Credentials().Replace(masked, "${prefix}[redacted]");
    }

    [GeneratedRegex(@"(?<prefix>\b(?:bearer\s+|authorization\s*:\s*basic\s+|[\w.-]*(?:token|password|passwd|pwd|api[_-]?key|secret|credential)\s*[:=]\s*))[^\s;&]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Credentials();

    // Also cover token-only userinfo (https://token@host), not just username:password.
    [GeneratedRegex(@"://[^/\s?#@]+@", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex UrlUserInfo();
}

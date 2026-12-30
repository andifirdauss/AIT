using System.Text;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;
using AIThread.Common.Localization;
using AIThread.Service.CliBackend;
using AIThread.Service.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.UI.Hosting.Agent;

public sealed record AdapterStatus(string Cli, string State, string Message, string? InstalledVersion = null,
    string? Variant = null, string? Backup = null, string? RollbackCommand = null);

public sealed partial class SkillInstaller : ICliAdapterInstaller
{
    private enum AdapterAction { Inspect, Refresh, Install, Repair, Rollback, Uninstall, Activate, Status }
    private static readonly Version BundleVersion = typeof(SkillInstaller).Assembly.GetName().Version!;

    public IReadOnlyList<AdapterStatus> RefreshAdapters() => CheckAdapters(AdapterAction.Refresh);
    public IReadOnlyList<AdapterStatus> InspectAdapters() => CheckAdapters(AdapterAction.Inspect);
    public SkillInstallResult Repair(string cli) => ChangeAdapter(cli, AdapterAction.Repair);
    public SkillInstallResult Rollback(string cli) => ChangeAdapter(cli, AdapterAction.Rollback);

    public CliAdapterStatusDto Inspect(string cli) => FullStatus(cli, AdapterAction.Status);
    public CliAdapterStatusDto Activate(string cli) => FullStatus(cli, AdapterAction.Activate);

    private CliAdapterStatusDto FullStatus(string cli, AdapterAction action)
    {
        if (cli is not ("omp" or "opencode")) throw new ArgumentOutOfRangeException(nameof(cli));
        var status = CheckAdapter(cli, action);
        var host = cli == "omp" ? "omp" : "OpenCode";
        var message = status.State switch
        {
            "installed" or "current" or "updated" => status.Variant == "v1"
                ? Lang.T("Adapter OpenCode v1 terpasang (progres teks).", "OpenCode v1 adapter installed (text progress).")
                : Lang.T("Adapter terpasang. Gunakan /progress untuk melihat linimasa.", "Adapter installed. Use /progress to see the timeline."),
            "absent" => Lang.T($"Adapter belum terpasang. Aktifkan ulang Full AIT atau jalankan `aithread skill install {cli}`.",
                $"Adapter missing. Re-enable Full AIT or run `aithread skill install {cli}`."),
            _ => status.Message
        };
        if (action == AdapterAction.Activate)
            message += Lang.T($" Buka ulang {host} untuk memakai provider AIT.", $" Reopen {host} to use the AIT provider.");
        return new(status.State, status.Variant, message);
    }

    private IReadOnlyList<AdapterStatus> CheckAdapters(AdapterAction action) =>
        [CheckAdapter("omp", action), CheckAdapter("opencode", action)];

    private AdapterStatus CheckAdapter(string cli, AdapterAction action)
    {
        try { return ProcessAdapter(cli, action, out _); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppValidationException or JsonException or ArgumentException or InvalidOperationException or System.Security.SecurityException)
        {
            return new(cli, "error", Lang.T(
                $"Periksa izin dan file adapter, lalu coba lagi dengan `aithread doctor`. {ex.Message}",
                $"Check adapter files and permissions, then retry with `aithread doctor`. {ex.Message}"));
        }
    }

    private SkillInstallResult ChangeAdapter(string cli, AdapterAction action)
    {
        if (cli is not ("omp" or "opencode")) throw new ArgumentOutOfRangeException(nameof(cli));
        var status = ProcessAdapter(cli, action, out var files);
        if (status.State is not ("installed" or "removed" or "rolled-back")) throw new AppValidationException(status.Message);
        var message = status.Message;
        if (action is AdapterAction.Install or AdapterAction.Repair && status.RollbackCommand is not null)
            message += " " + Lang.T($"Cadangan: {status.Backup}. Pulihkan: `{status.RollbackCommand}`.",
                $"Backup: {status.Backup}. Restore: `{status.RollbackCommand}`.");
        return new(cli, files, message);
    }

    private AdapterStatus ProcessAdapter(string cli, AdapterAction action, out IReadOnlyList<string> files)
    {
        files = [];
        var entry = HooksFile(cli);
        var legacy = cli == "omp" && File.Exists(OmpLegacyHook);
        var inspect = action is AdapterAction.Inspect or AdapterAction.Status;
        var automatic = action is AdapterAction.Refresh or AdapterAction.Activate || inspect;
        if (automatic && action != AdapterAction.Activate && !File.Exists(entry) && !legacy)
            return new(cli, "absent", Lang.T("Adapter tidak terpasang.", "Adapter not installed."));

        // The server entry point goes last, after its imported modules. Never enumerate user plugins.
        Dictionary<string, string> paths = new() { ["gate"] = GatePath, ["skill"] = SkillPath(cli) };
        if (cli == "omp")
        {
            paths.Add("progress", OmpProgress);
            paths.Add("legacy", OmpLegacyHook);
        }
        else
        {
            paths.Add("progress", OpenCodeProgress);
            paths.Add("bridge", OpenCodeBridge);
            paths.Add("tui", OpenCodeTuiPlugin);
        }
        paths.Add("entry", entry);
        using var lease = inspect ? null : AdapterStore.Lock(aitHome);
        var store = new AdapterStore(aitHome, cli, paths);
        var old = store.Installed;
        var current = store.Files;
        bool present = current["entry"] is not null || current.GetValueOrDefault("legacy") is not null;
        var previous = old?.Variant ?? (cli == "omp" ? "omp" : current["tui"] is null ? "v1" : "v2");
        string Reopen() => Lang.T($"Buka ulang {cli}.", $"Reopen {cli}.");
        AdapterStatus Status(string state, string message) => new(cli, state, message, old?.Version, old?.Variant,
            store.BackupPath, old is { Backup: not null, Paused: false } ? $"aithread skill rollback {cli}" : null);
        AdapterStatus Conflict(string state, string reason) => Status(state, reason + " " + Lang.T(
            $"Periksa {entry}. Untuk mengonfirmasi pencadangan dan penggantian, jalankan `aithread skill repair {cli}`.",
            $"Review {entry}. To confirm backup and replacement, run `aithread skill repair {cli}`."));

        var untracked = old is null && !store.Invalid;
        if (!present && untracked && action == AdapterAction.Uninstall)
            return Status("removed", Lang.T("Adapter tidak terpasang.", "Adapter not installed."));
        if (!present && (inspect || action is AdapterAction.Refresh or AdapterAction.Repair))
            return Status("absent", Lang.T($"Adapter tidak ada. Untuk memasang, jalankan `aithread skill install {cli}`.",
                $"No adapter. To install, run `aithread skill install {cli}`."));
        if (old?.Paused == true && automatic)
            return Status("paused", Lang.T($"Pembaruan dijeda setelah pemulihan. Jalankan `aithread skill install {cli}` untuk melanjutkan.",
                $"Updates paused after rollback. Run `aithread skill install {cli}` to resume."));
        if (store.Invalid && action != AdapterAction.Repair)
            return Conflict("unrecognized", Lang.T("Catatan instalasi tidak dikenali.", "Unrecognized installation record."));

        if ((inspect || action == AdapterAction.Activate) && old?.Backup is not null && !store.HasValidBackup())
            return new(cli, "backup-error", Lang.T(
                "Cadangan tidak ada atau berubah. Simpan salinan file adapter sebelum memasang ulang.",
                "Backup missing or changed. Save a copy of the adapter files before reinstalling."),
                old.Version, old.Variant, store.BackupPath);
        var actual = AdapterStore.Hashes(current);
        if (action == AdapterAction.Rollback)
        {
            if (old is not { Backup: not null, Paused: false })
                return Status("no-backup", Lang.T("Tidak ada cadangan untuk dipulihkan.", "No backup to restore."));
            if (actual.Any(p => old.Hashes[p.Key] != p.Value))
                return Status("modified", Lang.T($"File berubah. Tinjau cadangan sebelum memulihkan: {store.BackupPath}.",
                    $"Files changed. Review the backup before restoring: {store.BackupPath}."));
            var (restored, prior) = store.Restore();
            files = paths.Where(p => current[p.Key] != restored[p.Key]).Select(p => p.Value).ToArray();
            store.Commit(restored, (prior ?? old) with { Paused = true, Hashes = AdapterStore.Hashes(restored) });
            RemoveEmptyFolders(cli);
            return Status("rolled-back", Lang.T("Cadangan dipulihkan. Pembaruan otomatis dijeda.",
                "Backup restored. Automatic updates paused.") + " " + Reopen());
        }

        var desired = AdapterFiles(cli, previous);
        var target = AdapterStore.Hashes(desired);
        bool Matches(string key) => actual[key] == target[key];
        if (action != AdapterAction.Repair)
        {
            // A gate or shared skill may already have been updated by a sibling installer.
            var changed = paths.Keys.FirstOrDefault(k => old is null
                ? actual[k] is not null && !Matches(k)
                : actual[k] != old.Hashes[k] && !(k is "gate" or "skill" && Matches(k))
                    && !(action is AdapterAction.Install or AdapterAction.Activate && actual[k] is null));
            if (changed is not null || (old is null && present && !paths.Keys.All(Matches)))
            {
                var file = paths[changed ?? "entry"];
                if (old is not null) return Conflict("modified", Lang.T($"File diubah atau dihapus: {file}.", $"File changed or removed: {file}."));
                var recognized = current["entry"] is { } plugin && Encoding.UTF8.GetString(plugin).Contains(JsonSerializer.Serialize(GatePath), StringComparison.Ordinal);
                return recognized || legacy
                    ? Conflict("legacy", Lang.T("Instalasi lama tanpa sidik jari terverifikasi.", "Legacy installation without a verified fingerprint."))
                    : Conflict("unrecognized", Lang.T($"File tidak dikenali: {file}.", $"Unrecognized file: {file}."));
            }
        }

        if (action == AdapterAction.Uninstall)
        {
            var removed = paths.ToDictionary(p => p.Key, p => (byte[]?)null);
            removed["gate"] = current["gate"];
            if (cli == "opencode" && (IsInstalled("gemini") || IsInstalled("codex"))) removed["skill"] = current["skill"];
            files = paths.Where(p => removed[p.Key] is null).Select(p => p.Value).ToArray();
            store.Commit(removed, null);
            RemoveEmptyFolders(cli);
            return Status("removed", Reopen());
        }

        var same = paths.Keys.All(Matches);
        if (automatic && old is not null && Version.Parse(old.Version) > BundleVersion)
            return Status("newer", Lang.T("Adapter lebih baru. Perbarui AIT.", "The adapter is newer. Update AIT."));
        var currentVersion = old is not null && Version.Parse(old.Version) == BundleVersion && actual.All(p => old.Hashes[p.Key] == p.Value);
        if (action == AdapterAction.Refresh && same && currentVersion)
            return Status("current", Lang.T("Adapter mutakhir.", "Adapter up to date."));

        // No subprocess on routine startup, for absent adapters, or when examining unknown user files.
        // Never infer a new plugin API from an unknown OpenCode major version.
        var variant = previous;
        var unknown = false;
        // Loading the CLI and setup pages must never launch a subprocess. Activation always probes this host.
        if (action != AdapterAction.Status && (action != AdapterAction.Refresh || !same || old is not null && !currentVersion))
        {
            var version = HostVersion(cli);
            unknown = version is null;
            if ((automatic && unknown) || (version is not null && (cli == "opencode" ? version.Major is not (1 or 2) : version.Major < 19)))
                return Status("incompatible", Lang.T(
                    $"Periksa `{cli} --version` (omp 19+, OpenCode 1/2). Setelah kompatibel, jalankan `aithread skill install {cli}`.",
                    $"Check `{cli} --version` (omp 19+, OpenCode 1/2). Once compatible, run `aithread skill install {cli}`."));
            if (cli == "opencode" && version is not null) variant = version.Major == 2 ? "v2" : "v1";
            if (variant != previous)
            {
                desired = AdapterFiles(cli, variant);
                target = AdapterStore.Hashes(desired);
                same = paths.Keys.All(Matches);
            }
        }
        // Never re-advertise an invalid backup after an explicit reinstall.
        if (!automatic && same && old?.Backup is not null && !store.HasValidBackup())
            old = old with { Backup = null };
        if (inspect && same && currentVersion)
            return Status("current", Lang.T("Adapter mutakhir.", "Adapter up to date.") + (old?.Backup is null ? "" : " " + Reopen()));
        if (inspect)
            return Status(old is null ? "untracked" : "outdated", Lang.T(
                $"Jalankan `aithread skill install {cli}` untuk menyelaraskan adapter.",
                $"Run `aithread skill install {cli}` to sync the adapter."));

        var receipt = new AdapterStore.Receipt(1, cli, BundleVersion.ToString(), variant, target, old is { Paused: false } ? old.Backup : null);
        var backup = store.Commit(desired, receipt);
        if (variant == "v1" && previous == "v2") RemoveEmptyFolders(cli);
        files = paths.Where(p => desired[p.Key] is not null).Select(p => p.Value).ToArray();
        var message = Lang.T("Adapter mutakhir.", "Adapter up to date.");
        if (!same) message += " " + Reopen();
        if (unknown) message += " " + Lang.T($"Versi CLI tidak dikenali. Periksa `{cli} --version` lalu ulangi pemasangan.",
            $"Unknown CLI version. Check `{cli} --version` and repeat installation.");
        return new(cli, !automatic || !present ? "installed" : same ? "current" : "updated", message, receipt.Version, variant,
            store.PathForBackup(backup), backup is null ? null : $"aithread skill rollback {cli}");
    }

    private void RemoveEmptyFolders(string cli)
    {
        static void RemoveIfEmpty(string folder)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Files are already committed. */ }
        }
        RemoveIfEmpty(Path.GetDirectoryName(SkillPath(cli))!);
        if (cli == "opencode") RemoveIfEmpty(OpenCodeTuiDirectory);
    }

    private Dictionary<string, byte[]?> AdapterFiles(string cli, string variant)
    {
        static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
        var files = new Dictionary<string, byte[]?> { ["gate"] = Bytes(Resource("ait.gate.mjs")), ["skill"] = Bytes(SkillContent) };
        string source;
        if (cli == "omp")
        {
            source = Resource("ait.omp.ts");
            files["progress"] = Bytes(Resource("ait.progress.mjs"));
            files["legacy"] = null;
        }
        else
        {
            var v2 = variant == "v2";
            var server = Resource(v2 ? "ait.opencode-v2.js" : "ait.opencode.js");
            source = Resource("ait.opencode-gate.js") + "\n" + server.Replace("./opencode-progress.mjs", "./aithread-tui/opencode-progress.mjs");
            files["progress"] = v2 ? Bytes(Resource("ait.progress.mjs")) : null;
            files["bridge"] = v2 ? Bytes(Resource("ait.opencode-progress.mjs")) : null;
            files["tui"] = v2 ? Bytes(Resource("ait.opencode-tui.js")) : null;
        }
        var placeholder = $"\"{GatePlaceholder}\"";
        if (!source.Contains(placeholder, StringComparison.Ordinal) || files.Values.Any(v => v is { Length: 0 }))
            throw new AppValidationException(Lang.T("Paket adapter tidak lengkap. Pasang ulang AIT.", "Incomplete adapter bundle. Reinstall AIT."));
        files["entry"] = Bytes(source.Replace(placeholder, JsonSerializer.Serialize(GatePath)));
        return files;
    }

    private Version? HostVersion(string cli)
    {
        var detect = cli == "omp" ? ompVersion : openCodeVersion;
        var output = detect is not null ? detect() : Probe(cli);
        if (string.IsNullOrWhiteSpace(output)) return null;
        var number = output.Trim();
        if (number.StartsWith(cli + " ", StringComparison.OrdinalIgnoreCase) || number.StartsWith(cli + "/", StringComparison.OrdinalIgnoreCase))
            number = number[(cli.Length + 1)..].TrimStart();
        return Version.TryParse(number.TrimStart('v', 'V').Split([' ', '-', '+'], 2)[0], out var version) ? version : null;
    }

    private static string? Probe(string cli)
    {
        var launch = cli == "omp" ? CliProcess.Resolve(null, cli, "@oh-my-pi/pi-coding-agent")
            : CliProcess.Resolve(null, cli, "@opencode/cli") ?? CliProcess.Resolve(null, cli, "opencode-ai");
        if (launch is null || !Path.IsPathFullyQualified(launch.FileName) || launch.Prefix.Any(p => !Path.IsPathFullyQualified(p))) return null;
        return CliProcess.ProbeAsync(cli, cli, cli, launch, _ => { }, NullLogger.Instance, CancellationToken.None)
            .GetAwaiter().GetResult().Version;
    }
}

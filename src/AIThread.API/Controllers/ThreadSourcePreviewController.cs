using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Workspace;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController]
[Route("api/threads/{id:guid}/source-preview")]
[SourcePreviewLocal]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ThreadSourcePreviewController(IThreadService threads, IProjectService projects) : ControllerBase
{
    private const int MaxBytes = 512 * 1024;
    private const int MaxLines = 2000;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public sealed record Preview(string Path, int FirstLine, int LastLine, int TotalLines, IReadOnlyList<string> Lines);
    public sealed record OpenRequest(string Path, string Editor = "notepad", int? Line = null);

    private static string Unavailable => Lang.T("File tidak ditemukan atau tidak dapat dipratinjau dari proyek ini.", "The file was not found or cannot be previewed from this project.");

    [HttpPost("open")]
    public async Task<ActionResult<ApiResponse<bool>>> Open(Guid id, OpenRequest request, CancellationToken ct)
    {
        if (request.Editor is not ("notepad" or "vscode") || (request.Editor == "vscode" && request.Line is not > 0))
            return BadRequest(ApiResponse<bool>.Fail(Lang.T("Pilih editor dan nomor baris yang valid.", "Choose a valid editor and line number.")));
        if (await ResolveFileAsync(id, request.Path, ct) is not { } file)
            return NotFound(ApiResponse<bool>.Fail(Unavailable));
        try
        {
            ProcessStartInfo start;
            if (request.Editor == "vscode")
            {
                var parts = file.FullPath.Replace('\\', '/').Split('/');
                var path = string.Join('/', parts.Select((part, index) => index == 0 ? part : Uri.EscapeDataString(part)));
                start = new ProcessStartInfo(FormattableString.Invariant($"vscode://file/{path}:{request.Line}:1")) { UseShellExecute = true };
            }
            else
            {
                start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
                start.ArgumentList.Add(file.FullPath);
            }
            using var editor = Process.Start(start);
            return ApiResponse<bool>.Ok(true);
        }
        catch (Win32Exception)
        {
            var error = request.Editor == "vscode"
                ? Lang.T("VS Code tidak dapat dibuka. Pastikan VS Code terpasang dan terdaftar di Windows, atau pilih Notepad.", "VS Code could not be opened. Make sure it is installed and registered in Windows, or choose Notepad.")
                : Lang.T("Notepad tidak dapat dibuka.", "Notepad could not be opened.");
            return StatusCode(503, ApiResponse<bool>.Fail(error));
        }
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<Preview>>> Get(Guid id, [FromQuery] string path, [FromQuery] int start,
        [FromQuery] int? end, CancellationToken ct)
    {
        var last = end ?? start;
        if (start < 1 || last < start || last - start >= MaxLines)
            return BadRequest(ApiResponse<Preview>.Fail(Lang.T("Rentang baris tidak valid atau melebihi 2.000 baris.", "The line range is invalid or exceeds 2,000 lines.")));

        if (await ResolveFileAsync(id, path, ct) is not { } file)
            return NotFound(ApiResponse<Preview>.Fail(Unavailable));

        try
        {
            await using var stream = System.IO.File.OpenRead(file.FullPath);
            if (stream.Length > MaxBytes)
                return BadRequest(ApiResponse<Preview>.Fail(Lang.T("File terlalu besar untuk pratinjau (maksimal 512 KiB).", "The file is too large to preview (512 KiB maximum).")));
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, ct);
            var offset = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
            var text = Utf8.GetString(bytes, offset, bytes.Length - offset);
            if (text.Contains('\0')) throw new DecoderFallbackException();
            using var reader = new StringReader(text);
            var lines = new List<string>();
            var first = Math.Max(1, start - 12);
            var through = (long)last + 12;
            var number = 0;
            while (reader.ReadLine() is { } line)
            {
                number++;
                if (number >= first && number <= through) lines.Add(line);
            }
            if (number < last)
                return NotFound(ApiResponse<Preview>.Fail(Lang.T("Nomor baris tersebut tidak ada lagi di file.", "The requested line numbers no longer exist in the file.")));
            return ApiResponse<Preview>.Ok(new(file.RelativePath, first, last, number, lines));
        }
        catch (DecoderFallbackException)
        {
            return BadRequest(ApiResponse<Preview>.Fail(Lang.T("Pratinjau hanya mendukung file teks UTF-8.", "Preview supports UTF-8 text files only.")));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return NotFound(ApiResponse<Preview>.Fail(Unavailable));
        }
    }

    private async Task<(string FullPath, string RelativePath)?> ResolveFileAsync(Guid id, string path, CancellationToken ct)
    {
        if ((await threads.GetDetailAsync(id, ct))?.Summary.ProjectId is not { } projectId ||
            await projects.GetContextAsync(projectId, ct) is not { } project) return null;

        var scope = new WorkspaceScope(project.RootPath);
        var normalized = path.Replace('\\', '/');
        var drive = normalized.Length > 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':' && normalized[2] == '/';
        if (normalized.StartsWith('/') || normalized.IndexOf(':', drive ? 2 : 0) >= 0 ||
            normalized.IndexOfAny(['~', '"', '\'', '`', '\0']) >= 0 ||
            normalized.Split('/').Any(part => part != "." && (part.EndsWith('.') || part != part.Trim())) ||
            !scope.TryResolve(normalized, out var full, out _) || !System.IO.File.Exists(full)) return null;
        var relative = scope.ToRelative(full);
        if (scope.IsIgnoredPath(relative)) return null;
        try
        {
            for (var current = full; !current.Equals(scope.Root, StringComparison.OrdinalIgnoreCase); current = Path.GetDirectoryName(current)!)
                if ((System.IO.File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
            return (full, relative);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

internal sealed class SourcePreviewLocalAttribute : LocalOnlyAttribute
{
    protected override string DeniedMessage => Lang.T("Pratinjau file hanya tersedia di komputer ini.", "File previews are only available on this computer.");
}

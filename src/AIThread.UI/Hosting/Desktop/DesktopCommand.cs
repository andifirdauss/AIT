using System.ComponentModel;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using AIThread.Common.DTOs;

namespace AIThread.UI.Hosting.Desktop;

// These commands belong to the desktop clients, not the interactive menu. Stdout is protocol-only.
public static class DesktopCommand
{
    public static async Task<int> RunAsync(string[] args, Stream input, Stream output, Action<int> spawnTray,
        string version, HttpMessageHandler? handler = null)
    {
        var prompt = args is ["desktop-prompt", ..];
        if (prompt)
        {
            // Never inspect stdin (prompt, attachments, etc.). Even a stale installation must allow submission.
            await output.WriteAsync("{\"continue\":true}\n"u8.ToArray());
            await output.FlushAsync();
        }
        if (!TryParse(args, out var project, out var port, out var source)) return prompt ? 0 : 2;

        using var http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(500)
        })
        {
            BaseAddress = new Uri($"http://localhost:{port}/api/hub/{project:D}/"),
            MaxResponseContentBufferSize = 1024 * 1024
        };
        http.DefaultRequestHeaders.Add("X-AIT-Desktop", "1");
        var hub = new DesktopHub(http, source, () => spawnTray(port));
        if (prompt)
        {
            await hub.CallAsync("prompt_start", DesktopTools.Empty, TimeSpan.FromMilliseconds(1200));
            return 0;
        }

        try
        {
            await new DesktopProtocol(hub, project, version).ServeAsync(input, output);
            return 0;
        }
        catch (IOException) { return 1; } // Client closed a pipe.
    }

    private static bool TryParse(string[] args, out Guid project, out int port, out string source)
    {
        project = default;
        port = 0;
        source = args is ["desktop-prompt", ..] ? "cursor" : "";
        if (args is not ["desktop-mcp" or "desktop-prompt", ..] || args.Length % 2 == 0) return false;
        for (var i = 1; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            switch (args[i])
            {
                case "--project" when project == default && Guid.TryParse(value, out project) && project != default: break;
                case "--port" when port == 0 && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                    && port is >= 1 and <= 65535: break;
                case "--source" when source == "" && HubClients.IsKnown(value): source = value; break;
                default: return false;
            }
        }
        return project != default && port != 0 && source != "";
    }
}

internal sealed class DesktopHub(HttpClient http, string source, Action spawnTray)
{
    private bool _starting;
    private HubIdentityDto? _identity;

    public async Task<HubIdentityDto?> IdentifyAsync(CancellationToken ct)
    {
        if (_identity is not null) return _identity;
        // Only poll a read. A report may have been accepted even if the response was lost.
        while (true)
        {
            try
            {
                using var response = await http.GetAsync($"identity?source={source}", ct);
                _starting = false;
                if (!response.IsSuccessStatusCode) return null;
                var identity = await response.Content.ReadFromJsonAsync<ApiResponse<HubIdentityDto>>(ct);
                if (identity is { Success: true, Data: { ProjectName: { Length: <= 256 } name } details } && !string.IsNullOrWhiteSpace(name)
                    && !name.Any(char.IsControl) && (details.Knowledge || details.Database)) _identity = details;
                return _identity;
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConnectionError) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { } // Loopback connect timeout.
            catch (Exception ex) when (IsTransportFailure(ex)) { return null; }

            if (!_starting)
            {
                try { await Task.Run(spawnTray, ct).WaitAsync(ct); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or OperationCanceledException) { return null; }
                _starting = true;
            }
            try { await Task.Delay(200, ct); }
            catch (OperationCanceledException) { return null; }
        }
    }

    public async Task<string?> CallAsync(string name, JsonElement arguments, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        var ct = deadline.Token;
        if (await IdentifyAsync(ct) is null) return null;
        try
        {
            using var response = await http.PostAsJsonAsync($"tool/{name}?source={source}", arguments, ct);
            if (!response.IsSuccessStatusCode) return null;
            var result = await response.Content.ReadFromJsonAsync<ApiResponse<string>>(ct);
            return result is { Success: true } ? result.Data : null;
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            _identity = null;
            return null;
        }
    }

    private static bool IsTransportFailure(Exception ex) => ex is HttpRequestException or OperationCanceledException
        or JsonException or IOException or InvalidOperationException or NotSupportedException;
}

using System.Net.Http.Json;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.UI.Hosting.Chat;

namespace AIThread.UI.Hosting;

internal sealed class MyTaskClient(int port) : IDisposable
{
    private readonly string baseUrl = $"http://127.0.0.1:{port}";
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    public async Task AddAsync(string message, string cwd)
    {
        using var response = await _http.PostAsJsonAsync($"{baseUrl}/api/my-tasks", new { message, cwd });
        ApiResponse<MyTaskDto>? result;
        try
        {
            result = await response.Content.ReadFromJsonAsync<ApiResponse<MyTaskDto>>(ChatApiClient.Json);
        }
        catch (JsonException)
        {
            result = null;
        }

        if (!response.IsSuccessStatusCode || result is not { Success: true, Data: not null })
            throw new ChatApiException(result?.Message ?? Lang.T($"AIT tidak mengonfirmasi penyimpanan tugas (HTTP {(int)response.StatusCode}).", $"AIT did not confirm the task was saved (HTTP {(int)response.StatusCode})."));
    }

    public async Task<int> CountOpenAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            var result = await _http.GetFromJsonAsync<ApiResponse<int>>($"{baseUrl}/api/my-tasks/count", ChatApiClient.Json, deadline.Token);
            return result is { Success: true } ? result.Data : 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException
                                   || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Optional reminder; a stopped or older server must not interrupt a prompt.
            return 0;
        }
    }

    public void Dispose() => _http.Dispose();
}

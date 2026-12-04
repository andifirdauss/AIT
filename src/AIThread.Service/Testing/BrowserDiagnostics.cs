using AIThread.Service.Orchestration;

namespace AIThread.Service.Testing;

internal static class BrowserDiagnostics
{
    public static bool IsDuplicate(BrowserDiagnostic item, IReadOnlyList<BrowserDiagnostic> items)
    {
        if (!item.ConsoleResourceError || item.Url is null || item.Status is null) return false;
        return items.Any(other => other.Method is not null && other.Status == item.Status && other.Url == item.Url);
    }

    public static bool IsExpected(BrowserDiagnostic item, TestPlan test)
    {
        if (item.Method is null || item.Status is not (>= 400 and <= 599) || test.Scenarios.Count == 0
            || !Uri.TryCreate(item.Url, UriKind.Absolute, out var url)
            || !Uri.TryCreate(test.BaseUrl, UriKind.Absolute, out var origin)
            || Uri.Compare(url, origin, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) != 0)
            return false;

        // One browser can serve several scenarios; an expectation for just one must not hide another's failure.
        return test.Scenarios.All(scenario => scenario.ExpectedBrowserResponses?.Any(response => response is not null
            && response.Status == item.Status && string.Equals(response.Method, item.Method, StringComparison.OrdinalIgnoreCase)
            && string.Equals(response.Path, url.PathAndQuery, StringComparison.Ordinal)) == true);
    }
}

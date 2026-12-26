using System.Text.Json.Nodes;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class NineRouterService
{
    // An error embedded in a successful HTTP response came from the provider, not the router's key check.
    private static NineRouterException CompletionError(JsonNode error)
    {
        var message = GetString(Property(error, "message")) ?? GetString(error) ?? error.ToJsonString();
        var code = GetInt(Property(error, "code")) ?? GetInt(Property(error, "status")) ?? 502;
        return new NineRouterException(message, code) { IsProviderLoginRequired = code == 401 || IsProviderLoginError(message) };
    }
}

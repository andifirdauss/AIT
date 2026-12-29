using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.UI.Hosting.Desktop;

namespace AIThread.Tests;

public class DesktopProtocolTests
{
    private const string Project = "9ab59a75-e41a-4e7b-8665-700c599d0243";
    private const string Root = $"http://localhost:6123/api/hub/{Project}/";
    private const string Init = """
        {"jsonrpc":"2.0","id":"init","method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"desktop","version":"1"}}}
        {"jsonrpc":"2.0","method":"notifications/initialized"}
        """;
    private const string ModernMeta = """{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"desktop","version":"1"},"io.modelcontextprotocol/clientCapabilities":{}}""";
    private const string Mcp = $"desktop-mcp --project {Project} --port 6123 --source claude";
    private const string Prompt = $"desktop-prompt --project {Project} --port 6123";

    private sealed class Hub(Func<HttpRequestMessage, HttpResponseMessage>? respond = null) : HttpMessageHandler
    {
        public List<(string Method, string Url, string? Body)> Requests { get; } = [];
        public List<int> Launches { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("1", Assert.Single(request.Headers.GetValues("X-AIT-Desktop")));
            Assert.False(request.Headers.Contains("Cookie"));
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(token);
            Requests.Add((request.Method.Method, request.RequestUri!.AbsoluteUri, body));
            return respond?.Invoke(request) ?? (request.Method == HttpMethod.Get ? Identify() : Reply("first line\nsecond line"));
        }
    }

    private static HttpResponseMessage Reply(string data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(ApiResponse<string>.Ok(data)) };
    private static HttpResponseMessage Identify(bool knowledge = true, bool database = false) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(ApiResponse<HubIdentityDto>.Ok(new("Billing", knowledge, database))) };

    private static async Task<JsonElement[]> RunAsync(Hub hub, string stdin, string command = Mcp, int exit = 0)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(stdin));
        using var output = new MemoryStream();
        var status = await DesktopCommand.RunAsync(command.Split(' '), input, output, hub.Launches.Add, "1.0", hub);
        Assert.Equal(exit, status);
        if (command.StartsWith("desktop-prompt")) Assert.Equal(0L, input.Position);
        return Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("antigravity")]
    public async Task Negotiates_project_scope_and_forwards_only_valid_arguments_not_client_metadata(string source)
    {
        var hub = new Hub();
        var messages = await RunAsync(hub, Init + "\n" + """
            {"jsonrpc":"2.0","id":2,"method":"tools/list"}
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ait_get_context","_meta":{"other":"private"},"arguments":{"query":"tax"}}}
            {"jsonrpc":"2.0","id":"write","method":"tools/call","params":{"name":"ait_report_change","arguments":{"module":"Tax","summary":"Rounding","files":["tax.cs"],"tests":"passed","business":true}}}
            """, Mcp.Replace("claude", source));
        Assert.Equal(4, messages.Length);
        Assert.Equal("init", messages[0].GetProperty("id").GetString());
        var init = messages[0].GetProperty("result");
        Assert.Equal("2025-06-18", init.GetProperty("protocolVersion").GetString());
        Assert.Contains("Billing", init.GetProperty("serverInfo").GetProperty("title").GetString());
        Assert.Contains("ait_get_context", init.GetProperty("instructions").GetString());
        Assert.Contains("ait_report_change", init.GetProperty("instructions").GetString());
        var tools = messages[1].GetProperty("result").GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        Assert.Equal(new[] { "ait_get_business_rules", "ait_get_change_history", "ait_get_code_map", "ait_get_context", "ait_get_tests",
            "ait_pending_changes", "ait_propose_business_update", "ait_report_change", "ait_save_memory", "ait_search_memory" }, tools.Keys.Order(StringComparer.Ordinal));
        Assert.False(tools["ait_report_change"].GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean());
        Assert.Equal("first line\nsecond line", messages[2].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
        Assert.False(messages[3].GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Collection(hub.Requests,
            r => Assert.Equal(("GET", Root + "identity?source=" + source, (string?)null), r),
            r => Assert.Equal(("POST", Root + "tool/ait_get_context?source=" + source, """{"query":"tax"}"""), r),
            r => Assert.Equal(("POST", Root + "tool/ait_report_change?source=" + source, """{"module":"Tax","summary":"Rounding","files":["tax.cs"],"tests":"passed","business":true}"""), r));
    }

    [Fact]
    public async Task Unknown_tools_notifications_unscoped_and_malformed_calls_never_reach_the_hub()
    {
        var hub = new Hub();
        var messages = await RunAsync(hub, """{"jsonrpc":"2.0","id":0,"method":"tools/call","params":{"name":"ait_get_context"}}""" + "\n" + Init + "\n" + """
            {"jsonrpc":"2.0","method":"tools/call","params":{"name":"ait_get_context"}}
            {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"prompt_start"}}
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"../reports/approve"}}
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ait_pending_changes","arguments":{"prompt":"private"}}}
            {"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"ait_get_tests","arguments":{"query":4}}}
            {"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"ait_save_memory","arguments":{"module":"Test"}}}
            {"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"ait_report_change","arguments":{"module":"Test","summary":"test","projectId":"other"}}}
            {"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"ait_get_context","name":"ait_get_tests"}}
            {"jsonrpc":"2.0","id":8,"method":"resources/list"}
            """);
        Assert.Single(hub.Requests);
        Assert.Equal(new[] { -32600, -32602, -32602, -32602, -32602, -32602, -32602, -32700, -32601 },
            messages.Where(m => m.TryGetProperty("error", out _)).Select(ErrorCode));
    }

    [Fact]
    public async Task Database_only_lists_and_forwards_read_only_tools_without_memory_or_sql()
    {
        var hub = new Hub(r => r.Method == HttpMethod.Get ? Identify(knowledge: false, database: true) : Reply("tokenized rows"));
        var messages = await RunAsync(hub, Init + "\n" + """
            {"jsonrpc":"2.0","id":2,"method":"tools/list"}
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ait_get_context"}}
            {"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"ait_sample_database","arguments":{"database":"orders","table":"Orders","columns":["Status"],"sql":"SELECT *"}}}
            {"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"ait_sample_database","arguments":{"database":"orders","table":"Orders","columns":["Status"]}}}
            """);
        var tools = messages[1].GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString());
        Assert.Equal(new[] { "ait_list_databases", "ait_list_database_tables", "ait_describe_database_table", "ait_profile_database_column", "ait_sample_database" }, tools);
        Assert.DoesNotContain("ait_get_context", messages[0].GetProperty("result").GetProperty("instructions").GetString());
        Assert.Equal(-32602, ErrorCode(messages[2]));
        Assert.Equal(-32602, ErrorCode(messages[3]));
        Assert.False(messages[4].GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal(Root + "tool/ait_sample_database?source=claude", Assert.Single(hub.Requests, r => r.Method == "POST").Url);
    }

    private static int ErrorCode(JsonElement response) => response.GetProperty("error").GetProperty("code").GetInt32();

    [Fact]
    public async Task Oversized_frame_discards_its_tail_and_recovers_at_the_next_newline()
    {
        var hub = new Hub();
        var oversized = new string(' ', 300_000) + """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ait_pending_changes"}}""";
        var messages = await RunAsync(hub, Init + "\r\n" + oversized + "\n{bad\n" + """{"jsonrpc":"2.0","id":9,"method":"ping"}""");
        Assert.Single(hub.Requests);
        Assert.Equal(4, messages.Length);
        Assert.Equal(-32600, ErrorCode(messages[1]));
        Assert.Equal(-32700, ErrorCode(messages[2]));
        Assert.Equal(9, messages[3].GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Modern_discovery_and_calls_use_per_request_metadata_without_a_session()
    {
        var hub = new Hub();
        var messages = await RunAsync(hub, $$$"""
            {"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{{{ModernMeta}}} }}
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"_meta":{{{ModernMeta}}},"name":"ait_pending_changes"}}
            {"jsonrpc":"2.0","id":3,"method":"tools/list"}
            """, Mcp.Replace("claude", "cursor"));
        Assert.Equal("2026-07-28", messages[0].GetProperty("result").GetProperty("supportedVersions")[0].GetString());
        Assert.Equal("complete", messages[1].GetProperty("result").GetProperty("resultType").GetString());
        Assert.Equal(-32600, ErrorCode(messages[2]));
        Assert.Equal(("POST", Root + "tool/ait_pending_changes?source=cursor", "{}"), hub.Requests.Last());
    }

    [Fact]
    public async Task Refused_connection_launches_the_tray_once_but_lost_report_response_is_not_replayed()
    {
        var first = true;
        var hub = new Hub(request =>
        {
            if (first)
            {
                first = false;
                throw new HttpRequestException(HttpRequestError.ConnectionError);
            }
            if (request.Method == HttpMethod.Get) return Identify();
            throw new HttpRequestException("Lost response");
        });
        var messages = await RunAsync(hub, Init + "\n" + """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"ait_report_change","arguments":{"module":"A","summary":"Done"}}}""");
        Assert.Equal(6123, Assert.Single(hub.Launches));
        Assert.Single(hub.Requests, r => r.Method == "POST");
        Assert.True(messages[1].GetProperty("result").GetProperty("isError").GetBoolean());
    }

    [Theory]
    [InlineData("desktop-prompt --port 0")]
    [InlineData(Prompt + " --source claude")]
    [InlineData(Prompt + " --source codex")]
    [InlineData(Prompt + " --port 8000")]
    [InlineData(Prompt + " --host example.org")]
    public async Task Invalid_configuration_allows_prompt_without_network_or_stdout_noise(string command)
    {
        var hub = new Hub();
        var answer = Assert.Single(await RunAsync(hub, "confidential", command));
        Assert.Equal("{\"continue\":true}", answer.GetRawText());
        Assert.Empty(hub.Requests);
    }

    [Theory]
    [InlineData(Mcp + " --project " + Project)]
    [InlineData(Mcp + " --source codex")]
    [InlineData("desktop-mcp --project " + Project + " --port 6123 --source codex&other")]
    [InlineData("desktop-mcp --project " + Project + " --port 65536 --source cursor")]
    [InlineData("desktop-mcp --project " + Project + " --port 6123 --source cursor&other")]
    [InlineData("desktop-mcp --project " + Project + " --port 6123")]
    public async Task Invalid_mcp_scope_does_not_start(string command)
    {
        var hub = new Hub();
        Assert.Empty(await RunAsync(hub, Init, command, exit: 2));
        Assert.Empty(hub.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task Prompt_sends_only_an_empty_cursor_event_and_always_allows_submission(HttpStatusCode status)
    {
        var hub = new Hub(r => r.Method == HttpMethod.Get ? Identify() : new HttpResponseMessage(status) { Content = new StringContent("bad JSON") });
        var response = Assert.Single(await RunAsync(hub, """{"prompt":"private","attachments":["do not copy"]}""", Prompt));
        Assert.Equal("{\"continue\":true}", response.GetRawText());
        Assert.Equal(("POST", Root + "tool/prompt_start?source=cursor", "{}"), hub.Requests.Last());
        Assert.Empty(hub.Launches);
    }

    [Fact]
    public async Task Disabled_identity_never_receives_tool_arguments_or_starts_another_instance()
    {
        var hub = new Hub(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        var messages = await RunAsync(hub, Init + "\n" + """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ait_get_context","arguments":{"query":"private"}}}""");
        Assert.True(messages[1].GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.All(hub.Requests, r => Assert.Equal("GET", r.Method));
        Assert.Empty(hub.Launches);
    }
}

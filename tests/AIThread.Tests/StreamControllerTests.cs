using System.Text.Json;
using System.Threading.Channels;
using AIThread.API;
using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Data.Messaging;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.UI.Hosting.Chat;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public sealed class StreamControllerTests
{
    [Theory]
    [InlineData(null, false, true, true)]
    [InlineData("sidebar.", false, true, true)]
    [InlineData("sidebar.activity", false, true, false)]
    [InlineData("sidebar.work", false, false, true)]
    [InlineData("sidebar.", true, false, false)]
    public async Task Sidebar_frames_respect_global_prefixes_and_keep_their_wire_shapes(
        string? types, bool scoped, bool sendAreas, bool sendWork)
    {
        var bus = new FiniteBus();
        ISidebarActivity tracker = new SidebarActivity(bus);
        using var lease = tracker.Begin(SidebarArea.Dashboard | SidebarArea.Cli, SidebarOperation.RunThread);
        var work = Assert.Single(tracker.WorkSnapshot());
        var frames = await ReadAsync(bus, tracker, scoped ? Guid.NewGuid() : null, types);
        var areas = frames.Where(e => e.Type == AppEventTypes.SidebarActivity).ToArray();
        var details = frames.Where(e => e.Type == AppEventTypes.SidebarWork).ToArray();
        Assert.Equal(sendAreas ? 2 : 0, areas.Length);
        Assert.Equal(sendWork ? 2 : 0, details.Length);
        foreach (var frame in areas)
            Assert.Equal(["dashboard", "cli"], Payload(frame).EnumerateArray().Select(area => area.GetString()));
        foreach (var frame in details)
        {
            var item = Assert.Single(Payload(frame).EnumerateArray());
            Assert.Equal(work.Id, item.GetProperty("id").GetInt64());
            Assert.Equal(work.Areas, item.GetProperty("areas").EnumerateArray().Select(area => area.GetString()));
            Assert.Equal("RunThread", item.GetProperty("operation").GetString());
            Assert.Equal(work.StartedAt, item.GetProperty("startedAt").GetDateTime());
            Assert.Equal(DateTimeKind.Utc, item.GetProperty("startedAt").GetDateTime().Kind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("endedAt").ValueKind);
        }
    }

    [Fact]
    public async Task Idle_and_fast_finished_work_can_be_read_after_reconnecting()
    {
        var bus = new FiniteBus();
        ISidebarActivity tracker = new SidebarActivity(bus);
        var idle = await ReadAsync(bus, tracker, null, "sidebar.");
        Assert.Equal(4, idle.Count);
        Assert.All(idle, frame => Assert.Empty(Payload(frame).EnumerateArray()));

        long id;
        using (tracker.Begin(SidebarArea.BusinessMemory, SidebarOperation.PreviewWiki))
            id = Assert.Single(tracker.WorkSnapshot()).Id;

        var reconnect = await ReadAsync(bus, tracker, null, "sidebar.");
        Assert.All(reconnect.Where(e => e.Type == AppEventTypes.SidebarActivity),
            frame => Assert.Empty(Payload(frame).EnumerateArray()));
        var details = reconnect.Where(e => e.Type == AppEventTypes.SidebarWork).ToArray();
        Assert.Equal(2, details.Length);
        foreach (var frame in details)
        {
            var item = Assert.Single(Payload(frame).EnumerateArray());
            Assert.Equal(id, item.GetProperty("id").GetInt64());
            Assert.Equal(DateTimeKind.Utc, item.GetProperty("endedAt").GetDateTime().Kind);
            Assert.True(item.GetProperty("endedAt").GetDateTime() >= item.GetProperty("startedAt").GetDateTime());
        }
    }

    private static JsonElement Payload(AppEvent frame)
    {
        Assert.Null(frame.ThreadId);
        Assert.Equal(DateTimeKind.Utc, frame.Timestamp.Kind);
        return Assert.IsType<JsonElement>(frame.Data);
    }

    private static async Task<List<AppEvent>> ReadAsync(FiniteBus bus, ISidebarActivity tracker, Guid? threadId, string? types)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers().AddApiControllers();
        using var provider = services.BuildServiceProvider();
        using var body = new MemoryStream();
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Response.Body = body;
        var controller = new StreamController(bus, new ScriptedRouter(), tracker)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        await controller.Get(threadId, types).ExecuteAsync(http);
        body.Position = 0;
        using var reader = new StreamReader(body);
        var frames = new List<AppEvent>();
        await foreach (var evt in ChatApiClient.ReadEventsAsync(reader, CancellationToken.None)) frames.Add(evt);
        return frames;
    }

    private sealed class FiniteBus : IEventBus
    {
        public void Publish(AppEvent evt) { }

        public IEventSubscription Subscribe(Func<AppEvent, bool>? filter = null)
        {
            var channel = Channel.CreateUnbounded<AppEvent>();
            foreach (var type in new[] { AppEventTypes.SidebarActivity, AppEventTypes.SidebarWork })
            {
                var evt = AppEvent.Create(type, null);
                if (filter?.Invoke(evt) != false) channel.Writer.TryWrite(evt);
            }
            channel.Writer.Complete();
            return new Subscription(channel.Reader);
        }

        private sealed class Subscription(ChannelReader<AppEvent> reader) : IEventSubscription
        {
            public ChannelReader<AppEvent> Reader => reader;
            public void Dispose() { }
        }
    }
}

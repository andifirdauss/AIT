using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Messaging;
using AIThread.UI.Hosting;

namespace AIThread.Tests;

public class TrayNotificationTests
{
    private static AppEvent Extracted(int saved, bool failed) => AppEvent.Create(AppEventTypes.MemoryExtracted, new MemoryExtractedDto(saved, failed), Guid.NewGuid());

    [Fact]
    public void The_text_says_how_the_extraction_ended_in_the_language_of_the_ui()
    {
        using (Lang.Use("en"))
        {
            Assert.Equal("1 new memory saved.", TrayNotifications.Text(Extracted(1, false)));
            Assert.Equal("Memory extraction failed.", TrayNotifications.Text(Extracted(0, true)));
        }
        using (Lang.Use("id"))
            Assert.Equal("1 memory baru tersimpan.", TrayNotifications.Text(Extracted(1, false)));
    }

    [Fact]
    public void Nothing_saved_is_not_worth_a_notification() =>
        Assert.Null(TrayNotifications.Text(Extracted(0, false)));

    [Fact]
    public async Task Memory_extractions_and_project_notices_reach_the_desktop_until_the_tray_closes()
    {
        var bus = new InProcessEventBus();
        var shown = new List<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var forwarding = TrayNotifications.ForwardAsync(bus, text =>
        {
            shown.Add(text);
            if (shown.Count == 2) stop.Cancel();
        }, stop.Token);

        var notice = new HubNoticeDto(Guid.NewGuid(), "Billing", "report", "Laporan menunggu persetujuan.");
        bus.Publish(AppEvent.Create(AppEventTypes.ThreadUpdated, notice));
        bus.Publish(Extracted(2, false));
        bus.Publish(AppEvent.Create(AppEventTypes.HubNotice, notice));

        await forwarding.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Collection(shown,
            text => Assert.Contains("2", text),
            text => Assert.Equal("Billing: Laporan menunggu persetujuan.", text));
    }
}

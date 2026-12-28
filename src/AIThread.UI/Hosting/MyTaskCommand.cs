using System.Net.Sockets;
using System.Runtime.Versioning;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.UI.Hosting.Chat;

namespace AIThread.UI.Hosting;

[SupportedOSPlatform("windows")]
internal static class MyTaskCommand
{
    public static async Task<int> AddAsync(int port, string message)
    {
        using var client = new MyTaskClient(port);
        try
        {
            try
            {
                await client.AddAsync(message, Environment.CurrentDirectory);
                Console.WriteLine(Lang.T("Tugas disimpan di Tugas Saya.", "Task saved in My Tasks."));
            }
            catch (HttpRequestException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
                // Nothing reached the local listener. Save atomically in the same per-user store, without the server's catalog.
                IMyTaskService tasks = new MyTaskService();
                await tasks.CreateAsync(new MyTaskCreateRequest(message));
                Console.WriteLine(Lang.T("Tugas disimpan di Tugas Saya tanpa klasifikasi.", "Task saved in My Tasks without classification."));
            }
            return ChatCommand.Ok;
        }
        catch (MyTaskValidationException ex)
        {
            Console.Error.WriteLine(Lang.T(ex.MessageId, ex.MessageEn));
        }
        catch (ChatApiException ex)
        {
            Console.Error.WriteLine(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(Lang.T("Penyimpanan tugas tidak dapat dikonfirmasi. Periksa Tugas Saya sebelum mencoba lagi.",
                "Task save could not be confirmed. Check My Tasks before trying again."));
        }
        return ChatCommand.Failed;
    }
}

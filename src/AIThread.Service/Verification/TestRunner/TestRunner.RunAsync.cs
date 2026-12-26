using AIThread.Common.IO;

namespace AIThread.Service.Verification;

public sealed partial class TestRunner
{
    // Tujuan: menjalankan suite test dengan report sementara dan batas konkurensi per root.
    // Edge case: direktori report dihapus pada akhir proses; kegagalan penghapusan diabaikan bila runner masih memegang file.
    public async Task<TestRunResult> RunAsync(TestSuite suite, IReadOnlyList<TestTarget>? targets, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var gate = RootGates.For(suite.Root);
        await gate.WaitAsync(cancellationToken);
        string? reportDirectory = null;
        try
        {
            reportDirectory = Path.Combine(AppStorage.CreateTempFolder("test-reports"), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(reportDirectory);
            var reportFile = Path.Combine(reportDirectory, suite.Format == TestReportFormat.JUnitXml ? "report.xml" : "report.json");
            var command = TestCommandResolver.Command(suite, targets, reportFile);
            return await RunCoreAsync(command, timeout, cancellationToken);
        }
        finally
        {
            gate.Release();
            if (reportDirectory is not null)
            {
                try { Directory.Delete(reportDirectory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A runner process that outlived the kill may still hold a file.
                }
            }
        }
    }
}

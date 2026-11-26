using System.IO;
using System.Text.Json;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.Services;

internal static class ResponseWindowChecks
{
    public static void Run()
    {
        int original = ProtocolConstants.SharedResponseWindowMs;
        string originalPath = ResponseWindowSettings.StoragePath;
        string directory = Path.Combine(Path.GetTempPath(), "fcu-rw-" + Guid.NewGuid().ToString("N"));
        try
        {
            Program.Check(original == ProtocolConstants.SharedResponseWindowDefaultMs, "shared window defaults to 200");
            Program.Check(ProtocolConstants.ENTER_BL_ACK_TIMEOUT_MS == 2000, "upgrade ack timeout stays 2s");
            Program.Check(!ProtocolConstants.TrySetSharedResponseWindowMs(49), "49ms rejected");
            Program.Check(!ProtocolConstants.TrySetSharedResponseWindowMs(5001), "5001ms rejected");
            Program.Check(ProtocolConstants.SharedResponseWindowMs == 200, "rejected values keep 200");
            Program.Check(ProtocolConstants.TrySetSharedResponseWindowMs(50) && ProtocolConstants.SharedResponseWindowMs == 50, "50ms accepted");
            Program.Check(ProtocolConstants.TrySetSharedResponseWindowMs(5000) && ProtocolConstants.SharedResponseWindowMs == 5000, "5000ms accepted");

            Directory.CreateDirectory(directory);
            ResponseWindowSettings.StoragePath = Path.Combine(directory, "shared-response-window.json");
            Program.Check(ProtocolConstants.TrySetSharedResponseWindowMs(800), "800ms accepted");
            ResponseWindowSettings.SaveCurrent();
            Program.Check(ProtocolConstants.TrySetSharedResponseWindowMs(200), "reset before reload");
            Program.Check(ResponseWindowSettings.LoadIntoProtocol(out string? error) && error == null &&
                ProtocolConstants.SharedResponseWindowMs == 800, "saved window reloads");

            File.WriteAllText(ResponseWindowSettings.StoragePath, "{");
            Program.Check(!ResponseWindowSettings.LoadIntoProtocol(out error) && error != null &&
                ProtocolConstants.SharedResponseWindowMs == 200, "corrupt file falls back to 200");
            File.WriteAllText(ResponseWindowSettings.StoragePath, JsonSerializer.Serialize(new { sharedResponseWindowMs = 10 }));
            Program.Check(!ResponseWindowSettings.LoadIntoProtocol(out error) &&
                ProtocolConstants.SharedResponseWindowMs == 200, "out-of-range file falls back to 200");
            File.Delete(ResponseWindowSettings.StoragePath);
            Program.Check(ProtocolConstants.TrySetSharedResponseWindowMs(800), "memory value before missing file");
            Program.Check(ResponseWindowSettings.LoadIntoProtocol(out error) && error == null &&
                ProtocolConstants.SharedResponseWindowMs == 200, "missing file uses 200");

            Program.Check(ProtocolConstants.TrySetSharedResponseWindowMs(400), "400ms for query");
            long now = 0;
            var queries = new OrdinaryQueryTracker(() => now);
            byte[] serialNumber = ProtocolHandler.BuildRequestFrame(1, 1, Array.Empty<byte>());
            queries.Sent(serialNumber);
            now = 399;
            Program.Check(queries.IsBusy && !queries.Expire(), "query waits until the configured window");
            now = 400;
            Program.Check(queries.Expire() && !queries.IsBusy && queries.MayHaveLateReply, "query expires at the configured window and isolates");
            now = 799;
            Program.Check(queries.MayHaveLateReply, "late-reply isolation lasts one configured window");
            now = 800;
            Program.Check(!queries.MayHaveLateReply, "late-reply isolation ends with the configured window");

            Program.Check(ProtocolConstants.TrySetSharedResponseWindowMs(50), "50ms while drain stays 5s");
            now = 0;
            bool ready = false;
            var session = new ParameterWriteSession(_ => true, () => ready, () => now);
            byte[] seq = Convert.FromHexString("05010200320032003C0064");
            Program.Check(session.Write(1, 4, seq, "时序") && session.IsBusy, "drain starts under a short window");
            now = 4999;
            session.Tick();
            Program.Check(session.IsBusy && session.Status.Contains("尚未发送"), "5s drain does not follow the shared window");
            now = 5000;
            session.Tick();
            Program.Check(!session.IsBusy && session.Status.Contains("尚未发送"), "drain still ends at 5s");

            now = 0;
            var writing = new ParameterWriteSession(_ => true, () => true, () => now);
            Program.Check(writing.Write(1, 4, seq, "时序") && writing.IsBusy, "write uses the shared window");
            now = 49;
            writing.Tick();
            Program.Check(writing.IsBusy, "write still waiting inside 50ms");
            now = 50;
            writing.Tick();
            Program.Check(!writing.IsBusy && writing.MayHaveLateAck && writing.Status.Contains("超时"), "write times out at the configured window");
        }
        finally
        {
            ProtocolConstants.TrySetSharedResponseWindowMs(ProtocolConstants.SharedResponseWindowDefaultMs);
            ResponseWindowSettings.StoragePath = originalPath;
            if (Directory.Exists(directory))
            {
                try { Directory.Delete(directory, true); } catch (IOException) { }
            }
        }
    }
}

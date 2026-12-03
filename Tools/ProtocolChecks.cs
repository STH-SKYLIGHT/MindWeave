using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MindWeave;

internal static class ProtocolChecks
{
    public static async Task Run()
    {
        await Check("auto", false, false);
        await Check("chatcompletions", false, true);
        await Check("anthropic", true, false);
        await Check("auto", true, true);
    }
    private static async Task Check(string protocol, bool anthropic, bool fullUrl)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var suffix = anthropic ? "/messages" : "/chat/completions";
        var endpoint = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1" + (fullUrl ? suffix : "");
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(timeout.Token); using var stream = client.GetStream();
            var header = new List<byte>(); var one = new byte[1];
            while (header.Count < 16384)
            {
                await stream.ReadExactlyAsync(one, timeout.Token); header.Add(one[0]);
                if (header.Count >= 4 && header.TakeLast(4).SequenceEqual(new byte[] { 13, 10, 13, 10 })) break;
            }
            var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
            var length = int.Parse(lines.First(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':')[1]);
            var bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, timeout.Token);
            using var body = JsonDocument.Parse(bytes);
            var expectedHeader = anthropic ? "x-api-key: local-test-key" : "Authorization: Bearer local-test-key";
            if (lines[0] != $"POST /v1{suffix} HTTP/1.1" || !lines.Any(line => line.Equals(expectedHeader, StringComparison.OrdinalIgnoreCase)) || body.RootElement.GetProperty("model").GetString() != "custom-model-v9" || body.RootElement.TryGetProperty("system", out _) != anthropic)
                throw new InvalidOperationException("Protocol request mismatch");
            object response = anthropic ? new { content = new[] { new { type = "text", text = "protocol-ok" } } } : new { choices = new[] { new { message = new { content = "protocol-ok" } } } };
            var payload = JsonSerializer.SerializeToUtf8Bytes(response);
            var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(responseHeader, timeout.Token); await stream.WriteAsync(payload, timeout.Token);
        }, timeout.Token);
        var response = await CloudApi.CompleteAsync(new ProviderSettings { Provider = "自定义服务商", Protocol = protocol, Model = "custom-model-v9", ApiKey = "local-test-key", Endpoint = endpoint }, "test", new { message = "hello" }, timeout.Token);
        await server;
        if (response != "protocol-ok") throw new InvalidOperationException("Protocol response mismatch");
        Console.WriteLine($"PASS arbitrary provider/model: {protocol}, {(fullUrl ? "full URL" : "base URL")}, {suffix}");
    }
}

using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MindWeave;

public static class CloudApi
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(100) };
    public static async Task<string> CompleteAsync(ProviderSettings settings, string instruction, object input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || string.IsNullOrWhiteSpace(settings.Model)) throw new InvalidOperationException("请填写模型和 API 密钥。");
        var anthropic = UsesAnthropic(settings);
        var endpoint = Endpoint(settings.Endpoint, anthropic ? "messages" : "chat/completions");
        var payload = JsonSerializer.Serialize(input);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (settings.Language == "en") instruction += "\nWrite user-facing explanations in English.";
        object body;
        if (anthropic)
        {
            request.Headers.Add("x-api-key", settings.ApiKey); request.Headers.Add("anthropic-version", "2023-06-01");
            body = new { model = settings.Model, max_tokens = 8192, system = instruction, messages = new[] { new { role = "user", content = payload } } };
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            body = new { model = settings.Model, messages = new[] { new { role = "system", content = instruction }, new { role = "user", content = payload } } };
        }
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream(); var bytes = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(bytes, token)) > 0) { buffer.Write(bytes, 0, read); if (buffer.Length > 2 * 1024 * 1024) throw new InvalidDataException("API 响应过大。"); }
        var text = Encoding.UTF8.GetString(buffer.ToArray());
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"API {(int)response.StatusCode}: {text[..Math.Min(700, text.Length)]}");
        using var json = JsonDocument.Parse(text);
        return anthropic
            ? string.Join("\n", json.RootElement.GetProperty("content").EnumerateArray().Where(i => i.TryGetProperty("type", out var t) && t.GetString() == "text").Select(i => i.GetProperty("text").GetString()))
            : json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }
    private static bool UsesAnthropic(ProviderSettings settings)
    {
        if (settings.Protocol.Equals("anthropic", StringComparison.OrdinalIgnoreCase)) return true;
        if (settings.Protocol.Equals("chatcompletions", StringComparison.OrdinalIgnoreCase)) return false;
        if (!settings.Protocol.Equals("auto", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("未知 API 协议。");
        if (Uri.TryCreate(settings.Endpoint.Trim(), UriKind.Absolute, out var uri))
        {
            var path = uri.AbsolutePath.TrimEnd('/');
            if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return false;
            if (path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("api.anthropic.com", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
    private static Uri Endpoint(string input, string suffix)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) throw new InvalidOperationException("API 地址须为 HTTPS（本机接口可使用 HTTP）。");
        return uri.AbsolutePath.TrimEnd('/').EndsWith('/' + suffix, StringComparison.OrdinalIgnoreCase) ? uri : new Uri(uri.AbsoluteUri.TrimEnd('/') + "/" + suffix);
    }
    public static JsonDocument ParseJson(string text)
    {
        var start = text.IndexOf('{'); var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) throw new InvalidDataException("模型未返回有效的 JSON。");
        return JsonDocument.Parse(text[start..(end + 1)], new JsonDocumentOptions { MaxDepth = 140 });
    }
}

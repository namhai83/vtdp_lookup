using System.Net.Http.Json;
using System.Text.Json;

namespace VtdpLookup.Llm;

/// Chế độ CLOUD (Google Gemini). Chỉ dùng cho bộ dữ liệu giả lập để so sánh chất lượng.
public sealed class GeminiClient : ILlmClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly string _model;
    private readonly string _apiKey;

    public GeminiClient(string model, string apiKey)
    {
        _model = model;
        _apiKey = apiKey;
    }

    public string Name => $"gemini:{_model}";
    public bool IsCloud => true;

    public async Task<string> CompleteAsync(string prompt, CancellationToken ct = default)
    {
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{_model}:generateContent";

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("x-goog-api-key", _apiKey);
        req.Content = JsonContent.Create(new
        {
            contents = new[] { new { parts = new[] { new { text = prompt } } } }
        });

        using var res = await _http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"Gemini lỗi {(int)res.StatusCode}: {body}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement
            .GetProperty("candidates")[0]
            .GetProperty("content")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString() ?? "";
    }

    public void Dispose() => _http.Dispose();
}

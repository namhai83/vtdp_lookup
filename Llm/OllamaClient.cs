using System.Net.Http.Json;
using System.Text.Json;

namespace VtdpLookup.Llm;

/// Chế độ LOCAL: chạy mô hình cục bộ qua Ollama (CPU được, không cần GPU). Dữ liệu không rời máy.
public sealed class OllamaClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly string _model;

    public OllamaClient(string baseUrl, string model)
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromMinutes(5)
        };
        _model = model;
    }

    public string Name => $"ollama:{_model}";
    public bool IsCloud => false;

    public async Task<string> CompleteAsync(string prompt, CancellationToken ct = default)
    {
        using var res = await _http.PostAsJsonAsync("/api/generate",
            new { model = _model, prompt, stream = false, format = "json" }, ct);
        res.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        return doc.RootElement.GetProperty("response").GetString() ?? "";
    }

    public void Dispose() => _http.Dispose();
}

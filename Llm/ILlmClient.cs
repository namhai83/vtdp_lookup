namespace VtdpLookup.Llm;

public interface ILlmClient : IDisposable
{
    string Name { get; }

    /// true nếu prompt được gửi lên cloud. Dữ liệu thật tuyệt đối không được đi qua client này.
    bool IsCloud { get; }

    Task<string> CompleteAsync(string prompt, CancellationToken ct = default);
}

public static class LlmFactory
{
    public static ILlmClient Create(LlmConfig cfg, string provider) => provider.ToLowerInvariant() switch
    {
        "gemini" => new GeminiClient(
            cfg.GeminiModel,
            Environment.GetEnvironmentVariable(cfg.GeminiApiKeyEnv)
                ?? throw new InvalidOperationException($"Chưa đặt biến môi trường {cfg.GeminiApiKeyEnv}")),

        "ollama" => new OllamaClient(cfg.OllamaUrl, cfg.OllamaModel),

        _ => throw new ArgumentException($"Không hỗ trợ provider: {provider}. Dùng 'gemini' hoặc 'ollama'.")
    };
}

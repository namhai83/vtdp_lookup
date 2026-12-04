using System.Text.Json;

namespace VtdpLookup;

public sealed record ItemStatus(
    string System,
    string Key,
    string RawText,
    DateTimeOffset AsOf,
    string? ScreenshotPath);

public sealed record SystemConfig(
    string Name,
    string LoginUrl,
    string LoginPathFragment,
    string SearchUrl,
    string SearchInput,
    string SearchButton,
    string LastPageButton,
    List<string> ResultColumns);

public sealed record LlmConfig(
    string GeminiModel,
    string GeminiApiKeyEnv,
    string OllamaUrl,
    string OllamaModel);

public sealed record AppConfig(
    string ProfilesDir,
    string LogDir,
    List<SystemConfig> Systems,
    LlmConfig Llm);

public static class Config
{
    public static AppConfig Load(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<AppConfig>(json,
                   new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
               ?? throw new InvalidOperationException($"Không đọc được cấu hình: {path}");
    }
}

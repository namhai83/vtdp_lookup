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
    List<string> ResultColumns,
    string? ExpectedAccount = null,
    string? Group = null,
    string? Profile = null,
    string Reader = "ej2",
    string? ResultAnchor = null,
    List<string>? AllowedPostPaths = null,
    string? NextPageButton = null,
    string? OpenRowCell = null,
    string? DetailLabel = null)
{
    /// Nhóm hệ thống (ví dụ RIMS gồm nhiều nguồn tra cứu); mặc định là chính Name.
    public string GroupName => Group ?? Name;

    /// Thư mục profile và cookie dùng chung; mặc định là Name.
    public string ProfileName => Profile ?? Name;
}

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
    /// Đọc appsettings.json, sau đó áp dụng appsettings.local.json (không đưa lên git) nếu có.
    /// File local chứa thông tin cá nhân như tên tài khoản kiểm tra đăng nhập:
    /// { "ExpectedAccounts": { "<tên nhóm hệ thống>": "<chuỗi hiển thị khi đã đăng nhập>" } }
    public static AppConfig Load(string path)
    {
        var json = File.ReadAllText(path);
        var cfg = JsonSerializer.Deserialize<AppConfig>(json,
                      new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                  ?? throw new InvalidOperationException($"Không đọc được cấu hình: {path}");

        var localPath = Path.Combine(Path.GetDirectoryName(path) ?? "", "appsettings.local.json");
        if (!File.Exists(localPath))
            return cfg;

        using var doc = JsonDocument.Parse(File.ReadAllText(localPath));
        if (!doc.RootElement.TryGetProperty("ExpectedAccounts", out var accounts))
            return cfg;

        var updated = cfg.Systems.Select(s =>
            accounts.TryGetProperty(s.GroupName, out var acc) && acc.ValueKind == JsonValueKind.String
                ? s with { ExpectedAccount = acc.GetString() }
                : s).ToList();

        return cfg with { Systems = updated };
    }
}

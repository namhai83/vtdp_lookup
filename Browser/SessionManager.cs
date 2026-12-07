using Microsoft.Playwright;

namespace VtdpLookup.Browser;

/// Quản lý phiên đăng nhập: mỗi hệ thống có một profile trình duyệt riêng.
/// Đăng nhập (kèm MFA) làm thủ công một lần; các lần tra cứu sau dùng lại cookie trong profile.
public static class SessionManager
{
    public static string ProfileDir(AppConfig cfg, string system) =>
        Path.Combine(Environment.ExpandEnvironmentVariables(cfg.ProfilesDir), system);

    /// File cookie đã lưu sau khi đăng nhập. Cần thiết vì một số hệ thống (SSO CAS) dùng cookie phiên
    /// không có hạn, và Chromium xóa loại cookie này khi đóng trình duyệt nên profile không giữ được.
    public static string CookieFilePath(AppConfig cfg, string system) =>
        Path.Combine(ProfileDir(cfg, system), "session-cookies.json");

    private sealed record SavedCookie(string Name, string Value, string Domain, string Path,
        double Expires, bool HttpOnly, bool Secure, string? SameSite);

    public static async Task SaveCookiesAsync(IBrowserContext ctx, string file)
    {
        var cookies = await ctx.CookiesAsync();
        var saved = cookies.Select(c => new SavedCookie(c.Name, c.Value, c.Domain, c.Path,
            c.Expires, c.HttpOnly, c.Secure, c.SameSite.ToString())).ToList();
        await File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(saved));
    }

    public static async Task RestoreCookiesAsync(IBrowserContext ctx, string file)
    {
        if (!File.Exists(file))
            return;

        var saved = System.Text.Json.JsonSerializer.Deserialize<List<SavedCookie>>(await File.ReadAllTextAsync(file))
                    ?? new List<SavedCookie>();
        if (saved.Count == 0)
            return;

        var cookies = saved.Select(s => new Cookie
        {
            Name = s.Name,
            Value = s.Value,
            Domain = s.Domain,
            Path = s.Path,
            Expires = (float)s.Expires,
            HttpOnly = s.HttpOnly,
            Secure = s.Secure,
            SameSite = Enum.TryParse<SameSiteAttribute>(s.SameSite, out var ss) ? ss : null,
        }).ToList();

        await ctx.AddCookiesAsync(cookies);
    }

    public static async Task LoginInteractiveAsync(IPlaywright pw, AppConfig cfg, SystemConfig sys)
    {
        var dir = ProfileDir(cfg, sys.ProfileName);
        Directory.CreateDirectory(dir);
        var cookieFile = CookieFilePath(cfg, sys.ProfileName);

        await using var ctx = await pw.Chromium.LaunchPersistentContextAsync(dir,
            new BrowserTypeLaunchPersistentContextOptions { Headless = false });
        await RestoreCookiesAsync(ctx, cookieFile);

        var page = ctx.Pages.FirstOrDefault() ?? await ctx.NewPageAsync();
        await page.GotoAsync(sys.LoginUrl);

        var expected = sys.ExpectedAccount;
        Console.WriteLine($"[{sys.Name}] Hãy đăng nhập và xác thực MFA trong cửa sổ trình duyệt.");
        Console.WriteLine(expected is null
            ? "Chương trình sẽ tự lưu phiên khi vào được trang làm việc (tối đa 10 phút)."
            : $"Chương trình sẽ tự lưu phiên khi trang hiển thị tài khoản '{expected}' (tối đa 10 phút).");

        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(10);
        while (DateTime.UtcNow < deadline)
        {
            if (page.IsClosed)
            {
                Console.WriteLine($"[{sys.Name}] Cửa sổ đã bị đóng trước khi lưu phiên.");
                return;
            }

            await Task.Delay(2000);
            if (page.IsClosed || !IsLoggedIn(page, sys))
                continue;

            if (expected is null || (await page.Locator("body").InnerTextAsync()).Contains(expected, StringComparison.OrdinalIgnoreCase))
            {
                await page.WaitForLoadStateAsync(LoadState.Load);
                await SaveCookiesAsync(ctx, cookieFile);
                Console.WriteLine($"[{sys.Name}] Đã lưu phiên vào {dir} (cookie: {cookieFile})");
                return;
            }
        }

        Console.WriteLine($"[{sys.Name}] Hết 10 phút mà chưa thấy {(expected is null ? "trang làm việc" : $"tài khoản '{expected}'")}. Chạy lại lệnh login.");
    }

    /// Đã đăng nhập khi trang hiện tại nằm trên host của hệ thống (sau khi SSO redirect về)
    /// và, nếu có khai báo LoginPathFragment, URL không chứa chuỗi đó.
    public static bool IsLoggedIn(IPage page, SystemConfig sys)
    {
        if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var current)) return false;
        var systemHost = new Uri(sys.LoginUrl).Host;

        var onSystemHost = current.Host.Equals(systemHost, StringComparison.OrdinalIgnoreCase);
        var notLoginPath = string.IsNullOrEmpty(sys.LoginPathFragment)
            || !page.Url.Contains(sys.LoginPathFragment, StringComparison.OrdinalIgnoreCase);

        return onSystemHost && notLoginPath;
    }

    /// Chỉ cho phép GET tới host hệ thống; mọi request ghi (POST/PUT/DELETE...) bị chặn ở tầng mạng.
    /// Nếu ô tìm kiếm của hệ thống dùng form POST, cần thêm ngoại lệ có kiểm soát cho đường dẫn đó.
    /// So khớp đường dẫn với mẫu. '*' khớp đúng một đoạn (không chứa '/'), ví dụ /web/dataset/call_kw/*/read.
    public static bool PathMatches(string pattern, string path)
    {
        if (!pattern.Contains('*'))
            return path.Equals(pattern, StringComparison.OrdinalIgnoreCase);

        var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", "[^/]+") + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(path, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// allowedPostPaths: ngoại lệ có kiểm soát cho các truy vấn đọc dùng POST (đường dẫn cụ thể hoặc mẫu có '*').
    public static async Task BlockWritesAsync(IBrowserContext ctx, string host, IReadOnlyList<string>? allowedPostPaths = null)
    {
        var allowed = allowedPostPaths ?? Array.Empty<string>();

        await ctx.RouteAsync("**/*", async route =>
        {
            var req = route.Request;
            var uri = new Uri(req.Url);
            var isSystemHost = uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase);

            var isAllowedPost = req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase)
                && allowed.Any(p => PathMatches(p, uri.AbsolutePath));

            if (isSystemHost && !req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) && !isAllowedPost)
            {
                await route.AbortAsync();
                return;
            }
            await route.ContinueAsync();
        });
    }
}

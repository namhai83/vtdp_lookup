using Microsoft.Playwright;

namespace VtdpLookup.Browser;

/// Quản lý phiên đăng nhập: mỗi hệ thống có một profile trình duyệt riêng.
/// Đăng nhập (kèm MFA) làm thủ công một lần; các lần tra cứu sau dùng lại cookie trong profile.
public static class SessionManager
{
    public static string ProfileDir(AppConfig cfg, string system) =>
        Path.Combine(Environment.ExpandEnvironmentVariables(cfg.ProfilesDir), system);

    public static async Task LoginInteractiveAsync(IPlaywright pw, AppConfig cfg, SystemConfig sys)
    {
        var dir = ProfileDir(cfg, sys.Name);
        Directory.CreateDirectory(dir);

        await using var ctx = await pw.Chromium.LaunchPersistentContextAsync(dir,
            new BrowserTypeLaunchPersistentContextOptions { Headless = false });

        var page = ctx.Pages.FirstOrDefault() ?? await ctx.NewPageAsync();
        await page.GotoAsync(sys.LoginUrl);

        Console.WriteLine($"[{sys.Name}] Hãy đăng nhập và xác thực MFA trong cửa sổ trình duyệt.");
        Console.WriteLine("Khi đã vào được trang làm việc, nhấn Enter tại đây để lưu phiên...");
        Console.ReadLine();

        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        Console.WriteLine(IsLoggedIn(page, sys)
            ? $"[{sys.Name}] Đã lưu phiên vào {dir}"
            : $"[{sys.Name}] Vẫn ở trang đăng nhập. Hãy chạy lại lệnh login.");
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
    public static async Task BlockWritesAsync(IBrowserContext ctx, string host)
    {
        await ctx.RouteAsync("**/*", async route =>
        {
            var req = route.Request;
            var isSystemHost = new Uri(req.Url).Host.Equals(host, StringComparison.OrdinalIgnoreCase);

            if (isSystemHost && !req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                await route.AbortAsync();
                return;
            }
            await route.ContinueAsync();
        });
    }
}

using System.Text.Json;
using Microsoft.Playwright;
using VtdpLookup.Browser;

namespace VtdpLookup.Adapters;

/// Adapter chỉ đọc cho một hệ thống web. Dùng chung cho oneBSS, RIMS, QLTS;
/// khác biệt nằm ở cấu hình (URL, selector, tên cột).
public sealed class WebSystemAdapter
{
    private readonly AppConfig _cfg;
    private readonly SystemConfig _sys;

    public WebSystemAdapter(AppConfig cfg, SystemConfig sys)
    {
        _cfg = cfg;
        _sys = sys;
    }

    /// Trả về null nếu hệ thống này không có dòng khớp S/N.
    public async Task<ItemStatus?> LookupBySnAsync(IPlaywright pw, string sn)
    {
        var dir = SessionManager.ProfileDir(_cfg, _sys.Name);
        var host = new Uri(_sys.SearchUrl).Host;

        await using var ctx = await pw.Chromium.LaunchPersistentContextAsync(dir,
            new BrowserTypeLaunchPersistentContextOptions { Headless = false });

        await SessionManager.BlockWritesAsync(ctx, host);

        var page = ctx.Pages.FirstOrDefault() ?? await ctx.NewPageAsync();
        await page.GotoAsync(_sys.SearchUrl);
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        if (!SessionManager.IsLoggedIn(page, _sys))
            throw new InvalidOperationException(
                $"[{_sys.Name}] Phiên đã hết hạn. Chạy: login {_sys.Name} để đăng nhập lại.");

        // Điền S/N vào ô nhập rồi bấm nút tìm kiếm (trang dùng hash route, không có {sn} trong URL).
        var input = page.Locator(_sys.SearchInput);
        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await input.FillAsync(sn);
        await page.Locator(_sys.SearchButton).First.ClickAsync();
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        await Task.Delay(2000); // lưới Syncfusion render sau khi có dữ liệu

        // Kết quả có thể nhiều trang: bản ghi cần lấy là dòng cuối cùng, nên nhảy tới trang cuối trước.
        var lastBtn = page.Locator(_sys.LastPageButton);
        if (await lastBtn.CountAsync() > 0)
        {
            await lastBtn.First.ClickAsync();
            await Task.Delay(1500);
        }

        var record = await ReadLastRecordAsync(page);
        if (record is null)
            return null;

        var asOf = DateTimeOffset.Now;
        var logDir = Environment.ExpandEnvironmentVariables(_cfg.LogDir);
        Directory.CreateDirectory(logDir);
        var shot = Path.Combine(logDir, $"{_sys.Name}_{sn}_{asOf:yyyyMMdd_HHmmss}.png");
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = shot, FullPage = true });

        var raw = string.Join(" | ", record.Select(kv => $"{kv.Key}: {kv.Value}"));
        return new ItemStatus(_sys.Name, sn, raw, asOf, shot);
    }

    /// Đọc bản ghi cuối cùng của lưới đang hiển thị có đủ các cột trong ResultColumns.
    /// Dùng API của lưới Syncfusion (ej2) để lấy đúng giá trị theo tên cột, không phụ thuộc thứ tự ô trong DOM.
    private async Task<Dictionary<string, string?>?> ReadLastRecordAsync(IPage page)
    {
        const string script = @"(args) => {
            const grids = [...document.querySelectorAll('.e-grid')].filter(g =>
                g.ej2_instances && g.ej2_instances[0] && g.ej2_instances[0].columns);
            const grid = grids.find(g => {
                const headers = g.ej2_instances[0].columns.map(c => c.headerText);
                return args.columns.every(h => headers.includes(h));
            });
            if (!grid) return null;
            const inst = grid.ej2_instances[0];
            const recs = inst.getCurrentViewRecords();
            if (!recs || recs.length === 0) return null;
            const last = recs[recs.length - 1];
            const out = {};
            for (const h of args.columns) {
                const field = inst.columns.find(c => c.headerText === h).field;
                out[h] = last[field] == null ? null : String(last[field]);
            }
            return JSON.stringify(out);
        }";

        // Trả về chuỗi JSON rồi tự parse để không phụ thuộc cách Playwright chuyển đổi object JS.
        var raw = await page.EvaluateAsync<string?>(script, new { columns = _sys.ResultColumns });
        if (string.IsNullOrEmpty(raw) || raw == "null")
            return null;

        using var doc = JsonDocument.Parse(raw);
        return _sys.ResultColumns.ToDictionary(
            col => col,
            col => doc.RootElement.TryGetProperty(col, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null);
    }
}

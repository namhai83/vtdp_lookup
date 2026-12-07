using System.Text.Json;
using Microsoft.Playwright;
using VtdpLookup.Browser;

namespace VtdpLookup.Adapters;

/// Adapter chỉ đọc cho một nguồn tra cứu web. Dùng chung cho oneBSS, RIMS;
/// khác biệt nằm ở cấu hình (URL, selector, cách đọc bảng, tên cột).
public sealed class WebSystemAdapter
{
    private readonly AppConfig _cfg;
    private readonly SystemConfig _sys;

    private static readonly TimeSpan LoginWaitTimeout = TimeSpan.FromMinutes(5);

    public WebSystemAdapter(AppConfig cfg, SystemConfig sys)
    {
        _cfg = cfg;
        _sys = sys;
    }

    /// Trả về null nếu nguồn này không có dòng khớp S/N.
    public async Task<ItemStatus?> LookupBySnAsync(IPlaywright pw, string sn)
    {
        var dir = SessionManager.ProfileDir(_cfg, _sys.ProfileName);
        var host = new Uri(_sys.SearchUrl).Host;

        await using var ctx = await pw.Chromium.LaunchPersistentContextAsync(dir,
            new BrowserTypeLaunchPersistentContextOptions { Headless = false });

        await SessionManager.RestoreCookiesAsync(ctx, SessionManager.CookieFilePath(_cfg, _sys.ProfileName));
        await SessionManager.BlockWritesAsync(ctx, host, _sys.AllowedPostPaths);

        var page = ctx.Pages.FirstOrDefault() ?? await ctx.NewPageAsync();
        await page.GotoAsync(_sys.SearchUrl);
        await page.WaitForLoadStateAsync(LoadState.Load);

        // Phiên hết hạn: giữ cửa sổ mở và chờ người dùng đăng nhập, sau đó mở lại trang tìm kiếm.
        if (!SessionManager.IsLoggedIn(page, _sys))
        {
            if (!await WaitForLoginAsync(page, _sys, LoginWaitTimeout))
                throw new InvalidOperationException(
                    $"[{_sys.Name}] Chưa đăng nhập trong {LoginWaitTimeout.TotalMinutes:0} phút. Chạy lại lệnh lookup, hoặc: login {_sys.GroupName}.");

            await page.WaitForLoadStateAsync(LoadState.Load);
            await page.GotoAsync(_sys.SearchUrl);
            await page.WaitForLoadStateAsync(LoadState.Load);
        }

        // Điền S/N vào ô nhập rồi bấm nút tìm kiếm.
        var input = page.Locator(_sys.SearchInput).First;
        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await input.FillAsync(sn);
        await page.Locator(_sys.SearchButton).First.ClickAsync();
        await page.WaitForLoadStateAsync(LoadState.Load);
        await Task.Delay(_sys.Reader is "html" or "odoo" ? 4000 : 2000); // bảng/lưới render sau khi có dữ liệu

        // Kết quả có thể nhiều trang: bản ghi cần lấy là dòng cuối cùng, nên nhảy tới trang cuối trước (nếu có).
        if (!string.IsNullOrEmpty(_sys.LastPageButton))
        {
            var lastBtn = page.Locator(_sys.LastPageButton);
            if (await lastBtn.CountAsync() > 0)
            {
                await lastBtn.First.ClickAsync();
                await Task.Delay(1500);
            }
        }
        else if (!string.IsNullOrEmpty(_sys.NextPageButton))
        {
            await GoToLastPageByNextAsync(page);
        }

        var record = await ReadLastRecordAsync(page);
        if (record is null)
            return null;

        // Một số nguồn cần mở chi tiết của dòng cuối để lấy thêm trường (ví dụ ngày đưa vào sử dụng).
        if (!string.IsNullOrEmpty(_sys.DetailLabel) && !string.IsNullOrEmpty(_sys.OpenRowCell))
        {
            var lastRowCell = page.Locator("table.o_list_table tbody tr.o_data_row")
                .Last.Locator($"td[name='{_sys.OpenRowCell}']");
            await lastRowCell.ClickAsync();
            await Task.Delay(4000);

            var detail = await ReadDetailFieldAsync(page, _sys.DetailLabel);
            record.Add(new KeyValuePair<string, string?>(_sys.DetailLabel, detail));
        }

        // Tách "Mã VT" thành Mã cấp 5 và Tên vật tư (chỉ áp dụng khi nguồn có cột "Mã VT").
        if (record.Any(kv => kv.Key == "Mã VT"))
        {
            var maVt = record.First(kv => kv.Key == "Mã VT").Value;
            var (maCap5, tenVatTu) = ParseMaVt(maVt);
            record.Add(new KeyValuePair<string, string?>("Mã cấp 5", maCap5));
            record.Add(new KeyValuePair<string, string?>("Tên vật tư", tenVatTu));
        }

        var asOf = DateTimeOffset.Now;
        var logDir = Environment.ExpandEnvironmentVariables(_cfg.LogDir);
        Directory.CreateDirectory(logDir);
        var shot = Path.Combine(logDir, $"{_sys.Name}_{sn}_{asOf:yyyyMMdd_HHmmss}.png");
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = shot, FullPage = true });

        var raw = string.Join(" | ", record.Select(kv => $"{kv.Key}: {kv.Value}"));
        return new ItemStatus(_sys.Name, sn, raw, asOf, shot);
    }

    private async Task<List<KeyValuePair<string, string?>>?> ReadLastRecordAsync(IPage page) => _sys.Reader switch
    {
        "html" => await ReadLastRowHtmlAsync(page),
        "odoo" => await ReadLastRowOdooAsync(page),
        _ => await ReadLastRecordEj2Async(page),
    };

    /// Đọc giá trị hiển thị của một trường trong form Odoo: ô bên phải của nhãn có đúng tên label.
    private static async Task<string?> ReadDetailFieldAsync(IPage page, string label)
    {
        const string script = @"(label) => {
            const visible = e => e.getBoundingClientRect().width > 0;
            const l = [...document.querySelectorAll('.o_form_view label')].find(e => visible(e) && e.innerText.trim() === label);
            if (!l) return null;
            // Form Odoo dạng bảng: nhãn nằm trong td, giá trị ở td kế bên. Dạng khác: .o_cell.
            const cell = l.closest('td') || l.closest('.o_cell');
            const next = cell ? cell.nextElementSibling : null;
            return next ? next.innerText.replace(/\s+/g, ' ').trim() : null;
        }";

        // Form Odoo mở chậm (khoảng 3–4 giây): thử lại mỗi giây, tối đa 15 giây.
        for (var i = 0; i < 15; i++)
        {
            var value = await page.EvaluateAsync<string?>(script, label);
            if (!string.IsNullOrEmpty(value))
                return value;
            await Task.Delay(1000);
        }
        return null;
    }

    /// Đọc dòng cuối của danh sách Odoo (table.o_list_table). Ghép tên cột (header) với ô theo vị trí.
    private async Task<List<KeyValuePair<string, string?>>?> ReadLastRowOdooAsync(IPage page)
    {
        const string script = @"() => {
            const t = [...document.querySelectorAll('table.o_list_table')].find(x => x.getBoundingClientRect().width > 0);
            if (!t) return null;
            const rows = [...t.querySelectorAll('tbody tr.o_data_row')];
            if (rows.length === 0) return null;
            const clean = s => (s || '').replace(/​/g, '').trim().replace(/\s+/g, ' ');
            const heads = [...t.querySelectorAll('thead th')];
            const cells = [...rows[rows.length - 1].querySelectorAll('td')];
            const out = [];
            heads.forEach((th, i) => {
                const label = clean(th.innerText);
                if (label) out.push([label, clean(cells[i] ? cells[i].innerText : '')]);
            });
            return JSON.stringify(out);
        }";

        var json = await page.EvaluateAsync<string?>(script);
        if (string.IsNullOrEmpty(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray()
            .Select(p => new KeyValuePair<string, string?>(p[0].GetString() ?? "", p[1].GetString()))
            .ToList();
    }

    /// Bấm nút trang sau cho tới khi nút bị vô hiệu hóa (đã ở trang cuối). Giới hạn số lần để tránh lặp vô hạn.
    private async Task GoToLastPageByNextAsync(IPage page)
    {
        // Hai dạng pager: "Trang x/y" (RIMS) và "a-b / tổng" (Odoo). Trả về [đã xem, tổng]; dừng khi đã xem hết.
        const string pagerScript = @"() => {
            const el = [...document.querySelectorAll('*')].find(e => e.children.length === 0 && e.getBoundingClientRect().width > 0 &&
                (/Trang\s*\d+\s*\/\s*\d+/.test(e.innerText || '') || /\d+\s*-\s*\d+\s*\/\s*\d+/.test(e.innerText || '')));
            if (!el) return null;
            let m = el.innerText.match(/(\d+)\s*-\s*(\d+)\s*\/\s*(\d+)/);
            if (m) return [parseInt(m[2]), parseInt(m[3])];
            m = el.innerText.match(/Trang\s*(\d+)\s*\/\s*(\d+)/);
            return m ? [parseInt(m[1]), parseInt(m[2])] : null;
        }";

        for (var i = 0; i < 200; i++)
        {
            var pages = await page.EvaluateAsync<int[]?>(pagerScript);
            if (pages is null || pages[1] == 0 || pages[0] >= pages[1])
                break;

            var next = page.Locator(_sys.NextPageButton!).First;
            if (await next.CountAsync() == 0)
                break;

            var disabled = await next.EvaluateAsync<bool>(
                "e => (e.closest('li') || e).classList.contains('disabled') || e.hasAttribute('disabled')");
            if (disabled)
                break;

            await next.ClickAsync();
            await Task.Delay(2500);
        }
    }

    /// Đọc dòng cuối của bảng HTML thường có cột tên ResultAnchor. Trả về toàn bộ cột theo thứ tự hiển thị.
    private async Task<List<KeyValuePair<string, string?>>?> ReadLastRowHtmlAsync(IPage page)
    {
        var anchor = _sys.ResultAnchor
            ?? throw new InvalidOperationException($"[{_sys.Name}] Thiếu ResultAnchor cho nguồn đọc bảng HTML.");

        const string script = @"(anchor) => {
            const tables = [...document.querySelectorAll('table')].filter(t => t.getBoundingClientRect().width > 0);
            const t = tables.find(tb => [...tb.querySelectorAll('thead th')].some(th => th.innerText.trim() === anchor));
            if (!t) return null;
            const heads = [...t.querySelectorAll('thead th')].map(th => th.innerText.trim().replace(/\s+/g, ' '));
            const rows = [...t.querySelectorAll('tbody tr')].filter(r => r.getBoundingClientRect().width > 0);
            if (rows.length === 0) return null;
            const cells = [...rows[rows.length - 1].querySelectorAll('td')].map(td => td.innerText.trim().replace(/\s+/g, ' '));
            if (cells.length === 1 && /Không có dữ liệu/.test(cells[0])) return null;
            return JSON.stringify(heads.map((h, i) => [h, cells[i] ?? '']));
        }";

        var json = await page.EvaluateAsync<string?>(script, anchor);
        if (string.IsNullOrEmpty(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray()
            .Select(p => new KeyValuePair<string, string?>(p[0].GetString() ?? "", p[1].GetString()))
            .ToList();
    }

    /// Đọc bản ghi cuối cùng của lưới Syncfusion (ej2) theo tên cột trong ResultColumns.
    /// Dùng API của lưới để lấy đúng giá trị theo tên cột, không phụ thuộc thứ tự ô trong DOM.
    private async Task<List<KeyValuePair<string, string?>>?> ReadLastRecordEj2Async(IPage page)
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
        return _sys.ResultColumns.Select(col => new KeyValuePair<string, string?>(
            col,
            doc.RootElement.TryGetProperty(col, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null)).ToList();
    }

    /// Chờ tới khi trang đang ở trạng thái đã đăng nhập. Trả về false nếu hết thời gian hoặc người dùng đóng cửa sổ.
    private static async Task<bool> WaitForLoginAsync(IPage page, SystemConfig sys, TimeSpan timeout)
    {
        Console.WriteLine($"[{sys.Name}] Phiên đã hết hạn. Hãy đăng nhập (kèm MFA) trong cửa sổ trình duyệt.");
        Console.WriteLine($"[{sys.Name}] Chương trình sẽ tự tiếp tục khi vào được trang làm việc (tối đa {timeout.TotalMinutes:0} phút).");

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (page.IsClosed)
                return false;

            await Task.Delay(2000);
            if (!page.IsClosed && SessionManager.IsLoggedIn(page, sys))
                return true;
        }
        return false;
    }

    /// Mã cấp 5 = phần trước dấu '-' đầu tiên.
    /// Tên vật tư = phần sau dấu '|' nếu có; nếu không có '|' thì là phần sau dấu '-' đầu tiên.
    public static (string? MaCap5, string? TenVatTu) ParseMaVt(string? maVt)
    {
        if (string.IsNullOrWhiteSpace(maVt))
            return (null, null);

        var s = maVt.Trim();
        var dash = s.IndexOf('-');
        var pipe = s.IndexOf('|');

        var codeEnd = dash >= 0 ? dash : s.Length;
        if (pipe >= 0 && pipe < codeEnd)
            codeEnd = pipe;
        var code = s[..codeEnd].Trim();

        string? name = pipe >= 0 ? s[(pipe + 1)..].Trim()
                     : dash >= 0 ? s[(dash + 1)..].Trim()
                     : null;

        return (code, name);
    }
}

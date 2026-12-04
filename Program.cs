using System.Text.RegularExpressions;
using Microsoft.Playwright;
using VtdpLookup;
using VtdpLookup.Adapters;
using VtdpLookup.Browser;
using VtdpLookup.Eval;
using VtdpLookup.Llm;

// Console Windows mặc định không dùng UTF-8, làm hỏng tiếng Việt trong thông báo.
Console.OutputEncoding = System.Text.Encoding.UTF8;

var cfg = Config.Load(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));

SystemConfig FindSystem(string name) =>
    cfg.Systems.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
    ?? throw new ArgumentException($"Không có hệ thống '{name}' trong appsettings.json.");

if (args.Length < 1)
{
    PrintUsage();
    return;
}

switch (args[0].ToLowerInvariant())
{
    case "login" when args.Length == 2:
    {
        using var pw = await Playwright.CreateAsync();
        await SessionManager.LoginInteractiveAsync(pw, cfg, FindSystem(args[1]));
        break;
    }

    case "lookup" when args.Length == 3:
    {
        var sn = args[2];
        if (!Regex.IsMatch(sn, @"^[A-Za-z0-9\-]{4,40}$"))
        {
            Console.WriteLine("S/N không hợp lệ.");
            return;
        }

        // Luồng tra cứu thật KHÔNG dùng LLM, nên không có dữ liệu nào đi lên cloud.
        using var pw = await Playwright.CreateAsync();
        var adapter = new WebSystemAdapter(cfg, FindSystem(args[1]));
        var result = await adapter.LookupBySnAsync(pw, sn);

        Console.WriteLine(result is null
            ? $"Không thấy {sn} trên {args[1]} lúc {DateTimeOffset.Now:HH:mm dd/MM/yyyy}."
            : $"{result.System} | {result.RawText.Trim()} | đọc lúc {result.AsOf:HH:mm dd/MM/yyyy} | ảnh: {result.ScreenshotPath}");
        break;
    }

    case "eval" when args.Length >= 2:
    {
        var dataset = args.Length >= 3 ? args[2] : Path.Combine(AppContext.BaseDirectory, "Eval", "eval_dataset.json");
        using var llm = LlmFactory.Create(cfg.Llm, args[1]);
        await EvalRunner.RunAsync(llm, dataset);
        break;
    }

    default:
        PrintUsage();
        break;
}

static void PrintUsage()
{
    Console.WriteLine("Cách dùng:");
    Console.WriteLine("  VtdpLookup login <hệ-thống>            Đăng nhập thủ công (MFA) và lưu phiên");
    Console.WriteLine("  VtdpLookup lookup <hệ-thống> <S/N>     Tra cứu chỉ đọc theo S/N");
    Console.WriteLine("  VtdpLookup eval <gemini|ollama> [file]  Đánh giá mô hình trên dữ liệu giả lập");
}

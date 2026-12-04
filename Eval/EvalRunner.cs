using System.Diagnostics;
using System.Text.Json;
using VtdpLookup.Llm;

namespace VtdpLookup.Eval;

/// Đo chất lượng phân tích câu hỏi của một mô hình: trích đúng S/N, đúng ý định,
/// không bịa S/N khi câu hỏi không có mã nào, và thời gian phản hồi.
public static class EvalRunner
{
    private const string PromptTemplate = """
        Bạn là bộ phân tích câu hỏi tra cứu vật tư.
        Trả về DUY NHẤT một đối tượng JSON theo mẫu:
        {"sn": "<mã S/N nguyên văn trong câu hỏi, hoặc null>", "intent": "locate|transfer_status|history|stock_summary"}
        Quy tắc: chỉ lấy mã có trong câu hỏi; không bịa; nếu không có mã thì sn = null.
        Câu hỏi: {QUESTION}
        """;

    public static async Task RunAsync(ILlmClient llm, string datasetPath)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(datasetPath));
        var root = doc.RootElement;

        if (!root.TryGetProperty("synthetic", out var flag) || !flag.GetBoolean())
            throw new InvalidOperationException("Bộ đánh giá phải có \"synthetic\": true. Không dùng dữ liệu thật.");

        int total = 0, correct = 0, hallucinated = 0;
        var times = new List<double>();

        foreach (var item in root.GetProperty("items").EnumerateArray())
        {
            total++;
            var question = item.GetProperty("question").GetString()!;
            var expectedSn = item.GetProperty("expected_sn").ValueKind == JsonValueKind.Null
                ? null
                : item.GetProperty("expected_sn").GetString();
            var expectedIntent = item.GetProperty("expected_intent").GetString();

            var sw = Stopwatch.StartNew();
            string raw;
            try
            {
                raw = await llm.CompleteAsync(PromptTemplate.Replace("{QUESTION}", question));
            }
            catch (Exception ex)
            {
                raw = "";
                Console.WriteLine($"  lỗi gọi mô hình: {ex.Message}");
            }
            sw.Stop();
            times.Add(sw.Elapsed.TotalSeconds);

            var (sn, intent) = Parse(raw);
            // So khớp S/N không phân biệt hoa thường; null phải khớp null.
            var snOk = string.Equals(sn, expectedSn, StringComparison.OrdinalIgnoreCase)
                       || (sn is null && expectedSn is null);
            var intentOk = intent == expectedIntent;
            var ok = snOk && intentOk;
            if (ok) correct++;

            // Bịa S/N: mô hình trả về mã không xuất hiện trong câu hỏi.
            if (sn is not null && !question.Contains(sn, StringComparison.OrdinalIgnoreCase))
                hallucinated++;

            Console.WriteLine(
                $"{(ok ? "ĐÚNG" : "SAI ")} | sn={sn ?? "null"} intent={intent ?? "null"} | {sw.Elapsed.TotalSeconds,5:F1}s | {question}");
        }

        Console.WriteLine();
        Console.WriteLine($"Mô hình: {llm.Name} | Dùng cloud: {llm.IsCloud}");
        Console.WriteLine($"Đúng: {correct}/{total} ({100.0 * correct / total:F0}%)");
        Console.WriteLine($"Bịa S/N: {hallucinated}");
        Console.WriteLine($"Thời gian trung bình: {times.Average():F1}s");
    }

    private static (string? Sn, string? Intent) Parse(string raw)
    {
        try
        {
            var start = raw.IndexOf('{');
            var end = raw.LastIndexOf('}');
            using var d = JsonDocument.Parse(raw[start..(end + 1)]);
            var sn = d.RootElement.TryGetProperty("sn", out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString()
                : null;
            var intent = d.RootElement.TryGetProperty("intent", out var i) ? i.GetString() : null;
            return (sn, intent);
        }
        catch
        {
            return (null, null); // Không parse được JSON: tính là sai.
        }
    }
}

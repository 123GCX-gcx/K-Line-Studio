using System.Globalization;
using System.IO;
using System.Text;
using KLineStudio.Models;

namespace KLineStudio.Services;

/// <summary>CSV 行情读写：兼容 UTF-8 / GBK、逗号 / 制表符 / 分号分隔，支持带表头或无表头。</summary>
public static class CsvService
{
    private static readonly string[] DateFormats =
    {
        "yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd", "yyyyMMdd", "yyyy-M-d", "yyyy/M/d",
        "MM/dd/yyyy", "M/d/yyyy", "yyyy-MM-dd HH:mm:ss", "yyyy/MM/dd HH:mm:ss"
    };

    public static string ReadFileText(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            var strictUtf8 = new UTF8Encoding(false, true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(936).GetString(bytes);
            }
            catch
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }
    }

    public static List<Kline> Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new FormatException("内容为空，未找到可用的 K 线数据。");
        }

        var rawLines = text.Replace("\uFEFF", string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lines = new List<(int No, string Text)>();
        for (int i = 0; i < rawLines.Length; i++)
        {
            string line = rawLines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            lines.Add((i + 1, line));
        }

        if (lines.Count == 0)
        {
            throw new FormatException("内容为空，未找到可用的 K 线数据。");
        }

        char delimiter = DetectDelimiter(lines[0].Text);
        var byDate = new Dictionary<DateTime, Kline>();
        bool firstContentLine = true;

        foreach (var (lineNo, lineText) in lines)
        {
            var cols = SplitLine(lineText, delimiter);
            if (cols.Count == 0 || cols.All(string.IsNullOrWhiteSpace)) continue;
            if (cols.Count < 5)
            {
                if (firstContentLine) { firstContentLine = false; continue; }
                throw new FormatException($"第 {lineNo} 行：列数不足，至少需要 日期, 开盘, 最高, 最低, 收盘（成交量可选）。");
            }

            string dateToken = cols[0].Trim();
            bool dateOk = TryParseDate(dateToken, out DateTime date);
            if (!dateOk)
            {
                if (firstContentLine)
                {
                    // 首行非日期视为表头
                    firstContentLine = false;
                    continue;
                }

                throw new FormatException($"第 {lineNo} 行：无法识别日期“{dateToken}”。");
            }

            firstContentLine = false;

            if (!TryParseNumber(cols[1], out double open) || !TryParseNumber(cols[2], out double high) ||
                !TryParseNumber(cols[3], out double low) || !TryParseNumber(cols[4], out double close))
            {
                throw new FormatException($"第 {lineNo} 行：开盘 / 最高 / 最低 / 收盘价中存在无效数字。");
            }

            double volume = 0;
            if (cols.Count >= 6 && !string.IsNullOrWhiteSpace(cols[5]))
            {
                if (!TryParseNumber(cols[5], out volume))
                {
                    throw new FormatException($"第 {lineNo} 行：成交量“{cols[5].Trim()}”不是有效数字。");
                }
            }

            if (double.IsNaN(open) || double.IsInfinity(open) || open <= 0 || high <= 0 || low <= 0 || close <= 0)
            {
                throw new FormatException($"第 {lineNo} 行：价格必须为正数。");
            }

            if (volume < 0 || double.IsNaN(volume) || double.IsInfinity(volume))
            {
                throw new FormatException($"第 {lineNo} 行：成交量不能为负数。");
            }

            double eps = 1e-6 * Math.Max(1.0, Math.Max(high, close));
            if (high + eps < Math.Max(open, close) || high + eps < low)
            {
                throw new FormatException($"第 {lineNo} 行：最高价 {high} 不能低于开盘价、收盘价或最低价。");
            }

            if (low - eps > Math.Min(open, close))
            {
                throw new FormatException($"第 {lineNo} 行：最低价 {low} 不能高于开盘价或收盘价。");
            }

            if (byDate.ContainsKey(date.Date))
            {
                throw new FormatException($"第 {lineNo} 行：日期 {date:yyyy-MM-dd} 重复出现。");
            }

            byDate[date.Date] = new Kline
            {
                Date = date.Date,
                Open = open,
                High = high,
                Low = low,
                Close = close,
                Volume = volume,
                Amount = 0
            };
        }

        if (byDate.Count == 0)
        {
            throw new FormatException("没有解析到有效的 K 线，请检查格式是否为：日期,开盘,最高,最低,收盘,成交量。");
        }

        if (byDate.Count > 20000)
        {
            throw new FormatException("数据量超过 20,000 根，建议先拆分后再导入。");
        }

        var bars = byDate.Values.OrderBy(b => b.Date).ToList();
        IndicatorService.ComputeChangePercents(bars);
        return bars;
    }

    public static string ToCsv(IEnumerable<Kline> bars)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Date,Open,High,Low,Close,Volume");
        foreach (var b in bars)
        {
            sb.Append(b.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
                .Append(b.Open.ToString("0.####", CultureInfo.InvariantCulture)).Append(',')
                .Append(b.High.ToString("0.####", CultureInfo.InvariantCulture)).Append(',')
                .Append(b.Low.ToString("0.####", CultureInfo.InvariantCulture)).Append(',')
                .Append(b.Close.ToString("0.####", CultureInfo.InvariantCulture)).Append(',')
                .Append(b.Volume.ToString("0.##", CultureInfo.InvariantCulture)).AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteFile(string path, IEnumerable<Kline> bars)
    {
        File.WriteAllText(path, ToCsv(bars), new UTF8Encoding(true));
    }

    private static char DetectDelimiter(string line)
    {
        int comma = CountOutsideQuotes(line, ',');
        int tab = CountOutsideQuotes(line, '\t');
        int semi = CountOutsideQuotes(line, ';');
        if (tab >= comma && tab >= semi && tab > 0) return '\t';
        if (semi > comma) return ';';
        return ',';
    }

    private static int CountOutsideQuotes(string s, char target)
    {
        bool inQuotes = false;
        int count = 0;
        foreach (char c in s)
        {
            if (c == '"') inQuotes = !inQuotes;
            else if (c == target && !inQuotes) count++;
        }

        return count;
    }

    private static List<string> SplitLine(string line, char delimiter)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == delimiter && !inQuotes)
            {
                result.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        result.Add(sb.ToString());
        return result;
    }

    private static bool TryParseDate(string token, out DateTime date)
    {
        token = token.Trim();
        if (DateTime.TryParseExact(token, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date))
        {
            return date.Year is >= 1980 and <= 2100;
        }

        if (DateTime.TryParse(token, CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.AllowWhiteSpaces, out date) ||
            DateTime.TryParse(token, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date))
        {
            return date.Year is >= 1980 and <= 2100;
        }

        date = default;
        return false;
    }

    private static bool TryParseNumber(string token, out double value)
    {
        token = token.Trim().Replace("，", string.Empty).Replace(" ", string.Empty);
        return double.TryParse(token, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
    }
}

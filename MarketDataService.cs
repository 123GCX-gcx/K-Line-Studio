using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using KLineStudio.Models;

namespace KLineStudio.Services;

public sealed class MarketDataException : Exception
{
    public MarketDataException(string message) : base(message) { }
}

/// <summary>
/// 腾讯行情日 K 数据源（A 股 / 港股 / 美股 / 指数）。
/// 对每个请求先走系统代理，失败后再尝试直连；返回前统一计算涨跌幅，周 / 月线由本地聚合。
/// </summary>
public static class MarketDataService
{
    private sealed record Candidate(string ApiSymbol, string DisplayCode);

    private sealed record TencentResult(MarketDataset Dataset);

    private static readonly HttpClient HttpAuto = CreateClient(bypassProxy: false);
    private static readonly HttpClient HttpDirect = CreateClient(bypassProxy: true);

    private static HttpClient CreateClient(bool bypassProxy)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseProxy = !bypassProxy
        };
        if (bypassProxy) handler.Proxy = null;

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(16) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://gu.qq.com/");
        return client;
    }

    public static string AdjustLabel(int adjust) => adjust switch
    {
        2 => "后复权",
        0 => "不复权",
        _ => "前复权"
    };

    public static async Task<MarketDataset> FetchAsync(string input, int adjust = 1, int limit = 420,
        CancellationToken ct = default)
    {
        string raw = (input ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            throw new MarketDataException("请输入证券代码，例如 600519、00700、AAPL 或 sh000001。");
        }

        var candidates = BuildCandidates(raw);
        if (candidates.Count == 0)
        {
            throw new MarketDataException("无法识别该代码，请输入 6 位 A 股代码、5 位港股代码、美股代码，或 sh/sz 前缀的指数代码。");
        }

        limit = Math.Clamp(limit, 60, 640);
        try
        {
            foreach (var candidate in candidates)
            {
                var result = await TryFetchTencentAsync(candidate, adjust, limit, ct).ConfigureAwait(false);
                if (result is null) continue;

                var ds = result.Dataset;
                ds.Code = candidate.DisplayCode;
                ds.Source = "腾讯行情 · " + ds.Source;
                return ds;
            }

            throw new MarketDataException("未查询到该代码的行情数据，请检查代码是否正确（例如 600519、00700、AAPL、sh000001）。");
        }
        catch (MarketDataException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new MarketDataException("行情请求已取消。");
        }
        catch (OperationCanceledException)
        {
            throw new MarketDataException("行情请求超时，请检查网络连接后重试。");
        }
        catch (HttpRequestException)
        {
            throw new MarketDataException("无法连接行情服务器，请检查网络连接后重试；离线状态下可使用内置示例或导入 CSV。");
        }
        catch (JsonException)
        {
            throw new MarketDataException("行情服务器返回了无法解析的数据，请稍后重试。");
        }
    }

    // ------------------------------------------------------------------
    // 证券代码解析
    // ------------------------------------------------------------------

    private static List<Candidate> BuildCandidates(string raw)
    {
        var list = new List<Candidate>();
        string s = raw.Trim();

        // 兼容旧格式 secid，如 1.600519 / 0.300750 / 116.00700 / 105.AAPL
        if (Regex.IsMatch(s, @"^\d+\.[A-Za-z0-9]+$"))
        {
            var parts = s.Split('.', 2);
            string code = parts[1];
            switch (parts[0])
            {
                case "1" when Regex.IsMatch(code, @"^\d{6}$"):
                    list.Add(new Candidate("sh" + code, code));
                    return list;
                case "0" when Regex.IsMatch(code, @"^\d{6}$"):
                    list.Add(new Candidate("sz" + code, code));
                    return list;
                case "116" when Regex.IsMatch(code, @"^\d{1,5}$"):
                    string hkCode = code.PadLeft(5, '0');
                    list.Add(new Candidate("hk" + hkCode, hkCode));
                    return list;
                case "105":
                case "106":
                case "107":
                    return BuildUsCandidates(code);
                default:
                    return list;
            }
        }

        string lower = s.ToLowerInvariant();

        if (Regex.IsMatch(lower, @"^(sh|sz|bj)\d{6}$"))
        {
            list.Add(new Candidate(lower, lower.ToUpperInvariant()));
            return list;
        }

        if (Regex.IsMatch(lower, @"^hk\d{1,5}$"))
        {
            string digits = lower[2..].PadLeft(5, '0');
            list.Add(new Candidate("hk" + digits, digits));
            return list;
        }

        if (Regex.IsMatch(lower, @"^us[a-z][a-z.\-]{0,9}$"))
        {
            return BuildUsCandidates(s[2..].ToUpperInvariant());
        }

        if (Regex.IsMatch(s, @"^\d{6}$"))
        {
            // 沪市：6 开头股票、5 开头基金、9 开头 B 股；其余归深市
            string market = s[0] is '6' or '5' or '9' ? "sh" : "sz";
            list.Add(new Candidate(market + s, s));
            return list;
        }

        if (Regex.IsMatch(s, @"^\d{4,5}$"))
        {
            string code = s.PadLeft(5, '0');
            list.Add(new Candidate("hk" + code, code));
            return list;
        }

        if (Regex.IsMatch(s, @"^[A-Za-z][A-Za-z.\-]{0,9}$"))
        {
            return BuildUsCandidates(s.ToUpperInvariant());
        }

        return list;
    }

    private static List<Candidate> BuildUsCandidates(string symbol)
    {
        var list = new List<Candidate>();
        string upper = symbol.ToUpperInvariant();
        // 用户已带交易所后缀
        if (Regex.IsMatch(upper, @"\.(OQ|N|A)$"))
        {
            list.Add(new Candidate("us" + upper, upper[..upper.LastIndexOf('.')]));
            return list;
        }

        // 腾讯美股日 K 使用交易所后缀：.OQ = 纳斯达克，.N = 纽交所，.A = 美交所
        list.Add(new Candidate("us" + upper + ".OQ", upper));
        list.Add(new Candidate("us" + upper + ".N", upper));
        list.Add(new Candidate("us" + upper + ".A", upper));
        return list;
    }

    // ------------------------------------------------------------------
    // 腾讯行情拉取与解析
    // ------------------------------------------------------------------

    private static async Task<TencentResult?> TryFetchTencentAsync(Candidate candidate, int adjust, int limit,
        CancellationToken ct)
    {
        string fq = adjust == 2 ? "hfq" : adjust == 1 ? "qfq" : string.Empty;
        string param = $"{candidate.ApiSymbol},day,,,{limit},{fq}";
        string url = "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=" +
                     Uri.EscapeDataString(param).Replace("%2C", ",");

        string? json = await GetStringWithFallbackAsync(url, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number && codeEl.GetInt32() != 0)
        {
            return null;
        }

        if (!root.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Object) return null;
        if (!dataEl.TryGetProperty(candidate.ApiSymbol, out var symEl) || symEl.ValueKind != JsonValueKind.Object) return null;

        // 优先取与复权方式匹配的数组，接口不支持复权时退回 day
        JsonElement rowsEl = default;
        string usedKey = string.Empty;
        string[] keys = adjust == 2 ? new[] { "hfqday", "day" }
            : adjust == 1 ? new[] { "qfqday", "day" }
            : new[] { "day" };
        foreach (string key in keys)
        {
            if (symEl.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
            {
                rowsEl = arr;
                usedKey = key;
                break;
            }
        }

        if (usedKey.Length == 0) return null;

        string name = string.Empty;
        if (symEl.TryGetProperty("qt", out var qtEl) && qtEl.ValueKind == JsonValueKind.Object &&
            qtEl.TryGetProperty(candidate.ApiSymbol, out var qtSymbol) && qtSymbol.ValueKind == JsonValueKind.Array &&
            qtSymbol.GetArrayLength() > 1 && qtSymbol[1].ValueKind == JsonValueKind.String)
        {
            name = qtSymbol[1].GetString() ?? string.Empty;
        }

        var barsByDate = new Dictionary<DateTime, Kline>();
        foreach (var row in rowsEl.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6) continue;
            if (row[0].ValueKind != JsonValueKind.String) continue;
            string dateStr = row[0].GetString() ?? string.Empty;
            if (!DateTime.TryParseExact(dateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                continue;
            }

            // 腾讯数组顺序：日期, 开盘, 收盘, 最高, 最低, 成交量
            if (!TryNumber(row[1], out double open) || !TryNumber(row[2], out double close) ||
                !TryNumber(row[3], out double high) || !TryNumber(row[4], out double low))
            {
                continue;
            }

            double volume = TryNumber(row[5], out double v) ? v : 0;
            if (open <= 0 || high <= 0 || low <= 0 || close <= 0) continue;

            barsByDate[date.Date] = new Kline
            {
                Date = date.Date,
                Open = open,
                High = Math.Max(high, Math.Max(open, close)),
                Low = Math.Min(low, Math.Min(open, close)),
                Close = close,
                Volume = Math.Max(0, volume),
                Amount = 0
            };
        }

        if (barsByDate.Count == 0) return null;

        var bars = barsByDate.Values.OrderBy(b => b.Date).ToList();
        if (bars.Count > limit) bars = bars.Skip(bars.Count - limit).ToList();
        IndicatorService.ComputeChangePercents(bars);

        string adjustText = usedKey switch
        {
            "qfqday" => "前复权",
            "hfqday" => "后复权",
            _ => "不复权"
        };

        return new TencentResult(new MarketDataset
        {
            Name = string.IsNullOrWhiteSpace(name) ? candidate.DisplayCode : name,
            Code = candidate.DisplayCode,
            Source = adjustText,
            Klines = bars
        });
    }

    private static async Task<string?> GetStringWithFallbackAsync(string url, CancellationToken ct)
    {
        Exception? firstError = null;
        foreach (var client in new[] { HttpAuto, HttpDirect })
        {
            try
            {
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    firstError ??= new HttpRequestException($"HTTP {(int)response.StatusCode}");
                    continue;
                }

                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                // 代理不通或超时：换直连再试一次
                firstError ??= ex;
            }
        }

        if (firstError is not null) throw firstError;
        return null;
    }

    private static bool TryNumber(JsonElement element, out double value)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out value))
        {
            return double.IsFinite(value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            string s = element.GetString() ?? string.Empty;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        }

        value = 0;
        return false;
    }
}

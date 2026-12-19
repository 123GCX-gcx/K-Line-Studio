using KLineStudio.Models;

namespace KLineStudio.Services;

public enum TrendShape
{
    Uptrend,
    Downtrend,
    Sideways,
    VShape,
    InvertedV,
    Random
}

public sealed class GenerateOptions
{
    public string Name { get; set; } = "我的模拟指数";
    public string Code { get; set; } = "SIM-NEW";
    public int Days { get; set; } = 220;
    public double StartPrice { get; set; } = 50.0;
    public double Volatility { get; set; } = 0.018;
    public int Seed { get; set; } = 20261218;
    public TrendShape Trend { get; set; } = TrendShape.Uptrend;
    public double BaseVolume { get; set; } = 180000;
}

/// <summary>离线可用的示例与模拟行情生成器（几何布朗运动 + 形态化漂移）。</summary>
public static class SampleDataService
{
    public static List<DatasetEntry> CreateCatalog()
    {
        return new List<DatasetEntry>
        {
            new()
            {
                Name = "星辰科技", Code = "SIM-01", Badge = "示例",
                Source = "示例数据 · 离线可用", Kind = "demo",
                Factory = () => Generate(new GenerateOptions
                {
                    Name = "星辰科技", Code = "SIM-01", Days = 240, StartPrice = 62.80,
                    Volatility = 0.0205, Seed = 20260118, Trend = TrendShape.Uptrend, BaseVolume = 165000
                }).Klines
            },
            new()
            {
                Name = "云岭酒业", Code = "SIM-02", Badge = "示例",
                Source = "示例数据 · 离线可用", Kind = "demo",
                Factory = () => Generate(new GenerateOptions
                {
                    Name = "云岭酒业", Code = "SIM-02", Days = 300, StartPrice = 168.00,
                    Volatility = 0.0145, Seed = 20260226, Trend = TrendShape.InvertedV, BaseVolume = 52000
                }).Klines
            },
            new()
            {
                Name = "远航新能源", Code = "SIM-03", Badge = "示例",
                Source = "示例数据 · 离线可用", Kind = "demo",
                Factory = () => Generate(new GenerateOptions
                {
                    Name = "远航新能源", Code = "SIM-03", Days = 220, StartPrice = 46.20,
                    Volatility = 0.0270, Seed = 20260309, Trend = TrendShape.VShape, BaseVolume = 320000
                }).Klines
            },
            new()
            {
                Name = "稳健蓝筹", Code = "SIM-04", Badge = "示例",
                Source = "示例数据 · 离线可用", Kind = "demo",
                Factory = () => Generate(new GenerateOptions
                {
                    Name = "稳健蓝筹", Code = "SIM-04", Days = 260, StartPrice = 96.50,
                    Volatility = 0.0115, Seed = 20260416, Trend = TrendShape.Sideways, BaseVolume = 210000
                }).Klines
            }
        };
    }

    public static MarketDataset Generate(GenerateOptions options)
    {
        var bars = GenerateBars(options);
        IndicatorService.ComputeChangePercents(bars);
        return new MarketDataset
        {
            Name = string.IsNullOrWhiteSpace(options.Name) ? "模拟标的" : options.Name.Trim(),
            Code = string.IsNullOrWhiteSpace(options.Code) ? "SIM-NEW" : options.Code,
            Source = $"模拟生成 · 随机种子 {options.Seed}",
            Klines = bars
        };
    }

    public static List<Kline> GenerateBars(GenerateOptions opt)
    {
        int days = Math.Clamp(opt.Days, 20, 2000);
        double vol = Math.Clamp(opt.Volatility, 0.002, 0.12);
        double start = Math.Max(0.5, opt.StartPrice);
        double baseVol = Math.Max(1000, opt.BaseVolume);
        var rng = new Random(opt.Seed);

        var dates = BuildTradingDates(days, LastBusinessDay(DateTime.Today));
        var bars = new List<Kline>(days);
        double prevClose = start;

        for (int i = 0; i < days; i++)
        {
            double t = days > 1 ? i / (double)(days - 1) : 0;
            double drift = DriftFor(opt.Trend, t, i, prevClose, start);

            // 开盘跳空 + 日内随机波动，收益率为正表示收涨
            double gap = Gaussian(rng) * vol * 0.26 + drift * 0.20;
            double open = prevClose * (1 + gap);
            double dailyRet = drift + Gaussian(rng) * vol + 0.0008 * Math.Sin(i * 0.37 + 0.9);
            double close = prevClose * (1 + dailyRet);
            if (close < start * 0.06) close = start * 0.06;

            double bodyHigh = Math.Max(open, close);
            double bodyLow = Math.Min(open, close);
            double upper = Math.Abs(Gaussian(rng)) * vol * 0.42 + 0.0012;
            double lower = Math.Abs(Gaussian(rng)) * vol * 0.42 + 0.0012;
            double high = bodyHigh * (1 + upper);
            double low = bodyLow * (1 - lower);

            double openR = RoundPrice(open), closeR = RoundPrice(close);
            double highR = Math.Max(RoundPrice(high), Math.Max(openR, closeR));
            double lowR = Math.Min(RoundPrice(low), Math.Min(openR, closeR));
            lowR = Math.Max(0.01, lowR);

            double activity = 0.82 + 0.30 * Math.Sin(i * 0.153 + 0.7) + 0.25 * rng.NextDouble()
                              + Math.Abs(dailyRet) * 16.0 + 0.30 * t;
            if (opt.Trend == TrendShape.VShape)
            {
                double d = (t - 0.45) / 0.055;
                activity += 0.75 * Math.Exp(-d * d);
            }
            double volume = Math.Round(baseVol * Math.Clamp(activity, 0.35, 2.8));

            bars.Add(new Kline
            {
                Date = dates[i],
                Open = openR,
                High = highR,
                Low = lowR,
                Close = closeR,
                Volume = volume,
                Amount = volume * 100 * (openR + highR + lowR + closeR) / 4.0
            });
            prevClose = closeR;
        }

        return bars;
    }

    private static double DriftFor(TrendShape shape, double t, int i, double prevClose, double start)
    {
        double wave = 0.0009 * Math.Sin(i * 0.128 + 0.4);
        switch (shape)
        {
            case TrendShape.Uptrend:
                return 0.0003 + Piecewise(t,
                    0.00, 0.0001, 0.14, 0.0021, 0.32, 0.0004, 0.48, -0.0020,
                    0.62, 0.0015, 0.82, 0.0022, 1.00, 0.0010) + wave;
            case TrendShape.Downtrend:
                return -0.0003 + Piecewise(t,
                    0.00, 0.0002, 0.17, -0.0017, 0.35, 0.0010, 0.50, 0.0016,
                    0.66, -0.0016, 0.84, -0.0019, 1.00, -0.0008) + wave * 0.8;
            case TrendShape.Sideways:
                return 0.00015 - 0.055 * (prevClose / start - 1.0) + wave * 0.9;
            case TrendShape.VShape:
                return Piecewise(t,
                    0.00, 0.0000, 0.10, -0.0022, 0.32, -0.0015, 0.44, -0.0028,
                    0.56, 0.0028, 0.74, 0.0028, 0.90, 0.0012, 1.00, 0.0016) + wave;
            case TrendShape.InvertedV:
                return Piecewise(t,
                    0.00, 0.0003, 0.15, 0.0024, 0.34, 0.0018, 0.45, 0.0029,
                    0.57, -0.0024, 0.75, -0.0021, 0.90, -0.0007, 1.00, -0.0010) + wave * 0.8;
            default:
                return 0.0003 + wave;
        }
    }

    private static double Piecewise(double t, params double[] pairs)
    {
        // pairs: t0, v0, t1, v1, ...
        for (int k = 0; k + 3 < pairs.Length; k += 2)
        {
            double t0 = pairs[k], v0 = pairs[k + 1], t1 = pairs[k + 2], v1 = pairs[k + 3];
            if (t <= t1)
            {
                double u = Math.Clamp((t - t0) / Math.Max(1e-9, t1 - t0), 0, 1);
                // Smoothstep 让阶段切换更自然
                u = u * u * (3 - 2 * u);
                return v0 + (v1 - v0) * u;
            }
        }

        return pairs.Length >= 2 ? pairs[^1] : 0;
    }

    private static double Gaussian(Random rng)
    {
        double u1 = 1.0 - rng.NextDouble();
        double u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private static double RoundPrice(double p) => Math.Round(p, 2, MidpointRounding.AwayFromZero);

    private static DateTime LastBusinessDay(DateTime date)
    {
        while (date.DayOfWeek == DayOfWeek.Saturday || date.DayOfWeek == DayOfWeek.Sunday)
        {
            date = date.AddDays(-1);
        }

        return date.Date;
    }

    private static List<DateTime> BuildTradingDates(int count, DateTime end)
    {
        var list = new List<DateTime>(count);
        var d = end;
        while (list.Count < count)
        {
            if (d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday)
            {
                list.Add(d);
            }

            d = d.AddDays(-1);
        }

        list.Reverse();
        return list;
    }
}

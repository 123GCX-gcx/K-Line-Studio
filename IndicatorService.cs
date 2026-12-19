using KLineStudio.Models;

namespace KLineStudio.Services;

public sealed record MacdSeries(double[] Dif, double[] Dea, double[] Hist);

public static class IndicatorService
{
    /// <summary>根据前收盘价重算每根 K 线的涨跌幅；首根以开盘价为基准。</summary>
    public static void ComputeChangePercents(IList<Kline> bars)
    {
        for (int i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            double reference = i > 0 ? bars[i - 1].Close : bar.Open;
            bar.ChangePercent = reference > 1e-12 ? (bar.Close - reference) / reference * 100.0 : 0.0;
        }
    }

    /// <summary>简单移动平均（收盘价）。不足周期的位置为 NaN。</summary>
    public static double[] ComputeMA(IReadOnlyList<Kline> data, int period)
    {
        var result = new double[data.Count];
        Array.Fill(result, double.NaN);
        if (period < 1 || data.Count == 0)
        {
            return result;
        }

        double sum = 0;
        for (int i = 0; i < data.Count; i++)
        {
            sum += data[i].Close;
            if (i >= period)
            {
                sum -= data[i - period].Close;
            }

            if (i >= period - 1)
            {
                result[i] = sum / period;
            }
        }

        return result;
    }

    /// <summary>
    /// MACD 指标（国内常用口径）：DIF = EMA(快线) − EMA(慢线)，DEA = EMA(DIF, 信号线)，柱值 = 2 × (DIF − DEA)。
    /// </summary>
    public static MacdSeries ComputeMacd(IReadOnlyList<Kline> data, int fast, int slow, int signal)
    {
        int n = data.Count;
        var dif = new double[n];
        var dea = new double[n];
        var hist = new double[n];
        if (n == 0) return new MacdSeries(dif, dea, hist);

        fast = Math.Clamp(fast, 2, 200);
        slow = Math.Clamp(slow, 3, 300);
        signal = Math.Clamp(signal, 1, 100);
        if (slow <= fast) slow = fast + 1;

        double alphaFast = 2.0 / (fast + 1);
        double alphaSlow = 2.0 / (slow + 1);
        double alphaSignal = 2.0 / (signal + 1);

        double emaFast = data[0].Close;
        double emaSlow = data[0].Close;
        double deaPrev = 0.0;
        for (int i = 0; i < n; i++)
        {
            double close = data[i].Close;
            if (i > 0)
            {
                emaFast += alphaFast * (close - emaFast);
                emaSlow += alphaSlow * (close - emaSlow);
            }

            double difValue = emaFast - emaSlow;
            deaPrev = i == 0 ? difValue : deaPrev + alphaSignal * (difValue - deaPrev);
            dif[i] = difValue;
            dea[i] = deaPrev;
            hist[i] = 2.0 * (difValue - deaPrev);
        }

        return new MacdSeries(dif, dea, hist);
    }

    /// <summary>将日线聚合为周线或月线；日期取该周期最后一个交易日。</summary>
    public static List<Kline> Aggregate(IReadOnlyList<Kline> daily, TimeFrame frame)
    {
        if (frame == TimeFrame.Daily || daily.Count == 0)
        {
            var copy = daily.Select(b => b.Clone()).ToList();
            ComputeChangePercents(copy);
            return copy;
        }

        var ordered = daily.OrderBy(b => b.Date).ToList();
        var result = new List<Kline>();

        if (frame == TimeFrame.Weekly)
        {
            DateTime currentKey = DateTime.MinValue;
            Kline? agg = null;
            foreach (var bar in ordered)
            {
                int offset = ((int)bar.Date.DayOfWeek + 6) % 7; // Monday = 0
                var key = bar.Date.Date.AddDays(-offset);
                if (agg is null || key != currentKey)
                {
                    if (agg is not null) result.Add(agg);
                    currentKey = key;
                    agg = new Kline
                    {
                        Date = bar.Date,
                        Open = bar.Open,
                        High = bar.High,
                        Low = bar.Low,
                        Close = bar.Close,
                        Volume = bar.Volume,
                        Amount = bar.Amount
                    };
                }
                else
                {
                    agg.Date = bar.Date;
                    agg.High = Math.Max(agg.High, bar.High);
                    agg.Low = Math.Min(agg.Low, bar.Low);
                    agg.Close = bar.Close;
                    agg.Volume += bar.Volume;
                    agg.Amount += bar.Amount;
                }
            }

            if (agg is not null) result.Add(agg);
        }
        else
        {
            int currentKey = -1;
            Kline? agg = null;
            foreach (var bar in ordered)
            {
                int key = bar.Date.Year * 100 + bar.Date.Month;
                if (agg is null || key != currentKey)
                {
                    if (agg is not null) result.Add(agg);
                    currentKey = key;
                    agg = new Kline
                    {
                        Date = bar.Date,
                        Open = bar.Open,
                        High = bar.High,
                        Low = bar.Low,
                        Close = bar.Close,
                        Volume = bar.Volume,
                        Amount = bar.Amount
                    };
                }
                else
                {
                    agg.Date = bar.Date;
                    agg.High = Math.Max(agg.High, bar.High);
                    agg.Low = Math.Min(agg.Low, bar.Low);
                    agg.Close = bar.Close;
                    agg.Volume += bar.Volume;
                    agg.Amount += bar.Amount;
                }
            }

            if (agg is not null) result.Add(agg);
        }

        ComputeChangePercents(result);
        return result;
    }
}

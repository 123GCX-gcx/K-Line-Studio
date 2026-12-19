using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KLineStudio.Models;
using KLineStudio.Services;

namespace KLineStudio.Dialogs;

public partial class DataEditorWindow : Window
{
    public sealed class EditRow
    {
        public string Date { get; set; } = string.Empty;
        public string Open { get; set; } = string.Empty;
        public string High { get; set; } = string.Empty;
        public string Low { get; set; } = string.Empty;
        public string Close { get; set; } = string.Empty;
        public string Volume { get; set; } = string.Empty;
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] DateFormats =
    {
        "yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd", "yyyyMMdd", "yyyy-M-d", "yyyy/M/d", "yyyy-MM-dd HH:mm:ss"
    };

    private static readonly Brush HintNormal = Frozen(0x94, 0xA6, 0xBD);
    private static readonly Brush HintError = Frozen(0xFF, 0x8B, 0x9B);
    private static readonly Brush HintOk = Frozen(0x3F, 0xD3, 0xA2);

    private readonly ObservableCollection<EditRow> _rows = new();
    private readonly string _name;
    private readonly string _code;

    public List<Kline>? ResultBars { get; private set; }

    public DataEditorWindow(string name, string code, IEnumerable<Kline> bars)
    {
        InitializeComponent();
        DialogTheme.Attach(this);
        _name = name;
        _code = code;
        Title = $"编辑 K 线数据 · {name} · K线绘制图";
        SubTitleText.Text = $"{name} · {code} · 表格初始按日期升序排列；应用后将重新计算涨跌幅与均线指标";
        foreach (var bar in bars.OrderBy(b => b.Date))
        {
            _rows.Add(ToRow(bar));
        }

        Grid.ItemsSource = _rows;
        UpdateCount();
        SetHint("双击任意单元格即可编辑；修改完成后点击“应用更改”。", HintNormal);
        Loaded += (_, _) => Grid.Focus();
    }

    private static EditRow ToRow(Kline bar) => new()
    {
        Date = bar.Date.ToString("yyyy-MM-dd", Inv),
        Open = bar.Open.ToString("0.00##", Inv),
        High = bar.High.ToString("0.00##", Inv),
        Low = bar.Low.ToString("0.00##", Inv),
        Close = bar.Close.ToString("0.00##", Inv),
        Volume = bar.Volume.ToString("0.##", Inv)
    };

    private void UpdateCount()
    {
        CountText.Text = $"共 {_rows.Count} 行";
    }

    private void SetHint(string message, Brush brush)
    {
        HintText.Text = message;
        HintText.Foreground = brush;
    }

    private void CommitPendingEdits()
    {
        Grid.CommitEdit(DataGridEditingUnit.Cell, true);
        Grid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    // ------------------------------------------------------------------
    // 新增 / 删除 / 粘贴
    // ------------------------------------------------------------------

    private void AddRow_Click(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();

        DateTime maxDate = DateTime.Today;
        bool hasDate = false;
        double lastClose = 10.0;
        double lastVolume = 0;
        foreach (var r in _rows)
        {
            if (!TryParseDate(r.Date, out var d)) continue;
            if (!hasDate || d > maxDate)
            {
                maxDate = d;
                hasDate = true;
                if (TryParseNumber(r.Close, out double c) && c > 0) lastClose = c;
                if (TryParseNumber(r.Volume, out double v) && v >= 0) lastVolume = v;
            }
        }

        DateTime next = NextBusinessDay(maxDate);
        var row = new EditRow
        {
            Date = next.ToString("yyyy-MM-dd", Inv),
            Open = lastClose.ToString("0.00##", Inv),
            High = lastClose.ToString("0.00##", Inv),
            Low = lastClose.ToString("0.00##", Inv),
            Close = lastClose.ToString("0.00##", Inv),
            Volume = lastVolume.ToString("0.##", Inv)
        };
        _rows.Add(row);
        UpdateCount();
        Grid.SelectedItem = row;
        Grid.ScrollIntoView(row);
        SetHint("已新增一行（默认沿用最近收盘价与成交量），请双击单元格修改日期与价格。", HintOk);
    }

    private void DeleteRows_Click(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        var selected = Grid.SelectedItems.OfType<EditRow>().ToList();
        if (selected.Count == 0)
        {
            SetHint("请先选中要删除的行（按住 Shift 或 Ctrl 可多选）。", HintError);
            return;
        }

        if (selected.Count >= _rows.Count)
        {
            SetHint("至少需要保留一根 K 线，无法删除全部行。", HintError);
            return;
        }

        foreach (var row in selected) _rows.Remove(row);
        UpdateCount();
        SetHint($"已删除 {selected.Count} 行，点击“应用更改”后生效。", HintNormal);
    }

    private void PasteCsv_Click(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        string text;
        try
        {
            text = Clipboard.GetText();
        }
        catch (Exception ex)
        {
            SetHint("读取剪贴板失败：" + ex.Message, HintError);
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            SetHint("剪贴板为空。请先复制 CSV 文本，格式：日期,开盘,最高,最低,收盘,成交量。", HintError);
            return;
        }

        List<Kline> bars;
        try
        {
            bars = CsvService.Parse(text);
        }
        catch (FormatException ex)
        {
            SetHint("剪贴板内容无法解析：" + ex.Message, HintError);
            return;
        }

        var confirm = MessageBox.Show(this,
            $"从剪贴板解析到 {bars.Count} 根 K 线（{bars[0].Date:yyyy-MM-dd} 至 {bars[^1].Date:yyyy-MM-dd}）。\n\n" +
            $"将替换当前表格中的全部 {_rows.Count} 行，是否继续？",
            "粘贴 CSV", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        _rows.Clear();
        foreach (var bar in bars) _rows.Add(ToRow(bar));
        UpdateCount();
        Grid.SelectedIndex = -1;
        SetHint($"已从剪贴板载入 {bars.Count} 根 K 线，点击“应用更改”后生效。", HintOk);
    }

    // ------------------------------------------------------------------
    // 应用更改（校验）
    // ------------------------------------------------------------------

    private void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        if (_rows.Count == 0)
        {
            SetHint("表格为空，至少需要保留一根 K 线。", HintError);
            return;
        }

        var bars = new List<Kline>(_rows.Count);
        var seen = new Dictionary<DateTime, int>();
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            int display = i + 1;

            if (!TryParseDate(row.Date, out DateTime date))
            {
                FailRow(i, $"第 {display} 行：日期“{row.Date}”无效，请使用 yyyy-MM-dd 格式。");
                return;
            }

            if (!TryParseNumber(row.Open, out double open) || !TryParseNumber(row.High, out double high) ||
                !TryParseNumber(row.Low, out double low) || !TryParseNumber(row.Close, out double close))
            {
                FailRow(i, $"第 {display} 行：开盘 / 最高 / 最低 / 收盘价中存在无效数字。");
                return;
            }

            if (open <= 0 || high <= 0 || low <= 0 || close <= 0)
            {
                FailRow(i, $"第 {display} 行：价格必须为正数。");
                return;
            }

            double volume = 0;
            if (!string.IsNullOrWhiteSpace(row.Volume) && (!TryParseNumber(row.Volume, out volume) || volume < 0))
            {
                FailRow(i, $"第 {display} 行：成交量“{row.Volume}”无效，应为不小于 0 的数字。");
                return;
            }

            double eps = 1e-6 * Math.Max(1.0, Math.Max(high, close));
            if (high + eps < Math.Max(open, close) || high + eps < low)
            {
                FailRow(i, $"第 {display} 行：最高价 {high} 不能低于开盘价、收盘价或最低价。");
                return;
            }

            if (low - eps > Math.Min(open, close))
            {
                FailRow(i, $"第 {display} 行：最低价 {low} 不能高于开盘价或收盘价。");
                return;
            }

            if (seen.TryGetValue(date.Date, out int prev))
            {
                FailRow(i, $"第 {display} 行：日期 {date:yyyy-MM-dd} 与第 {prev + 1} 行重复。");
                return;
            }

            seen[date.Date] = i;
            bars.Add(new Kline
            {
                Date = date.Date,
                Open = open,
                High = high,
                Low = low,
                Close = close,
                Volume = volume,
                Amount = 0
            });
        }

        bars.Sort((a, b) => a.Date.CompareTo(b.Date));
        IndicatorService.ComputeChangePercents(bars);
        ResultBars = bars;
        DialogResult = true;
    }

    private void FailRow(int rowIndex, string message)
    {
        SetHint(message, HintError);
        Grid.SelectedItems.Clear();
        if (rowIndex >= 0 && rowIndex < _rows.Count)
        {
            var row = _rows[rowIndex];
            Grid.SelectedItem = row;
            Grid.ScrollIntoView(row);
            Grid.UpdateLayout();
            Dispatcher.BeginInvoke(new Action(() => Grid.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    // ------------------------------------------------------------------
    // 解析工具
    // ------------------------------------------------------------------

    private static bool TryParseDate(string? token, out DateTime date)
    {
        string s = (token ?? string.Empty).Trim();
        if (DateTime.TryParseExact(s, DateFormats, Inv, DateTimeStyles.AllowWhiteSpaces, out date))
        {
            return date.Year is >= 1980 and <= 2100;
        }

        if (DateTime.TryParse(s, CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.AllowWhiteSpaces, out date))
        {
            return date.Year is >= 1980 and <= 2100;
        }

        date = default;
        return false;
    }

    private static bool TryParseNumber(string? token, out double value)
    {
        string s = (token ?? string.Empty).Trim().Replace(",", string.Empty).Replace("，", string.Empty).Replace(" ", string.Empty);
        return double.TryParse(s, NumberStyles.Float, Inv, out value) && double.IsFinite(value);
    }

    private static DateTime NextBusinessDay(DateTime date)
    {
        var next = date.Date.AddDays(1);
        while (next.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) next = next.AddDays(1);
        return next;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

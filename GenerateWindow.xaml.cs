using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KLineStudio.Models;
using KLineStudio.Services;

namespace KLineStudio.Dialogs;

public partial class GenerateWindow : Window
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public MarketDataset? Result { get; private set; }

    public GenerateWindow()
    {
        InitializeComponent();
        DialogTheme.Attach(this);
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void ReseedBtn_Click(object sender, RoutedEventArgs e)
    {
        SeedBox.Text = Random.Shared.Next(10_000_000, 99_999_999).ToString(Inv);
        HideError();
    }

    private void GenerateBtn_Click(object sender, RoutedEventArgs e)
    {
        HideError();

        string name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            ShowError("请输入标的名称（最多 18 个字符）。");
            NameBox.Focus();
            return;
        }

        if (!double.TryParse(PriceBox.Text.Trim(), NumberStyles.Float, Inv, out double price) || price < 0.5 || price > 100000)
        {
            ShowError("起始价格需为 0.50–100000 之间的数字，例如 50.00。");
            PriceBox.Focus();
            PriceBox.SelectAll();
            return;
        }

        if (!int.TryParse(DaysBox.Text.Trim(), NumberStyles.Integer, Inv, out int days) || days < 60 || days > 1000)
        {
            ShowError("交易日数需为 60–1000 之间的整数。");
            DaysBox.Focus();
            DaysBox.SelectAll();
            return;
        }

        if (!double.TryParse(VolBox.Text.Trim(), NumberStyles.Float, Inv, out double volPercent) || volPercent < 0.4 || volPercent > 8.0)
        {
            ShowError("日波动率需为 0.4–8.0 之间的数字（百分数），例如 1.8。");
            VolBox.Focus();
            VolBox.SelectAll();
            return;
        }

        if (!int.TryParse(SeedBox.Text.Trim(), NumberStyles.Integer, Inv, out int seed) || seed < 1 || seed > 2_000_000_000)
        {
            ShowError("随机种子需为 1–2000000000 之间的整数，可点击“换一组”自动生成。");
            SeedBox.Focus();
            SeedBox.SelectAll();
            return;
        }

        TrendShape trend = TrendShape.Uptrend;
        foreach (var child in FindTrendRadios(this))
        {
            if (child.IsChecked == true && child.Tag is string tag && Enum.TryParse(tag, out TrendShape parsed))
            {
                trend = parsed;
                break;
            }
        }

        // 价格越高，基础成交量（手）适度下降，让量价关系更自然
        double baseVolume = Math.Clamp(180000.0 * Math.Sqrt(50.0 / price), 18000, 800000);

        var options = new GenerateOptions
        {
            Name = name,
            Code = "SIM-" + DateTime.Now.ToString("HHmmss", Inv),
            Days = days,
            StartPrice = price,
            Volatility = volPercent / 100.0,
            Seed = seed,
            Trend = trend,
            BaseVolume = Math.Round(baseVolume)
        };

        try
        {
            Result = SampleDataService.Generate(options);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ShowError("生成失败：" + ex.Message);
        }
    }

    private static IEnumerable<RadioButton> FindTrendRadios(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is RadioButton rb && rb.GroupName == "Trend") yield return rb;
            foreach (var nested in FindTrendRadios(child)) yield return nested;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBox.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        ErrorBox.Visibility = Visibility.Collapsed;
    }
}

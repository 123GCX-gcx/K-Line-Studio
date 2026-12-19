using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KLineStudio.Controls;
using KLineStudio.Dialogs;
using KLineStudio.Models;
using KLineStudio.Services;
using Microsoft.Win32;

namespace KLineStudio;

public partial class MainWindow : Window
{
    private sealed class MaRowWidgets
    {
        public CheckBox Check = null!;
        public Border Swatch = null!;
        public TextBlock Name = null!;
        public TextBox PeriodBox = null!;
        public TextBlock Value = null!;
    }

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Brush UpTextBrush = Frozen(0xFF, 0x5A, 0x6D);
    private static readonly Brush DownTextBrush = Frozen(0x1F, 0xD3, 0x97);
    private static readonly Brush FlatTextBrush = Frozen(0xC7, 0xD3, 0xE6);

    private readonly MaRowWidgets[] _maRows = new MaRowWidgets[4];
    private readonly MaConfig[] _maConfigs = new MaConfig[4];
    private readonly int[] _maPeriods = { 5, 10, 20, 60 };
    private readonly ObservableCollection<DatasetEntry> _entries = new();
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _autoSaveTimer;

    private AppSettings _settings = new();
    private DatasetEntry? _currentEntry;
    private MarketDataset? _currentDataset;
    private List<Kline> _display = new();
    private TimeFrame _frame = TimeFrame.Daily;
    private bool _suppressEvents;
    private CursorEventArgs? _lastCursor;
    private int _toastVersion;

    // MACD 状态
    private bool _macdVisible = true;
    private int _macdFast = 12;
    private int _macdSlow = 26;
    private int _macdSignal = 9;

    // 自动存档状态
    private bool _restoring;
    private bool _restoredFromAutoSave;
    private DateTime _restoredAt;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += MainWindow_SourceInitialized;
        Closing += MainWindow_Closing;
        DatasetCombo.ItemsSource = _entries;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToastAnimated();
        };

        _autoSaveTimer = new DispatcherTimer();
        _autoSaveTimer.Tick += (_, _) => PerformAutoSave(false);

        BuildMaRows();
        InitMacdUi();

        Chart.Frame = _frame;
        Chart.SetSeries(Array.Empty<Kline>(), _maConfigs);
        Chart.ViewChanged += Chart_ViewChanged;
        Chart.CursorChanged += Chart_CursorChanged;
        Chart.MaValuesChanged += (_, _) => UpdateIndicatorReadouts();

        _settings = AutoSaveService.LoadSettings();
        AutoSaveService.CleanupOldTempFiles(TimeSpan.FromMinutes(1));

        _restoring = true;
        try
        {
            bool restored = TryRestoreAutoSave();
            if (!restored)
            {
                _entries.Clear();
                foreach (var entry in SampleDataService.CreateCatalog()) _entries.Add(entry);
                _suppressEvents = true;
                DatasetCombo.SelectedIndex = _entries.Count > 0 ? 0 : -1;
                _suppressEvents = false;
                if (_entries.Count > 0) LoadEntry(_entries[0], resetFrame: true);
                else ClearWorkspace();
            }
        }
        finally
        {
            _restoring = false;
        }

        ConfigureAutoSaveTimer();

        Loaded += (_, _) =>
        {
            if (_restoredFromAutoSave)
            {
                ShowToast($"已恢复上次自动存档 · {_restoredAt:MM-dd HH:mm} · {AutoSaveService.DescribeSchedule(_settings.AutoSaveScheduleMinutes)}");
            }
        };
    }

    // ------------------------------------------------------------------
    // 窗口初始化与系统主题
    // ------------------------------------------------------------------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));          // immersive dark mode
            int corner = 2;
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));        // Win11 rounded corners
            int caption = 0x001F140D;                                           // #0D141F
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));       // caption color
            int text = 0x00F8EFE8;                                              // #E8EFF8
            DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));          // caption text color
        }
        catch
        {
            // 旧版 Windows 不支持这些属性时忽略
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_restoring) return;
        if (!_settings.AutoSaveEnabled) return;
        try
        {
            AutoSaveService.SaveSettings(_settings);
            PerformAutoSave(false);
        }
        catch
        {
            // 退出时存档失败不阻塞关闭
        }
    }

    // ------------------------------------------------------------------
    // 均线设置面板
    // ------------------------------------------------------------------

    private void BuildMaRows()
    {
        var textSecondary = (Brush)FindResource("TextSecondary");
        var numFont = new FontFamily("Bahnschrift, Microsoft YaHei UI");

        for (int i = 0; i < 4; i++)
        {
            Color color = ChartPalette.MaColors[i];
            int index = i;
            var colorBrush = new SolidColorBrush(color);
            colorBrush.Freeze();

            var row = new Grid { Height = 34, Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // check
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // swatch
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // name
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // period
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // unit
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // value

            var check = new CheckBox
            {
                Style = (Style)FindResource("DarkCheckBox"),
                IsChecked = true,
                Tag = index,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "显示 / 隐藏该条均线"
            };
            check.Checked += MaVisible_Changed;
            check.Unchecked += MaVisible_Changed;
            Grid.SetColumn(check, 0);
            row.Children.Add(check);

            var swatch = new Border
            {
                Width = 14,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = colorBrush,
                Margin = new Thickness(7, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(swatch, 1);
            row.Children.Add(swatch);

            var name = new TextBlock
            {
                Text = $"MA{_maPeriods[i]}",
                Foreground = colorBrush,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                FontFamily = numFont,
                Width = 44,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(name, 2);
            row.Children.Add(name);

            var periodBox = new TextBox
            {
                Style = (Style)FindResource("DarkTextBox"),
                Text = _maPeriods[i].ToString(Inv),
                Width = 46,
                Height = 27,
                FontSize = 12,
                Padding = new Thickness(2, 0, 2, 0),
                TextAlignment = TextAlignment.Center,
                MaxLength = 3,
                Tag = index,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "均线周期（2–500），回车或移开焦点生效；滚轮可微调"
            };
            periodBox.LostFocus += MaPeriod_LostFocus;
            periodBox.KeyDown += MaPeriod_KeyDown;
            periodBox.PreviewMouseWheel += MaPeriod_PreviewMouseWheel;
            Grid.SetColumn(periodBox, 3);
            row.Children.Add(periodBox);

            var unit = new TextBlock
            {
                Text = "日",
                FontSize = 11,
                Foreground = textSecondary,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(unit, 4);
            row.Children.Add(unit);

            var value = new TextBlock
            {
                Text = "--",
                FontFamily = numFont,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = colorBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(value, 5);
            row.Children.Add(value);

            MaRowsPanel.Children.Add(row);
            _maRows[i] = new MaRowWidgets
            {
                Check = check,
                Swatch = swatch,
                Name = name,
                PeriodBox = periodBox,
                Value = value
            };
            _maConfigs[i] = new MaConfig(_maPeriods[i], color, true);
        }
    }

    private void MaVisible_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        if (sender is not CheckBox { Tag: int idx } cb) return;
        if (idx < 0 || idx >= 4) return;
        _maConfigs[idx] = _maConfigs[idx] with { Visible = cb.IsChecked == true };
        Chart.UpdateMaConfigs(_maConfigs);
        UpdateIndicatorReadouts();
        UpdateStatus();
        NotifyWorkspaceChanged();
    }

    private void SetAllMaVisible(bool visible)
    {
        _suppressEvents = true;
        for (int i = 0; i < 4; i++)
        {
            _maRows[i].Check.IsChecked = visible;
            _maConfigs[i] = _maConfigs[i] with { Visible = visible };
        }

        _suppressEvents = false;
        Chart.UpdateMaConfigs(_maConfigs);
        UpdateIndicatorReadouts();
        UpdateStatus();
        NotifyWorkspaceChanged();
        ShowToast(visible ? "已显示全部均线" : "已隐藏全部均线");
    }

    private void ShowAllMa_Click(object sender, RoutedEventArgs e) => SetAllMaVisible(true);

    private void HideAllMa_Click(object sender, RoutedEventArgs e) => SetAllMaVisible(false);

    private void MaPeriod_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: int idx }) ApplyPeriod(idx, quiet: true);
    }

    private void MaPeriod_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { Tag: int idx } tb) return;
        if (e.Key == Key.Enter)
        {
            ApplyPeriod(idx, quiet: false);
            tb.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            tb.Text = _maPeriods[idx].ToString(Inv);
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void MaPeriod_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not TextBox { Tag: int idx } tb) return;
        int delta = e.Delta > 0 ? 1 : -1;
        int newPeriod = Math.Clamp(_maPeriods[idx] + delta, 2, 500);
        tb.Text = newPeriod.ToString(Inv);
        ApplyPeriod(idx, quiet: true);
        e.Handled = true;
    }

    private void ApplyPeriod(int idx, bool quiet)
    {
        if (idx < 0 || idx >= 4) return;
        var tb = _maRows[idx].PeriodBox;
        if (!int.TryParse(tb.Text.Trim(), NumberStyles.Integer, Inv, out int period) || period < 2 || period > 500)
        {
            tb.Text = _maPeriods[idx].ToString(Inv);
            ShowToast("均线周期需为 2–500 的整数", isError: true);
            return;
        }

        bool changed = period != _maPeriods[idx];
        _maPeriods[idx] = period;
        _maConfigs[idx] = _maConfigs[idx] with { Period = period };
        _maRows[idx].Name.Text = $"MA{period}";
        tb.Text = period.ToString(Inv);
        Chart.UpdateMaConfigs(_maConfigs);
        UpdateIndicatorReadouts();
        UpdateStatus();
        if (changed) NotifyWorkspaceChanged();
        if (!quiet && changed) ShowToast($"均线周期已调整为 {period} 日");
    }

    private void UpdateMaReadouts()
    {
        int idx = _lastCursor?.Index ?? (_display.Count - 1);
        for (int i = 0; i < 4; i++)
        {
            if (_display.Count == 0 || idx < 0)
            {
                _maRows[i].Value.Text = "--";
                continue;
            }

            double v = Chart.GetMaValue(i, idx);
            _maRows[i].Value.Text = KLineChartControl.FormatPrice(v);
        }
    }

    // ------------------------------------------------------------------
    // MACD 设置与读数
    // ------------------------------------------------------------------

    private MacdConfig CurrentMacdConfig() => new(_macdVisible, _macdFast, _macdSlow, _macdSignal);

    private void InitMacdUi()
    {
        _macdVisible = true;
        _macdFast = 12;
        _macdSlow = 26;
        _macdSignal = 9;
        MacdCheck.IsChecked = true;
        ResetMacdBoxes();
        MacdValuesRow.Opacity = 1.0;
        Chart.UpdateMacd(CurrentMacdConfig());
    }

    private void SetMacdUi(bool visible, int fast, int slow, int signal)
    {
        _macdVisible = visible;
        _macdFast = fast;
        _macdSlow = slow;
        _macdSignal = signal;
        MacdCheck.IsChecked = visible;
        ResetMacdBoxes();
        MacdValuesRow.Opacity = visible ? 1.0 : 0.55;
        Chart.UpdateMacd(CurrentMacdConfig());
    }

    private void ResetMacdBoxes()
    {
        MacdFastBox.Text = _macdFast.ToString(Inv);
        MacdSlowBox.Text = _macdSlow.ToString(Inv);
        MacdSignalBox.Text = _macdSignal.ToString(Inv);
    }

    private void MacdCheck_Click(object sender, RoutedEventArgs e)
    {
        _macdVisible = MacdCheck.IsChecked == true;
        MacdValuesRow.Opacity = _macdVisible ? 1.0 : 0.55;
        Chart.UpdateMacd(CurrentMacdConfig());
        UpdateMacdReadouts();
        UpdateStatus();
        NotifyWorkspaceChanged();
    }

    private void MacdPeriod_LostFocus(object sender, RoutedEventArgs e) => ApplyMacdPeriods(quiet: true);

    private void MacdPeriod_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyMacdPeriods(quiet: false);
            if (sender is TextBox tb) tb.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ResetMacdBoxes();
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void MacdPeriod_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not TextBox box) return;
        int delta = e.Delta > 0 ? 1 : -1;
        switch (box.Tag as string)
        {
            case "fast":
                _macdFast = Math.Clamp(_macdFast + delta, 2, Math.Min(100, _macdSlow - 1));
                MacdFastBox.Text = _macdFast.ToString(Inv);
                break;
            case "slow":
                _macdSlow = Math.Clamp(_macdSlow + delta, Math.Max(3, _macdFast + 1), 200);
                MacdSlowBox.Text = _macdSlow.ToString(Inv);
                break;
            default:
                _macdSignal = Math.Clamp(_macdSignal + delta, 1, 100);
                MacdSignalBox.Text = _macdSignal.ToString(Inv);
                break;
        }

        ApplyMacdPeriods(quiet: true);
        e.Handled = true;
    }

    private void ApplyMacdPeriods(bool quiet)
    {
        if (!TryParseIntBox(MacdFastBox, 2, 100, out int fast) ||
            !TryParseIntBox(MacdSlowBox, 3, 200, out int slow) ||
            !TryParseIntBox(MacdSignalBox, 1, 100, out int signal))
        {
            ResetMacdBoxes();
            ShowToast("MACD 周期需为整数：快线 2–100，慢线 3–200，信号线 1–100", isError: true);
            return;
        }

        if (fast >= slow)
        {
            ResetMacdBoxes();
            ShowToast("MACD 参数需满足 快线 < 慢线（默认 12 / 26 / 9）", isError: true);
            return;
        }

        bool changed = fast != _macdFast || slow != _macdSlow || signal != _macdSignal;
        SetMacdUi(_macdVisible, fast, slow, signal);
        UpdateMacdReadouts();
        UpdateStatus();
        if (changed) NotifyWorkspaceChanged();
        if (!quiet && changed) ShowToast($"MACD 参数已更新为 {fast} / {slow} / {signal}");
    }

    private static bool TryParseIntBox(TextBox box, int min, int max, out int value)
    {
        return int.TryParse(box.Text.Trim(), NumberStyles.Integer, Inv, out value) && value >= min && value <= max;
    }

    private void UpdateIndicatorReadouts()
    {
        UpdateMaReadouts();
        UpdateMacdReadouts();
    }

    private void UpdateMacdReadouts()
    {
        int idx = _lastCursor?.Index ?? (_display.Count - 1);
        if (_display.Count == 0 || idx < 0)
        {
            MacdDifText.Text = "--";
            MacdDeaText.Text = "--";
            MacdHistText.Text = "--";
            MacdHistText.Foreground = FlatTextBrush;
            return;
        }

        var (dif, dea, hist) = Chart.GetMacdValues(idx);
        MacdDifText.Text = KLineChartControl.FormatMacdValue(dif, 1);
        MacdDeaText.Text = KLineChartControl.FormatMacdValue(dea, 1);
        MacdHistText.Text = KLineChartControl.FormatMacdValue(hist, 1);
        MacdHistText.Foreground = BrushForChange(hist);
    }

    // ------------------------------------------------------------------
    // 数据集切换 / 删除 / 空状态
    // ------------------------------------------------------------------

    private void LoadEntry(DatasetEntry entry, bool resetFrame = true)
    {
        try
        {
            if (entry.Data is null)
            {
                if (entry.Factory is null) return;
                entry.Data = entry.Factory();
            }

            _currentEntry = entry;
            _currentDataset = new MarketDataset
            {
                Name = entry.Name,
                Code = entry.Code,
                Source = entry.Source,
                Klines = entry.Data
            };

            if (resetFrame) _frame = TimeFrame.Daily;
            SetFrameRadios();

            ComboEmptyHint.Visibility = Visibility.Collapsed;
            DeleteEntryBtn.IsEnabled = true;
            RefreshChartData(resetView: true);
            NotifyWorkspaceChanged();
        }
        catch (Exception ex)
        {
            ShowToast("加载数据失败：" + ex.Message, isError: true);
        }
    }

    private void SetFrameRadios()
    {
        DailyRadio.IsChecked = _frame == TimeFrame.Daily;
        WeeklyRadio.IsChecked = _frame == TimeFrame.Weekly;
        MonthlyRadio.IsChecked = _frame == TimeFrame.Monthly;
    }

    private void DatasetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents) return;
        if (DatasetCombo.SelectedItem is not DatasetEntry entry) return;
        if (ReferenceEquals(entry, _currentEntry) && _currentDataset != null) return;
        LoadEntry(entry, resetFrame: true);
    }

    private void DeleteEntryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentEntry is null) return;
        int idx = _entries.IndexOf(_currentEntry);
        if (idx < 0) return;

        var entry = _currentEntry;
        bool isDemo = entry.Kind == "demo";
        string label = isDemo ? "内置示例" : "数据集";
        string extra = isDemo
            ? "删除后可在「设置 → 恢复全部内置示例」中一键找回。"
            : "该操作仅从本程序移除这份数据，不影响已导出的文件或原始 CSV。";
        var result = MessageBox.Show(this,
            $"确定删除{label}「{entry.Name}」（{entry.Code}）吗？\n\n{extra}",
            "删除标的", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) return;

        _entries.RemoveAt(idx);
        int next = _entries.Count == 0 ? -1 : Math.Min(idx, _entries.Count - 1);
        _suppressEvents = true;
        DatasetCombo.SelectedIndex = next;
        _suppressEvents = false;

        if (next >= 0)
        {
            LoadEntry(_entries[next], resetFrame: true);
            ShowToast($"已删除「{entry.Name}」，已切换到「{_entries[next].Name}」");
        }
        else
        {
            ClearWorkspace();
            ShowToast($"已删除「{entry.Name}」，当前没有标的，可联网获取、模拟生成或导入 CSV");
        }
    }

    private void RestoreBuiltInDemos()
    {
        var catalog = SampleDataService.CreateCatalog();
        var restored = new List<DatasetEntry>();
        int insertIndex = 0;
        while (insertIndex < _entries.Count && _entries[insertIndex].Kind == "demo") insertIndex++;
        foreach (var demo in catalog)
        {
            if (_entries.Any(x => string.Equals(x.Code, demo.Code, StringComparison.OrdinalIgnoreCase))) continue;
            _entries.Insert(insertIndex++, demo);
            restored.Add(demo);
        }

        if (restored.Count == 0)
        {
            ShowToast("内置示例均已存在，无需恢复");
            return;
        }

        _suppressEvents = true;
        DatasetCombo.SelectedIndex = _entries.IndexOf(restored[0]);
        _suppressEvents = false;
        LoadEntry(restored[0], resetFrame: true);
        ShowToast($"已恢复 {restored.Count} 个内置示例");
    }

    private void ClearWorkspace()
    {
        _currentEntry = null;
        _currentDataset = null;
        _display = new List<Kline>();
        _lastCursor = null;

        Chart.SetSeries(Array.Empty<Kline>(), _maConfigs, true);

        NameText.Text = "暂无标的";
        NameText.ToolTip = null;
        CodeText.Text = "—";
        SourcePillText.Text = "无数据";
        SourcePillText.ToolTip = null;
        FramePillText.Text = _frame.Label();

        PriceText.Text = "--";
        PriceText.Foreground = FlatTextBrush;
        ChangeText.Text = string.Empty;
        ChangeText.Foreground = FlatTextBrush;
        ChangeSubText.Text = "请添加或导入行情数据";
        SnapOpenText.Text = "--";
        SnapHighText.Text = "--";
        SnapLowText.Text = "--";
        SnapVolText.Text = "--";

        ViewRangeText.Text = "显示 0 / 0 根";
        RangeChangeText.Text = "--";
        RangeChangeText.Foreground = FlatTextBrush;
        RangeHighText.Text = "--";
        RangeLowText.Text = "--";
        RangeVolText.Text = "--";
        RangeDateText.Text = "暂无数据";

        ComboEmptyHint.Visibility = Visibility.Visible;
        DeleteEntryBtn.IsEnabled = false;

        UpdateCursorPanel(null);
        UpdateIndicatorReadouts();
        UpdateStatus();
        NotifyWorkspaceChanged();
    }

    private void RefreshChartData(bool resetView)
    {
        if (_currentDataset == null) return;

        _display = IndicatorService.Aggregate(_currentDataset.Klines, _frame);
        if (_display.Count == 0)
        {
            Chart.SetSeries(Array.Empty<Kline>(), _maConfigs, resetView);
            return;
        }

        NameText.Text = _currentDataset.Name;
        NameText.ToolTip = _currentDataset.Name;
        CodeText.Text = _currentDataset.Code;
        SourcePillText.Text = _currentDataset.Source;
        SourcePillText.ToolTip = _currentDataset.Source;
        FramePillText.Text = _frame.Label();

        _lastCursor = null;
        Chart.Frame = _frame;
        Chart.SetSeries(_display, _maConfigs, resetView);

        UpdateHeaderSnapshot();
        UpdateIndicatorReadouts();
        UpdateCursorPanel(_lastCursor);
        UpdateStatus();
    }

    private void PeriodRadio_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton rb || rb.IsChecked != true) return;
        var frame = ReferenceEquals(rb, WeeklyRadio) ? TimeFrame.Weekly
            : ReferenceEquals(rb, MonthlyRadio) ? TimeFrame.Monthly
            : TimeFrame.Daily;
        if (frame == _frame)
        {
            if (_currentDataset == null) FramePillText.Text = _frame.Label();
            return;
        }

        _frame = frame;
        if (_currentDataset == null)
        {
            FramePillText.Text = _frame.Label();
            NotifyWorkspaceChanged();
            return;
        }

        RefreshChartData(resetView: true);
        NotifyWorkspaceChanged();
    }

    // ------------------------------------------------------------------
    // 图表事件与读数刷新
    // ------------------------------------------------------------------

    private void Chart_ViewChanged(object? sender, EventArgs e)
    {
        if (_currentDataset == null || _display.Count == 0) return;
        UpdateViewInfo();
    }

    private void Chart_CursorChanged(object? sender, CursorEventArgs e)
    {
        _lastCursor = e;
        UpdateCursorPanel(e);
        UpdateIndicatorReadouts();
    }

    private void UpdateViewInfo()
    {
        if (_display.Count == 0) return;
        int n = _display.Count;
        int s = Math.Clamp(Chart.VisibleStartIndex, 0, n - 1);
        int e = Math.Clamp(Chart.VisibleEndIndex, s, n - 1);
        double pct = Chart.ZoomRatio * 100.0;
        ViewRangeText.Text = $"显示 {s + 1}–{e + 1} / {n} 根 · {pct.ToString("0.#", Inv)}%";
        UpdateRangeStats(s, e);
    }

    private void UpdateRangeStats(int s, int e)
    {
        if (_display.Count == 0 || s < 0 || e >= _display.Count || s > e) return;
        double hi = double.MinValue, lo = double.MaxValue, vol = 0;
        for (int i = s; i <= e; i++)
        {
            var b = _display[i];
            if (b.High > hi) hi = b.High;
            if (b.Low < lo) lo = b.Low;
            vol += b.Volume;
        }

        double reference = s > 0 ? _display[s - 1].Close : _display[s].Open;
        double lastClose = _display[e].Close;
        double changePct = reference > 1e-12 ? (lastClose - reference) / reference * 100.0 : 0;

        RangeChangeText.Text = KLineChartControl.FormatPercent(changePct);
        RangeChangeText.Foreground = BrushForChange(changePct);
        RangeHighText.Text = KLineChartControl.FormatPrice(hi);
        RangeLowText.Text = KLineChartControl.FormatPrice(lo);
        RangeVolText.Text = KLineChartControl.FormatVolume(vol);
        RangeDateText.Text = $"{_display[s].Date:yyyy-MM-dd} 至 {_display[e].Date:yyyy-MM-dd} · {e - s + 1} 根";
    }

    private void UpdateHeaderSnapshot()
    {
        if (_display.Count == 0) return;
        int idx = _display.Count - 1;
        var bar = _display[idx];
        double prev = idx > 0 ? _display[idx - 1].Close : bar.Open;
        double pct = double.IsNaN(bar.ChangePercent)
            ? (prev > 1e-12 ? (bar.Close - prev) / prev * 100.0 : 0)
            : bar.ChangePercent;
        double change = bar.Close - prev;

        PriceText.Text = KLineChartControl.FormatPrice(bar.Close);
        PriceText.Foreground = BrushForChange(pct);
        ChangeText.Foreground = BrushForChange(pct);
        ChangeText.Text = $"{(change >= 0 ? "+" : string.Empty)}{change.ToString("F2", Inv)}   {KLineChartControl.FormatPercent(pct)}";
        ChangeSubText.Text = idx > 0 ? "最新收盘 · 相对前收" : "最新收盘 · 相对开盘";

        SnapOpenText.Text = KLineChartControl.FormatPrice(bar.Open);
        SnapHighText.Text = KLineChartControl.FormatPrice(bar.High);
        SnapLowText.Text = KLineChartControl.FormatPrice(bar.Low);
        SnapVolText.Text = KLineChartControl.FormatVolume(bar.Volume);
    }

    private void UpdateCursorPanel(CursorEventArgs? e)
    {
        Kline? bar = e?.Bar;
        int index = e?.Index ?? -1;
        bool hover = e?.IsHovering == true && bar != null;
        if (bar == null && _display.Count > 0)
        {
            index = _display.Count - 1;
            bar = _display[^1];
        }

        if (bar == null)
        {
            CursorDateText.Text = string.Empty;
            CurOpenText.Text = "--";
            CurHighText.Text = "--";
            CurCloseText.Text = "--";
            CurLowText.Text = "--";
            CurChangeText.Text = "--";
            CurAmpText.Text = "--";
            CurVolText.Text = "--";
            CurChangeText.Foreground = FlatTextBrush;
            return;
        }

        if (index < 0) index = _display.IndexOf(bar);
        CursorDateText.Text = $"{bar.Date:yyyy-MM-dd} · {(hover ? "悬停" : "最新")}";
        CurOpenText.Text = KLineChartControl.FormatPrice(bar.Open);
        CurHighText.Text = KLineChartControl.FormatPrice(bar.High);
        CurLowText.Text = KLineChartControl.FormatPrice(bar.Low);
        CurCloseText.Text = KLineChartControl.FormatPrice(bar.Close);

        double prev = index > 0 ? _display[index - 1].Close : bar.Open;
        double pct = double.IsNaN(bar.ChangePercent)
            ? (prev > 1e-12 ? (bar.Close - prev) / prev * 100.0 : 0)
            : bar.ChangePercent;
        double amp = prev > 1e-12 ? (bar.High - bar.Low) / prev * 100.0 : 0;

        CurChangeText.Text = KLineChartControl.FormatPercent(pct);
        CurChangeText.Foreground = BrushForChange(pct);
        CurAmpText.Text = amp.ToString("0.00", Inv) + "%";
        CurVolText.Text = KLineChartControl.FormatVolume(bar.Volume);
    }

    private void UpdateStatus()
    {
        if (_currentDataset == null)
        {
            StatusText.Text = "暂无数据 · 点击「联网行情」「模拟生成」或「导入 CSV」添加标的";
            return;
        }

        string maText = string.Join("/", _maConfigs.Where(c => c.Visible).Select(c => "MA" + c.Period));
        if (maText.Length == 0) maText = "无";
        string macdText = _macdVisible ? $"MACD({_macdFast},{_macdSlow},{_macdSignal})" : "MACD 关";
        StatusText.Text = $"就绪 · {_currentDataset.Name}（{_currentDataset.Code}）· {_currentDataset.Source} · {_display.Count} 根{_frame.Label()} · 均线 {maText} · {macdText}";
    }

    private void ZoomOutBtn_Click(object sender, RoutedEventArgs e) => Chart.ZoomOut();

    private void ZoomInBtn_Click(object sender, RoutedEventArgs e) => Chart.ZoomIn();

    private void ResetViewBtn_Click(object sender, RoutedEventArgs e) => Chart.ResetView();

    // ------------------------------------------------------------------
    // 自动存档 / 设置
    // ------------------------------------------------------------------

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(_settings, () => PerformAutoSave(true)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        if (dlg.ResultSettings != null) ApplySettings(dlg.ResultSettings);
        if (dlg.RestoreDemosRequested) RestoreBuiltInDemos();
    }

    private void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        AutoSaveService.SaveSettings(_settings);

        if (!_settings.AutoSaveEnabled)
        {
            _autoSaveTimer.Stop();
            AutoSaveService.DeleteAutoSave();
            ShowToast("设置已保存 · 自动存档已关闭，已有存档已清除");
            return;
        }

        ConfigureAutoSaveTimer();
        bool saved = PerformAutoSave(false);
        ShowToast($"设置已保存 · {AutoSaveService.DescribeSchedule(_settings.AutoSaveScheduleMinutes)}" +
                  (saved ? " · 已立即存档" : " · 存档失败"));
    }

    private void ConfigureAutoSaveTimer()
    {
        _autoSaveTimer.Stop();
        if (!_settings.AutoSaveEnabled || _settings.AutoSaveScheduleMinutes <= 0) return;
        _autoSaveTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(_settings.AutoSaveScheduleMinutes, 1, 1440));
        _autoSaveTimer.Start();
    }

    private void NotifyWorkspaceChanged()
    {
        if (_restoring) return;
        if (_settings.AutoSaveEnabled && _settings.AutoSaveScheduleMinutes == 0)
        {
            PerformAutoSave(false);
        }
    }

    private WorkspaceSnapshot BuildSnapshot()
    {
        var snapshot = new WorkspaceSnapshot
        {
            SavedAt = DateTime.Now,
            CurrentIndex = _currentEntry == null ? -1 : _entries.IndexOf(_currentEntry),
            Frame = _frame.ToString(),
            MacdVisible = _macdVisible,
            MacdFast = _macdFast,
            MacdSlow = _macdSlow,
            MacdSignal = _macdSignal
        };
        for (int i = 0; i < 4; i++)
        {
            snapshot.Ma.Add(new SnapshotMa { Period = _maPeriods[i], Visible = _maConfigs[i].Visible });
        }

        foreach (var entry in _entries)
        {
            if (entry.Data == null && entry.Factory != null) entry.Data = entry.Factory();
            if (entry.Data == null || entry.Data.Count == 0) continue;

            var snapEntry = new SnapshotEntry
            {
                Name = entry.Name,
                Code = entry.Code,
                Badge = entry.Badge,
                Source = entry.Source,
                Kind = entry.Kind,
                Bars = new List<SnapshotBar>(entry.Data.Count)
            };
            foreach (var b in entry.Data)
            {
                snapEntry.Bars.Add(new SnapshotBar
                {
                    D = b.Date,
                    O = b.Open,
                    H = b.High,
                    L = b.Low,
                    C = b.Close,
                    V = b.Volume
                });
            }

            snapshot.Entries.Add(snapEntry);
        }

        if (snapshot.CurrentIndex < 0 || snapshot.CurrentIndex >= snapshot.Entries.Count) snapshot.CurrentIndex = -1;
        return snapshot;
    }

    private bool PerformAutoSave(bool showToast)
    {
        try
        {
            var snapshot = BuildSnapshot();
            if (!AutoSaveService.SaveAutoSave(snapshot, out string error))
            {
                if (showToast) ShowToast("自动存档失败：" + error, isError: true);
                return false;
            }

            if (showToast) ShowToast($"已存档（覆盖）· {snapshot.SavedAt:HH:mm:ss} · {snapshot.Entries.Count} 个数据集");
            return true;
        }
        catch (Exception ex)
        {
            if (showToast) ShowToast("自动存档失败：" + ex.Message, isError: true);
            return false;
        }
    }

    private bool TryRestoreAutoSave()
    {
        if (!_settings.AutoSaveEnabled) return false;
        var snap = AutoSaveService.LoadAutoSave();
        if (snap == null) return false;

        try
        {
            _suppressEvents = true;
            if (snap.Ma.Count == 4)
            {
                for (int i = 0; i < 4; i++)
                {
                    _maPeriods[i] = Math.Clamp(snap.Ma[i].Period, 2, 500);
                    _maConfigs[i] = new MaConfig(_maPeriods[i], ChartPalette.MaColors[i], snap.Ma[i].Visible);
                    _maRows[i].PeriodBox.Text = _maPeriods[i].ToString(Inv);
                    _maRows[i].Name.Text = $"MA{_maPeriods[i]}";
                    _maRows[i].Check.IsChecked = snap.Ma[i].Visible;
                }
            }

            _suppressEvents = false;

            SetMacdUi(snap.MacdVisible, Math.Clamp(snap.MacdFast, 2, 100), Math.Clamp(snap.MacdSlow, 3, 200), Math.Clamp(snap.MacdSignal, 1, 100));
            Chart.UpdateMaConfigs(_maConfigs);

            _frame = Enum.TryParse<TimeFrame>(snap.Frame, true, out var parsedFrame) ? parsedFrame : TimeFrame.Daily;
            SetFrameRadios();

            var entries = AutoSaveService.ToDatasetEntries(snap);
            _entries.Clear();
            foreach (var entry in entries) _entries.Add(entry);

            _suppressEvents = true;
            DatasetCombo.SelectedIndex = entries.Count > 0 ? Math.Clamp(snap.CurrentIndex, 0, entries.Count - 1) : -1;
            _suppressEvents = false;

            if (entries.Count > 0)
            {
                LoadEntry(entries[DatasetCombo.SelectedIndex], resetFrame: false);
            }
            else
            {
                ClearWorkspace();
            }

            _restoredAt = snap.SavedAt;
            _restoredFromAutoSave = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 数据来源：联网行情 / 模拟生成 / CSV 导入 / 数据编辑
    // ------------------------------------------------------------------

    private void FetchBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new FetchWindow { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;

        var ds = dlg.Result;
        var entry = _entries.FirstOrDefault(x => x.Kind == "fetch" &&
                                                 string.Equals(x.Code, ds.Code, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            entry = new DatasetEntry { Kind = "fetch" };
            _entries.Add(entry);
        }

        entry.Name = ds.Name;
        entry.Code = ds.Code;
        entry.Badge = "实时";
        entry.Source = ds.Source;
        entry.Factory = null;
        entry.Data = ds.Klines;

        RefreshEntryInCombo(entry);
        LoadEntry(entry, resetFrame: true);
        ShowToast($"已载入 {ds.Name}（{ds.Code}）· {ds.Klines.Count} 个交易日 · {ds.Source}");
    }

    private void GenerateBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new GenerateWindow { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;

        var ds = dlg.Result;
        var entry = new DatasetEntry
        {
            Name = ds.Name,
            Code = ds.Code,
            Badge = "模拟",
            Source = ds.Source,
            Kind = "gen",
            Data = ds.Klines,
            Factory = null
        };
        _entries.Add(entry);
        RefreshEntryInCombo(entry);
        LoadEntry(entry, resetFrame: true);
        ShowToast($"已生成模拟数据「{ds.Name}」· {ds.Klines.Count} 根日 K 线");
    }

    private void ImportCsvBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 K 线 CSV 数据",
            Filter = "CSV / 文本文件 (*.csv;*.txt)|*.csv;*.txt|所有文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            string text = CsvService.ReadFileText(dlg.FileName);
            var bars = CsvService.Parse(text);
            string file = Path.GetFileName(dlg.FileName);
            string name = Path.GetFileNameWithoutExtension(dlg.FileName);
            if (name.Length > 22) name = name[..22];

            var entry = new DatasetEntry
            {
                Name = name,
                Code = "CSV",
                Badge = "CSV",
                Source = "CSV 导入",
                Kind = "csv",
                Data = bars,
                Factory = null
            };
            _entries.Add(entry);
            RefreshEntryInCombo(entry);
            LoadEntry(entry, resetFrame: true);
            ShowToast($"已导入 {file} · {bars.Count} 根 K 线（{bars[0].Date:yyyy-MM-dd} 至 {bars[^1].Date:yyyy-MM-dd}）");
        }
        catch (FormatException ex)
        {
            MessageBox.Show(this, "CSV 内容不符合要求：\n\n" + ex.Message +
                                  "\n\n标准格式（每行一根 K 线，首行表头可选）：\nDate,Open,High,Low,Close,Volume\n2026-01-05,10.20,10.55,10.08,10.48,182300",
                "导入 CSV 失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "读取文件失败：\n\n" + ex.Message, "导入 CSV 失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void EditDataBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDataset is null || _currentEntry is null) return;
        var dlg = new DataEditorWindow(_currentDataset.Name, _currentDataset.Code, _currentDataset.Klines) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.ResultBars is not { Count: > 0 } bars) return;

        var entry = _currentEntry;
        entry.Data = bars;
        entry.Badge = "编辑";
        entry.Source = "手动编辑";
        entry.Kind = "edit";
        entry.Factory = null;

        RefreshEntryInCombo(entry);
        LoadEntry(entry, resetFrame: true);
        ShowToast($"K 线数据已更新 · 共 {bars.Count} 根");
    }

    private void RefreshEntryInCombo(DatasetEntry entry)
    {
        int idx = _entries.IndexOf(entry);
        _suppressEvents = true;
        try
        {
            if (idx >= 0)
            {
                _entries.RemoveAt(idx);
                _entries.Insert(idx, entry);
            }
            else
            {
                _entries.Add(entry);
                idx = _entries.Count - 1;
            }

            DatasetCombo.SelectedIndex = idx;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    // ------------------------------------------------------------------
    // 导出 CSV / 复制 PNG
    // ------------------------------------------------------------------

    private void ExportCsvBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDataset is null || _display.Count == 0) return;
        var dlg = new SaveFileDialog
        {
            Title = "导出 K 线 CSV",
            Filter = "CSV 文件 (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = $"K线绘制图_{SafeFileName(_currentDataset.Name)}_{_frame.Label()}_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            CsvService.WriteFile(dlg.FileName, _display);
            ShowToast($"CSV 已导出：{Path.GetFileName(dlg.FileName)}（{_display.Count} 根{_frame.Label()}）");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导出 CSV 失败：\n\n" + ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CopyPngBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDataset is null || _display.Count == 0) return;
        try
        {
            byte[] png = RenderChartPngBytes();

            // 先生成一份临时“原图”，复制到剪贴板后由定时器在 60 秒后自动删除
            string tempFile = WriteTempOriginalPng(png);
            CopyPngToClipboard(png);
            ScheduleTempFileDeletion(tempFile, TimeSpan.FromSeconds(60));

            ShowToast("高清 PNG 已复制到剪贴板 · 临时原图将在 60 秒后自动删除");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "复制 PNG 失败：\n\n" + ex.Message, "复制失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private string WriteTempOriginalPng(byte[] png)
    {
        Directory.CreateDirectory(AutoSaveService.TempDir);
        AutoSaveService.CleanupOldTempFiles(TimeSpan.FromMinutes(1)); // 清理异常退出遗留的过期原图
        string file = Path.Combine(AutoSaveService.TempDir,
            $"KLineSnapshot_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
        File.WriteAllBytes(file, png);
        return file;
    }

    private static void CopyPngToClipboard(byte[] png)
    {
        ExternalException? last = null;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                var bitmap = new BitmapImage();
                using (var ms = new MemoryStream(png))
                {
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = ms;
                    bitmap.EndInit();
                }

                bitmap.Freeze();

                var data = new DataObject();
                data.SetImage(bitmap);                                         // 兼容画图、Word、微信等位图粘贴
                data.SetData("PNG", new MemoryStream(png, writable: false), false); // 保留 PNG 原图数据
                Clipboard.SetDataObject(data, true);
                return;
            }
            catch (ExternalException ex)
            {
                last = ex;
                Thread.Sleep(70); // 剪贴板被其他程序短暂占用时重试
            }
        }

        if (last != null) throw last;
    }

    private static void ScheduleTempFileDeletion(string tempFile, TimeSpan delay)
    {
        var timer = new DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
            catch
            {
                // 删除失败时留待下次启动清理
            }
        };
        timer.Start();
    }

    private byte[] RenderChartPngBytes()
    {
        double w = Chart.ActualWidth > 120 ? Chart.ActualWidth : 1000;
        double h = Chart.ActualHeight > 120 ? Chart.ActualHeight : 580;
        const double headerH = 78;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var bg = Frozen(0x0A, 0x0F, 0x17);
        var accent = Frozen(0x4F, 0x8C, 0xFF);
        var titleBrush = Frozen(0xE8, 0xEF, 0xF8);
        var subBrush = Frozen(0x8E, 0xA3, 0xBF);
        var brandBrush = Frozen(0x6C, 0x84, 0xA4);
        var linePen = new Pen(Frozen(0x1E, 0x2A, 0x3B), 1);
        linePen.Freeze();

        FormattedText Text(string text, double size, FontWeight weight, Brush brush, FontFamily? family = null) =>
            new(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface(family ?? new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
                size, brush, dip);

        string indicators = "均线 " + (string.Join(" / ", _maConfigs.Where(c => c.Visible).Select(c => $"MA{c.Period}")) is { Length: > 0 } ma ? ma : "未显示");
        if (_macdVisible) indicators += $" / MACD({_macdFast},{_macdSlow},{_macdSignal})";
        string sub = $"{_frame.Label()} · {_currentDataset!.Source} · 显示 {Chart.VisibleStartIndex + 1}–{Chart.VisibleEndIndex + 1} / {_display.Count} 根 · 红涨绿跌 · {indicators}";

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(bg, null, new Rect(0, 0, w, h + headerH));

            dc.DrawRoundedRectangle(accent, null, new Rect(22, 21, 4, 34), 2, 2);
            var title = Text($"{_currentDataset.Name}  {_currentDataset.Code}", 21, FontWeights.Bold, titleBrush);
            dc.DrawText(title, new Point(37, 12));
            var subFt = Text(sub, 11.2, FontWeights.Normal, subBrush);
            subFt.MaxTextWidth = Math.Max(200, w - 220);
            subFt.MaxLineCount = 1;
            subFt.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(subFt, new Point(38, 47));

            var brand = Text("K线绘制图 · K-LINE STUDIO", 11.5, FontWeights.SemiBold, brandBrush);
            dc.DrawText(brand, new Point(w - 26 - brand.Width, 29));

            dc.DrawLine(linePen, new Point(0, headerH - 0.5), new Point(w, headerH - 0.5));

            dc.PushTransform(new TranslateTransform(0, headerH));
            Chart.RenderForExport(dc, w, h);
            dc.Pop();
        }

        const double scale = 2.0;
        var rtb = new RenderTargetBitmap((int)Math.Round(w * scale), (int)Math.Round((h + headerH) * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        Chart.InvalidateVisual();
        return ms.ToArray();
    }

    private static string SafeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Replace(' ', '_');
    }

    // ------------------------------------------------------------------
    // 轻提示 Toast
    // ------------------------------------------------------------------

    private void ShowToast(string message, bool isError = false)
    {
        _toastVersion++;
        ToastText.Text = message;
        Toast.BorderBrush = isError ? Frozen(0xC2, 0x5B, 0x6C) : Frozen(0x42, 0x68, 0x9E);
        Toast.Background = isError ? Frozen(0x2B, 0x1C, 0x25) : Frozen(0x1A, 0x2A, 0x41);
        Toast.Visibility = Visibility.Visible;
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToastAnimated()
    {
        int version = _toastVersion;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
        fade.Completed += (_, _) =>
        {
            if (version == _toastVersion && Toast.Visibility == Visibility.Visible)
            {
                Toast.Visibility = Visibility.Collapsed;
            }
        };
        Toast.BeginAnimation(OpacityProperty, fade);
    }

    // ------------------------------------------------------------------
    // 小工具
    // ------------------------------------------------------------------

    private static Brush BrushForChange(double pct)
    {
        if (double.IsNaN(pct) || double.IsInfinity(pct)) return FlatTextBrush;
        if (pct > 0) return UpTextBrush;
        if (pct < 0) return DownTextBrush;
        return FlatTextBrush;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var b2 = new SolidColorBrush(Color.FromRgb(r, g, b));
        b2.Freeze();
        return b2;
    }
}

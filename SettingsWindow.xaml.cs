using System.Windows;
using System.Windows.Media;
using KLineStudio.Services;

namespace KLineStudio.Dialogs;

public partial class SettingsWindow : Window
{
    private readonly Func<bool> _saveNow;

    public AppSettings? ResultSettings { get; private set; }
    public bool RestoreDemosRequested { get; private set; }

    public SettingsWindow(AppSettings settings, Func<bool> saveNow)
    {
        InitializeComponent();
        DialogTheme.Attach(this);
        _saveNow = saveNow;

        ScheduleCombo.ItemsSource = AutoSaveService.ScheduleLabels;
        ScheduleCombo.SelectedIndex = AutoSaveService.ScheduleIndex(settings.AutoSaveScheduleMinutes);
        AutoSaveCheck.IsChecked = settings.AutoSaveEnabled;
        UpdateEnabledState();
        UpdateInfo();
    }

    private AppSettings BuildSettings()
    {
        int idx = ScheduleCombo.SelectedIndex;
        if (idx < 0 || idx >= AutoSaveService.AllowedSchedules.Length) idx = 2;
        return new AppSettings
        {
            AutoSaveEnabled = AutoSaveCheck.IsChecked == true,
            AutoSaveScheduleMinutes = AutoSaveService.AllowedSchedules[idx]
        };
    }

    private void UpdateEnabledState()
    {
        bool on = AutoSaveCheck.IsChecked == true;
        SchedulePanel.Opacity = on ? 1.0 : 0.42;
        ScheduleCombo.IsEnabled = on;
        SaveNowBtn.IsEnabled = on;
        if (!on) SaveInfoText.Text = string.Empty;
    }

    private void UpdateInfo()
    {
        var snap = AutoSaveService.LoadAutoSave();
        LastSaveText.Text = snap != null
            ? $"{snap.SavedAt:yyyy-MM-dd HH:mm:ss} · {snap.Entries.Count} 个数据集"
            : "尚无存档";
        PathText.Text = AutoSaveService.AutoSavePath;
    }

    private void AutoSaveCheck_Click(object sender, RoutedEventArgs e)
    {
        UpdateEnabledState();
    }

    private void SaveNowBtn_Click(object sender, RoutedEventArgs e)
    {
        if (AutoSaveCheck.IsChecked != true) return;
        bool ok = _saveNow();
        UpdateInfo();
        SaveInfoText.Text = ok ? "已覆盖写入最新存档" : "存档失败，请检查磁盘权限";
        SaveInfoText.Foreground = ok
            ? new SolidColorBrush(Color.FromRgb(0x3F, 0xD3, 0xA2))
            : new SolidColorBrush(Color.FromRgb(0xFF, 0x8B, 0x9B));
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        ResultSettings = BuildSettings();
        DialogResult = true;
    }

    private void RestoreDemosBtn_Click(object sender, RoutedEventArgs e)
    {
        ResultSettings = BuildSettings();
        RestoreDemosRequested = true;
        DialogResult = true;
    }
}

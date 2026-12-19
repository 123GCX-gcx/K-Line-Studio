using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KLineStudio.Models;
using KLineStudio.Services;

namespace KLineStudio.Dialogs;

public partial class FetchWindow : Window
{
    private bool _busy;
    private bool _closed;
    private CancellationTokenSource? _cts;

    public MarketDataset? Result { get; private set; }

    public FetchWindow()
    {
        InitializeComponent();
        DialogTheme.Attach(this);
        Closing += (_, _) =>
        {
            _closed = true;
            _cts?.Cancel();
        };
        Loaded += (_, _) =>
        {
            CodeBox.Focus();
            CodeBox.SelectAll();
        };
    }

    private int Adjust => RearRadioIsChecked() ? 2 : NoneRadioIsChecked() ? 0 : 1;

    private bool RearRadioIsChecked() => BackRadio.IsChecked == true;

    private bool NoneRadioIsChecked() => NoneRadio.IsChecked == true;

    private void CodeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            StartFetch();
        }
    }

    private void CodeBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ErrorBox.Visibility == Visibility.Visible && !_busy) HideError();
    }

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (sender is Button { Tag: string code })
        {
            CodeBox.Text = code;
            CodeBox.CaretIndex = CodeBox.Text.Length;
            StartFetch();
        }
    }

    private void FetchButton_Click(object sender, RoutedEventArgs e) => StartFetch();

    private async void StartFetch()
    {
        if (_busy) return;
        string input = CodeBox.Text.Trim();
        if (input.Length == 0)
        {
            ShowError("请输入证券代码，或点击上方快捷标的。");
            CodeBox.Focus();
            return;
        }

        _busy = true;
        HideError();
        SetBusy(true);
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        try
        {
            var dataset = await MarketDataService.FetchAsync(input, Adjust, 420, _cts.Token);
            if (_closed) return;
            Result = dataset;
            DialogResult = true;
        }
        catch (MarketDataException ex)
        {
            if (!_closed) ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            if (!_closed) ShowError("获取行情失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            if (!_closed) SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        CodeBox.IsEnabled = !busy;
        ChipsPanel.IsEnabled = !busy;
        FrontRadio.IsEnabled = !busy;
        BackRadio.IsEnabled = !busy;
        NoneRadio.IsEnabled = !busy;
        CancelBtn.IsEnabled = !busy;
        FetchButton.IsEnabled = !busy;
        FetchButton.Content = busy ? "正在获取…" : "获取行情";
        LoadingPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBox.Visibility = Visibility.Visible;
        LoadingPanel.Visibility = Visibility.Collapsed;
    }

    private void HideError()
    {
        ErrorBox.Visibility = Visibility.Collapsed;
    }
}

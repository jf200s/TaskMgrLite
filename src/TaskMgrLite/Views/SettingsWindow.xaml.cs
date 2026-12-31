using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using TaskMgrLite.Core;
using TaskMgrLite.Interop;

namespace TaskMgrLite.Views;

/// <summary>
/// 设置对话框：只负责输入/校验接线，校验与归一逻辑在 <see cref="AppSettings"/>，
/// 持久化和运行时应用由 MainViewModel.ApplySettings 完成。
/// </summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        Fill(current);
        Loaded += (_, _) => ProcessIntervalBox.Focus();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        }
        catch
        {
            // 不支持 DWM 时保留默认标题栏，不影响功能。
        }
    }

    /// <summary>点击保存且校验通过后的设置；取消时为 default。</summary>
    public AppSettings Result { get; private set; }

    private void Fill(AppSettings settings)
    {
        ProcessIntervalBox.Text = settings.ProcessIntervalMs.ToString(CultureInfo.InvariantCulture);
        NetworkIntervalBox.Text = settings.NetworkIntervalMs.ToString(CultureInfo.InvariantCulture);
        PerformanceIntervalBox.Text = settings.PerformanceIntervalMs.ToString(CultureInfo.InvariantCulture);
        ErrorText.Text = string.Empty;
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        Fill(AppSettings.Default);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!AppSettings.TryParse(
                ProcessIntervalBox.Text,
                NetworkIntervalBox.Text,
                PerformanceIntervalBox.Text,
                out AppSettings parsed,
                out string? error))
        {
            ErrorText.Text = error ?? "设置无效。";
            return;
        }

        Result = parsed;
        DialogResult = true;
    }
}

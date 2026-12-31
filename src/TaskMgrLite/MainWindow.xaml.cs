using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TaskMgrLite.Core;
using TaskMgrLite.Interop;
using TaskMgrLite.ViewModels;
using TaskMgrLite.Views;

namespace TaskMgrLite;

public partial class MainWindow : Window
{
    private bool _commandLineScanQueued;

    private readonly DispatcherTimer _toastTimer;
    private readonly ContextMenu _rowMenu;
    private readonly ContextMenu _blankMenu;
    private KillReport? _lastKillReport;
    private string _lastKillLabel = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        PrepareDeferredProcessColumns();

        // 表头在 GridView 里是模板生成的，直接挂路由事件比给每列写 EventSetter 稳
        ProcessList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnHeaderClick));

        // 命令行懒加载的触发源：首屏、滚动、选中、过滤后容器重建
        ProcessList.Loaded += OnListLoaded;
        ProcessList.SelectionChanged += OnListSelectionChanged;
        ProcessList.PreviewKeyDown += OnListPreviewKeyDown;
        ProcessList.ItemContainerGenerator.StatusChanged += OnGeneratorStatusChanged;
        ProcessList.AddHandler(
            ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler(OnListScrollChanged));

        // Home/End、PageUp/PageDown、type-ahead 键盘导航接线见 ProcessListKeyboardNavigation.cs。
        _ = new Views.ProcessListKeyboardNavigation(ProcessList);
        // DataContext 由 App 在构造之后赋值，这里跟随它挂/摘过滤事件。
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel oldVm) oldVm.FilterApplied -= OnFilterApplied;
            if (e.NewValue is MainViewModel newVm) newVm.FilterApplied += OnFilterApplied;
        };

        _rowMenu = (ContextMenu)FindResource("RowContextMenu");
        _blankMenu = (ContextMenu)FindResource("BlankContextMenu");
        ProcessList.ContextMenu = _blankMenu;

        // 右键先选中光标下的行，再弹 ContextMenu
        ProcessList.PreviewMouseRightButtonDown += OnListPreviewMouseRightButtonDown;

        _toastTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(8)
        };
        _toastTimer.Tick += (_, _) => HideToast();

        Closed += (_, _) => _toastTimer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;

            // 首帧前 DWM 会用这个颜色填未绘制的重定向表面，默认是白色（启动白屏的来源）。
            // 与 XAML 里 Window 的 AppBackground (#141417) 保持一致；24H2 以下失败可忽略。
            int fill = NativeMethods.RedirectionFillColor(0x14, 0x14, 0x17);
            bool fillOk = NativeMethods.TrySetRedirectionFillColor(hwnd, fill);

            // 暗色标题栏：20 是 DWMWA_USE_IMMERSIVE_DARK_MODE，19 是旧 build 的属性号
            int on = 1;
            NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
            NativeMethods.DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int));

            // Windows 11 圆角。老系统返回非 0，直接忽略。
            int corner = NativeMethods.DWMWCP_ROUND;
            int cornerHr = NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // Mica：只有系统接受 backdrop 类型时才扩展玻璃帧。
            // 失败就保持 XAML 里的纯暗色背景，不做透明化，避免老系统黑屏。
            int backdrop = NativeMethods.DWMSBT_MAINWINDOW;
            int hr = NativeMethods.DwmSetWindowAttribute(
                hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

            Log.WriteLine($"[dwm] fill={fillOk} corner-hr={cornerHr} backdrop-hr={hr}");

            if (hr == 0)
            {
                var margins = new NativeMethods.MARGINS
                {
                    Left = -1,
                    Right = -1,
                    Top = -1,
                    Bottom = -1
                };

                NativeMethods.DwmExtendFrameIntoClientArea(hwnd, ref margins);

                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                    target.BackgroundColor = Colors.Transparent;

                // 90% 暗色罩在 Mica 上：保留一点材质感，同时保证浅色系统主题下文字可读。
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x14, 0x14, 0x17));
            }
        }
        catch
        {
            // 系统不支持 DWM 材质/圆角就保持默认暗色窗口，不影响功能
        }
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        // 点在列宽拖拽手柄上不排序
        if (e.OriginalSource is Thumb) return;

        GridViewColumnHeader? header = FindAncestor<GridViewColumnHeader>(e.OriginalSource as DependencyObject);
        string? key = SortHeaderInfo.GetKey(header?.Content);
        if (key is null) return;
        if (DataContext is not MainViewModel vm) return;

        // 命令行是懒加载的，排序结果不完整；列头已变暗，这里再给出明确反馈。
        if (!SortState.CanSort(key))
        {
            ShowToast("命令行不支持排序（懒加载）");
            return;
        }

        // 方向判定问 VM：排序状态是 VM 的唯一事实，窗口不再自己记一份。
        // 树形下点列头只重排同级、不切模式，所以这里也不需要区分模式。
        vm.ToggleSort(key);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using TaskMgrLite.Diagnostics;
using TaskMgrLite.ViewModels;

namespace TaskMgrLite;

public partial class MainWindow
{
    private GridViewColumn[]? _deferredProcessColumns;
    private bool _deferredColumnsQueued;

    /// <summary>
    /// 首帧只实例化名称列，让用户先看到并操作当次采集的真实进程。
    /// 其余列保留原对象，待首个内容帧完成后补回，避免六组单元格模板阻塞首屏。
    /// </summary>
    private void PrepareDeferredProcessColumns()
    {
        if (ProcessList.View is not GridView view || view.Columns.Count <= 1)
            return;

        _deferredProcessColumns = view.Columns.Skip(1).ToArray();
        foreach (GridViewColumn column in _deferredProcessColumns)
            view.Columns.Remove(column);
    }

    private void OnProcessCellTextLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock text)
            return;

        string? path = BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path;
        if (path is "ParentPid" or "HandleCount")
            text.Foreground = (Brush)FindResource("TextMuted");
        else if (path == "CommandLine")
        {
            // 命令行沿用原来的左对齐、灰色、截断与整行 ToolTip，但不为它保留整组 DataTemplate。
            text.HorizontalAlignment = HorizontalAlignment.Left;
            text.Margin = new Thickness(0);
            text.Foreground = (Brush)FindResource("TextMuted");
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(ProcessRowViewModel.CommandLine)));
        }
    }

    internal void ScheduleDeferredProcessColumns()
    {
        if (ProcessList.Items.Count == 0 || _deferredProcessColumns is null || _deferredColumnsQueued)
            return;

        _deferredColumnsQueued = true;

        // 等名称列对应的首帧真正上屏（下一次 Rendering 之后）再补列；此前用
        // ApplicationIdle 排队会被启动期的后台回调挤到几十毫秒之后。
        EventHandler? onRendering = null;
        onRendering = (_, _) =>
        {
            CompositionTarget.Rendering -= onRendering;
            Dispatcher.BeginInvoke(new Action(CompleteDeferredProcessColumns), DispatcherPriority.Loaded);
        };
        CompositionTarget.Rendering += onRendering;
    }

    private void CompleteDeferredProcessColumns()
    {
        _deferredColumnsQueued = false;
        if (!IsLoaded || ProcessList.View is not GridView view || _deferredProcessColumns is null)
            return;

        GridViewColumn[] columns = _deferredProcessColumns;
        _deferredProcessColumns = null;
        foreach (GridViewColumn column in columns)
            view.Columns.Add(column);

        StartupProbe.Mark("columns-added");
        EventHandler? rendered = null;
        rendered = (sender, args) =>
        {
            CompositionTarget.Rendering -= rendered;
            StartupProbe.Mark("columns-frame");
        };
        CompositionTarget.Rendering += rendered;
    }
}

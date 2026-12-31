using TaskMgrLite.Core;

namespace TaskMgrLite.ViewModels;

public sealed partial class MainViewModel
{
    // 顶层视图：进程 / 网络端口 / 性能。切换只影响可见性和对应采集器的生命周期，不动进程集合。
    private MainSection _section = MainSection.Processes;
    private NetworkViewModel? _network;
    private PerformanceViewModel? _performance;

    public NetworkViewModel NetworkVM => _network ??= new NetworkViewModel(
        _dispatcher, ProcessIdentity.TryGetLiveCreateTime, ProcessIdentity.TryGetLiveIdentity,
        _settings.NetworkIntervalMs);

    public PerformanceViewModel PerformanceVM => _performance ??= new PerformanceViewModel(
        _dispatcher, _settings.PerformanceIntervalMs);

    public RelayCommand ShowProcessesCommand { get; }
    public RelayCommand ShowNetworkCommand { get; }
    public RelayCommand ShowPerformanceCommand { get; }

    public bool IsProcessView => _section == MainSection.Processes;
    public bool IsNetworkView => _section == MainSection.Network;
    public bool IsPerformanceView => _section == MainSection.Performance;

    private void ShowProcesses()
    {
        if (_section == MainSection.Processes) return;
        _section = MainSection.Processes;
        _network?.Deactivate();
        _performance?.Deactivate();
        NotifySectionChanged();
    }

    private void ShowNetwork()
    {
        if (_section == MainSection.Network) return;
        _section = MainSection.Network;
        _performance?.Deactivate();
        if (UseRealData) NetworkVM.Activate();
        else NetworkVM.ShowUnavailable("假数据模式不读取真实端口");
        NotifySectionChanged();
    }

    private void ShowPerformance()
    {
        if (_section == MainSection.Performance) return;
        _section = MainSection.Performance;
        _network?.Deactivate();
        if (UseRealData) PerformanceVM.Activate();
        else PerformanceVM.ShowUnavailable("假数据模式不读取真实性能数据");
        NotifySectionChanged();
    }

    private void NotifySectionChanged()
    {
        OnPropertyChanged(nameof(IsProcessView));
        OnPropertyChanged(nameof(IsNetworkView));
        OnPropertyChanged(nameof(IsPerformanceView));
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.App.Detail;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Vmt;

/// <summary>Extra of the VMT status page: banners shown when the VMB driver is not running or outdated.</summary>
public sealed partial class VmtDriverHintVm(VmtOutputService service) : ObservableObject, ITickable
{
    [ObservableProperty] private bool _showDriverHint;
    [ObservableProperty] private bool _showOutdatedHint;

    public string OutdatedHintText => VmtOutputService.OutdatedHintText;

    public void Tick(DetailTick tick)
    {
        if (!tick.Force && !tick.Slow) return;
        (ShowDriverHint, ShowOutdatedHint) = service.GetDriverHints();
    }
}

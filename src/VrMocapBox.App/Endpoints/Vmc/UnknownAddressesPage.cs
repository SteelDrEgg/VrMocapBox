using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VrMocapBox.App.Detail;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Endpoints.Vmc;

/// <summary>
/// VMC source page after "routing": the OSC addresses received but not recognised (diagnostics). The source keeps at most 32 distinct
/// addresses; the message count also includes malformed messages of known addresses, which are not listed.
/// </summary>
public sealed partial class UnknownAddressesPage(ISource source) : DetailPageBase
{
    public override string Key => "unknown_addresses";
    public override string Title => L.T("app.page.unknown_addresses");

    public ObservableCollection<string> Items { get; } = new();

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isEmpty = true;

    public override void Tick(DetailTick tick)
    {
        if (!tick.Force && !tick.Slow) return;
        var addrs = EndpointInfo.DescribeSource(source).UnknownAddresses;
        if (!addrs.SequenceEqual(Items))
        {
            Items.Clear();
            foreach (var a in addrs) Items.Add(a);
        }
        long messages = source.Status.UnknownAddressCount;
        IsEmpty = Items.Count == 0 && messages == 0;
        Summary = L.F("app.vmc.unknown_summary", messages, Items.Count);
    }
}

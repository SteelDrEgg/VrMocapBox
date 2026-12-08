using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;
using VrMocapBox.Osc;

namespace VrMocapBox.Adapters.Vmt.Tests;

/// <summary>Row model of <see cref="VmtOutput"/>: allocation from routes, locking, sessions, orphans, device moves.</summary>
public sealed class VmtTrackerTests : IDisposable
{
    static VmtTrackerTests() => Loc.RegisterAssembly(typeof(VmtUiLogic).Assembly);

    private readonly UdpOscReceiver _rx = new(0, loopbackOnly: true);
    private readonly ConcurrentQueue<OscMessage> _msgs = new();
    private readonly List<IDisposable> _dispose = new();
    private readonly VmtHub _hub = new();

    public VmtTrackerTests()
    {
        _rx.MessageReceived += (m, _) => _msgs.Enqueue(m);
        _rx.Start();
    }

    public void Dispose() { foreach (var d in _dispose) d.Dispose(); _rx.Dispose(); }

    private VmtOutput Make(string id = "o", string json = "{}", VmtHub? hub = null)
    {
        var o = new VmtOutput(id, id, JsonDocument.Parse(json).RootElement.Clone(), null, _rx.LocalPort, hub ?? _hub);
        _dispose.Add(o);
        o.Start();
        return o;
    }

    private static TickFrame Frame(long ticks, params string[] paths)
    {
        var f = new TrackerFrame();
        foreach (var p in paths)
            f.SetPose(p, new TrackedPose(new Vector3(1, 2, 3), new Quaternion(0.1f, 0.2f, 0.3f, 0.9f), state: TrackingState.Ok), Math.Max(1, ticks));
        return new TickFrame(f, ticks);
    }

    private static long Sec(double s) => (long)(s * Stopwatch.Frequency);

    private List<OscMessage> Drain(int expected)
    {
        var list = new List<OscMessage>();
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            while (_msgs.TryDequeue(out var m)) list.Add(m);
            if (list.Count >= expected) { Thread.Sleep(30); while (_msgs.TryDequeue(out var m)) list.Add(m); break; }
            Thread.Sleep(5);
        }
        return list;
    }

    private List<OscMessage> Quiet()
    {
        Thread.Sleep(120);
        var list = new List<OscMessage>();
        while (_msgs.TryDequeue(out var m)) list.Add(m);
        return list;
    }

    private static VmtTrackerInfo Row(VmtOutput o, int index) => o.Trackers.Single(t => t.Index == index);
    private static VmtTrackerInfo Row(VmtOutput o, string path) => o.Trackers.Single(t => t.Path == path);

    private static string Row_(int index, int type, string path, bool sending) =>
        $"{{\"index\":{index},\"type\":{type},\"serial\":\"{path}\",\"sending\":{(sending ? "true" : "false")}}}";

    // ---- settings ----

    [Fact]
    public void SettingsRoundtrip_OnlyRowsWithPathAreSaved()
    {
        var o = Make(json: $"{{\"deviceType\":7,\"trackers\":[{Row_(3, 7, "Device/A", true)},{Row_(9, 2, "Device/B", false)}]}}");
        _hub.SetRegistered("s", [(20, 1)]); // orphan -> unassigned row, must not be saved
        Assert.Contains(o.Trackers, t => t.Index == 20 && t.State == VmtRowState.Unassigned);
        var s = o.GetSettings();
        var arr = s.GetProperty("trackers").EnumerateArray().ToArray();
        Assert.Equal(2, arr.Length);
        Assert.Equal(3, arr[0].GetProperty("index").GetInt32());
        Assert.Equal(7, arr[0].GetProperty("type").GetInt32());
        Assert.Equal("Device/A", arr[0].GetProperty("serial").GetString());
        Assert.True(arr[0].GetProperty("sending").GetBoolean());
        Assert.False(arr[1].GetProperty("sending").GetBoolean());
        Assert.Equal(2, arr[1].GetProperty("type").GetInt32());
        Assert.False(s.TryGetProperty("assignments", out _));

        var hub2 = new VmtHub();
        using var o2 = new VmtOutput("o2", "o2", s, null, _rx.LocalPort, hub2);
        Assert.Equal(new[] { 3, 9 }, o2.Trackers.Select(t => t.Index).ToArray());
        Assert.True(Row(o2, 3).Sending);
        Assert.Equal(2, Row(o2, 9).Type);
    }

    [Fact]
    public void SettingsLoad_ConflictingIndexGetsFreshIndexAndWarning()
    {
        var o = Make(json: $"{{\"trackers\":[{Row_(2, 1, "Device/A", false)},{Row_(2, 1, "Device/B", false)},{Row_(99, 1, "Device/C", false)},{{\"serial\":\"\"}}]}}");
        Assert.Equal(3, o.Trackers.Count);
        Assert.Equal(2, Row(o, "Device/A").Index);
        Assert.Equal(0, Row(o, "Device/B").Index); // lowest free
        Assert.Equal(1, Row(o, "Device/C").Index);
        Assert.Contains(Loc.F("vmt.warning.index_used", "Device/B", 2), o.Status.Message);
    }

    // ---- route add / remove ----

    [Fact]
    public void RouteAdd_NewDraftRow_LowestFreeIndexSkippingHubUsedAndRegistered()
    {
        var other = Make("other", $"{{\"trackers\":[{Row_(1, 1, "Device/X", false)}]}}"); // hub-used: 1
        _hub.SetRegistered("s", [(0, 7), (3, 2)]);                                         // registered: 0 (type 7), 3 (type 2)
        var o = Make("o"); // default type 1: neither unassigned row (0 -> other) matches anyway
        o.SyncRoutedPaths(["Device/A", "Device/B"]);
        var a = Row(o, "Device/A"); var b = Row(o, "Device/B");
        Assert.Equal(2, a.Index);
        Assert.Equal(4, b.Index);
        Assert.Equal(1, a.Type);
        Assert.Equal(VmtRowState.Draft, a.State);
        Assert.False(a.Sending);
        Assert.True(a.Editable);
        Assert.DoesNotContain(other.Trackers, t => t.Path == "Device/A");
    }

    [Fact]
    public void RouteAdd_ReusesUnassignedRowOfDefaultType()
    {
        var o = Make(json: "{\"deviceType\":7}");
        _hub.SetRegistered("s", [(0, 1), (5, 7), (6, 7)]);
        Assert.Equal(3, o.Trackers.Count(t => t.State == VmtRowState.Unassigned));
        o.SyncRoutedPaths(["Device/A"]);
        var a = Row(o, "Device/A");
        Assert.Equal(5, a.Index); // lowest unassigned row of type 7
        Assert.True(a.Locked);
        Assert.Equal(VmtRowState.Disconnected, a.State);
        Assert.False(a.Sending);
        Assert.Equal(2, o.Trackers.Count(t => t.State == VmtRowState.Unassigned));
        // idempotent
        o.SyncRoutedPaths(["Device/A"]);
        Assert.Equal(3, o.Trackers.Count);
    }

    [Fact]
    public void RouteAdd_FallsBackToAnyUnassignedRowWhenNoIndexIsFree()
    {
        var o = Make();
        _hub.SetRegistered("s", Enumerable.Range(0, 58).Select(i => (i, 3)).ToArray()); // everything registered as type 3
        o.SyncRoutedPaths(["Device/A"]);               // default type 1 does not match, no free index -> any unassigned row
        Assert.Equal(0, Row(o, "Device/A").Index);
        Assert.Equal(3, Row(o, "Device/A").EffectiveType);
        Assert.Equal(57, o.Trackers.Count(t => t.State == VmtRowState.Unassigned));
    }

    [Fact]
    public void RouteRemove_RowBecomesUnassignedAndSendsDisableOnce()
    {
        var o = Make(json: $"{{\"trackers\":[{Row_(4, 1, "Device/A", true)}]}}");
        _hub.SetRegistered("s", [(4, 1)]);
        o.SyncRoutedPaths(["Device/A"]);
        o.Send(Frame(0, "Device/A"));
        Assert.Equal(1, Assert.Single(Drain(1)).GetInt(1));
        o.SyncRoutedPaths([]);
        var m = Assert.Single(Drain(1));
        Assert.Equal(4, m.GetInt(0));
        Assert.Equal(0, m.GetInt(1));
        var r = Row(o, 4);
        Assert.Equal(VmtRowState.Unassigned, r.State);
        Assert.Null(r.Path);
        Assert.False(r.Sending);
        o.SyncRoutedPaths([]);
        Assert.Empty(Quiet());
        Assert.Empty(o.GetSettings().GetProperty("trackers").EnumerateArray());
    }

    [Fact]
    public void RouteRemove_DraftRowIsDroppedAndIndexReleased()
    {
        var o = Make();
        o.SyncRoutedPaths(["Device/A"]);
        Assert.DoesNotContain(0, _hub.FreeIndices());
        o.SyncRoutedPaths([]);
        Assert.Empty(o.Trackers);
        Assert.Contains(0, _hub.FreeIndices());
    }

    // ---- send / disconnect ----

    [Fact]
    public void SendAndDisconnectMessages()
    {
        var o = Make();
        o.SyncRoutedPaths(["Device/A"]);
        Assert.False(o.SetSending(9, true));            // unknown row
        Assert.True(o.SetSending(0, true));
        Assert.Equal(VmtRowState.NoData, Row(o, 0).State);
        o.Send(Frame(0, "Device/A"));
        var m = Assert.Single(Drain(1));
        Assert.Equal(1, m.GetInt(1));
        Assert.Equal(VmtRowState.Sending, Row(o, 0).State);
        o.SetSending(0, false);
        var off = Assert.Single(Drain(1));
        Assert.Equal(0, off.GetInt(0));
        Assert.Equal(0, off.GetInt(1));
        o.Send(Frame(Sec(0.1), "Device/A"));
        Assert.Empty(Quiet());
        Assert.Equal(VmtRowState.Draft, Row(o, 0).State);
        // unassigned rows cannot send
        _hub.SetRegistered("s", [(8, 1)]);
        Assert.False(o.SetSending(8, true));
    }

    [Fact]
    public void PerRowTypeIsSent_AndLockedRowSendsRegisteredType()
    {
        var o = Make(json: $"{{\"trackers\":[{Row_(0, 2, "Device/A", true)},{Row_(1, 7, "Device/B", true)}]}}");
        o.SyncRoutedPaths(["Device/A", "Device/B"]);
        o.Send(Frame(0, "Device/A", "Device/B"));
        var l = Drain(2);
        Assert.Equal(2, l.Single(m => m.GetInt(0) == 0).GetInt(1));
        Assert.Equal(7, l.Single(m => m.GetInt(0) == 1).GetInt(1));
        // the driver says index 0 was registered as type 3: that is what the driver can do, so that is what is sent
        _hub.SetRegistered("s", [(0, 3)]);
        o.Send(Frame(Sec(0.1), "Device/A", "Device/B"));
        l = Drain(2);
        Assert.Equal(3, l.Single(m => m.GetInt(0) == 0).GetInt(1));
        var r = Row(o, 0);
        Assert.True(r.NeedsRestart);
        Assert.Equal(2, r.Type);
        Assert.Equal(Loc.F("vmt.row.restart_note", VmtUiLogic.TypeLabel(2)), VmtUiLogic.RestartNote(r));
        Assert.False(Row(o, 1).NeedsRestart);
    }

    // ---- editability ----

    [Fact]
    public void DraftIsEditable_LockedAndSendingRowsRejectEdits()
    {
        var o = Make();
        o.SyncRoutedPaths(["Device/A"]);
        Assert.True(o.TrySetType(0, 7, out _));
        Assert.Equal(7, Row(o, 0).Type);
        Assert.False(o.TrySetType(0, 4, out var err)); // not selectable
        Assert.NotNull(err);
        Assert.True(o.TrySetIndex(0, 10, out _));
        Assert.Equal(10, Row(o, 10).Index);
        Assert.Equal(7, Row(o, 10).Type);
        Assert.Contains(0, _hub.FreeIndices());
        Assert.Contains(0, o.AvailableIndices(10));
        Assert.False(o.TrySetIndex(10, 58, out _));

        // taken / registered indices are rejected
        o.SyncRoutedPaths(["Device/A", "Device/B"]);
        int b = Row(o, "Device/B").Index;
        Assert.False(o.TrySetIndex(10, b, out _));
        _hub.SetRegistered("s", [(30, 1)]);
        Assert.False(o.TrySetIndex(10, 30, out _));
        Assert.DoesNotContain(30, o.AvailableIndices(10));

        // sending (not yet locked) rows are not editable either
        o.SetSending(10, true);
        Assert.False(Row(o, 10).Editable);
        Assert.False(o.TrySetType(10, 2, out _));
        Assert.False(o.TrySetIndex(10, 11, out _));
        o.SetSending(10, false);
        Assert.True(o.TrySetType(10, 2, out _));

        // locked
        _hub.SetRegistered("s", [(10, 7)]);
        var r = Row(o, 10);
        Assert.True(r.Locked);
        Assert.False(r.Editable);
        Assert.False(o.TrySetType(10, 1, out err));
        Assert.Equal(Loc.T("vmt.error.registered_type"), err);
        Assert.False(o.TrySetIndex(10, 11, out _));
        Assert.Equal(2, Row(o, 10).Type); // untouched
    }

    // ---- session / registered ----

    [Fact]
    public void Registered_LocksRowsAndSessionChangeUnlocksAndCleansUp()
    {
        var o = Make(json: $"{{\"trackers\":[{Row_(0, 1, "Device/A", true)},{Row_(1, 7, "Device/B", false)}]}}");
        o.SyncRoutedPaths(["Device/A", "Device/B"]);
        _hub.SetRegistered("s1", [(0, 1), (1, 7), (5, 1)]);
        Assert.True(Row(o, 0).Locked);
        Assert.Equal(VmtRowState.Disconnected, Row(o, 1).State);
        Assert.Equal(VmtRowState.Unassigned, Row(o, 5).State); // orphan adopted
        Assert.True(_hub.RegistrationKnown);

        _hub.BeginSession("s2");
        Assert.Equal("s2", _hub.SessionId);
        Assert.False(_hub.RegistrationKnown);
        Assert.DoesNotContain(o.Trackers, t => t.Index == 5);      // unassigned rows removed
        Assert.Contains(5, _hub.FreeIndices());
        Assert.All(o.Trackers, t => Assert.False(t.Locked));
        Assert.Equal(VmtRowState.NoData, Row(o, 0).State);         // sending intent kept, will re-register
        Assert.Equal(VmtRowState.Draft, Row(o, 1).State);          // editable again
        Assert.True(Row(o, 1).Editable);
        // same session id again: nothing happens
        int count = _hub.SessionCount;
        _hub.BeginSession("s2");
        Assert.Equal(count, _hub.SessionCount);

        // the sending row re-registers with its own type on the next frame
        o.Send(Frame(0, "Device/A"));
        Assert.Equal(1, Assert.Single(Drain(1)).GetInt(1));
        _hub.SetRegistered("s2", [(0, 1)]);
        Assert.True(Row(o, 0).Locked);
        Assert.Equal(VmtRowState.Sending, Row(o, 0).State);
    }

    [Fact]
    public void SessionChange_SendingRowReRegistersWithRowType()
    {
        var o = Make(json: $"{{\"trackers\":[{Row_(0, 2, "Device/A", true)}]}}");
        o.SyncRoutedPaths(["Device/A"]);
        _hub.SetRegistered("s1", [(0, 7)]);
        o.Send(Frame(0, "Device/A"));
        Assert.Equal(7, Assert.Single(Drain(1)).GetInt(1)); // locked: registered type
        _hub.BeginSession("s2");
        o.Send(Frame(Sec(0.1), "Device/A"));
        Assert.Equal(2, Assert.Single(Drain(1)).GetInt(1)); // unlocked: the row's own type
        Assert.False(Row(o, 0).NeedsRestart);
    }

    [Fact]
    public void OrphanRegisteredIndices_BecomeUnassignedRowsInFirstOutputOnly()
    {
        var o1 = Make("o1");
        var o2 = Make("o2", $"{{\"trackers\":[{Row_(2, 1, "Device/B", false)}]}}");
        _hub.SetRegistered("s", [(2, 1), (3, 6), (4, 6)]);
        Assert.Equal(new[] { 3, 4 }, o1.Trackers.Select(t => t.Index).ToArray());
        Assert.All(o1.Trackers, t => { Assert.Equal(VmtRowState.Unassigned, t.State); Assert.Equal(6, t.Type); Assert.True(t.Locked); });
        Assert.Equal(new[] { 2 }, o2.Trackers.Select(t => t.Index).ToArray());
        // never double-allocated
        var o3 = Make("o3");
        o3.SyncRoutedPaths(["Device/N"]);
        Assert.Equal(0, Row(o3, "Device/N").Index);
        Assert.DoesNotContain(o3.Trackers, t => t.Index is 2 or 3 or 4);
        // o1's unassigned rows are type 6, the default is 1: a new draft row with the lowest free index
        o1.SyncRoutedPaths(["Device/Q"]);
        Assert.Equal(1, Row(o1, "Device/Q").Index);
    }

    [Fact]
    public void RegisteredReportBeforeAnyOutputExists_IsAdoptedOnSync()
    {
        _hub.SetRegistered("s", [(7, 1)]);
        var o = Make();
        Assert.Empty(o.Trackers);
        o.SyncRoutedPaths([]);
        Assert.Equal(7, Assert.Single(o.Trackers).Index);
    }

    // ---- no data ----

    [Fact]
    public void NoDataTimeoutSendsDisableButKeepsIndex()
    {
        var o = Make(json: $"{{\"timeoutSeconds\":1,\"trackers\":[{Row_(6, 1, "Device/A", true)}]}}");
        o.SyncRoutedPaths(["Device/A"]);
        o.Send(Frame(0, "Device/A"));
        Drain(1);
        o.Send(Frame(Sec(1.5)));
        var m = Assert.Single(Drain(1));
        Assert.Equal(6, m.GetInt(0));
        Assert.Equal(0, m.GetInt(1));
        var r = Row(o, 6);
        Assert.Equal(VmtRowState.NoData, r.State);
        Assert.True(r.Sending);
        Assert.Equal("Device/A", r.Path);
        Assert.DoesNotContain(6, _hub.FreeIndices());
    }

    // ---- AssignPathToRow ----

    [Fact]
    public void AssignPathToRow_SwapsDevicesBetweenRows()
    {
        var o = Make();
        o.SyncRoutedPaths(["Device/A", "Device/B"]);
        Assert.Equal(0, Row(o, "Device/A").Index);
        o.SetSending(0, true);
        Assert.True(o.AssignPathToRow(1, "Device/A"));
        Assert.Equal("Device/A", Row(o, 1).Path);
        Assert.Equal("Device/B", Row(o, 0).Path);
        Assert.True(Row(o, 1).Sending);  // the sending intent travels with the device
        Assert.False(Row(o, 0).Sending);
    }

    [Fact]
    public void AssignPathToRow_MovingIntoUnassignedRowLeavesSourceUnassignedOrDropped()
    {
        var o = Make();
        _hub.SetRegistered("s", [(5, 1)]);
        o.SyncRoutedPaths(["Device/A"]); // reuses unassigned row 5 (default type 1)
        Assert.Equal(5, Row(o, "Device/A").Index);
        o.SyncRoutedPaths(["Device/A", "Device/B"]);
        int b = Row(o, "Device/B").Index; // a fresh draft row
        Assert.NotEqual(5, b);
        // user picks Device/B in the (now) row 5, which had Device/A: swap
        Assert.True(o.AssignPathToRow(5, "Device/B"));
        Assert.Equal("Device/B", Row(o, 5).Path);
        Assert.Equal("Device/A", Row(o, b).Path);
        // unassign row 5 explicitly (the route removal is the caller's business): locked row stays, as 未分配
        Assert.True(o.AssignPathToRow(5, null));
        Assert.Equal(VmtRowState.Unassigned, Row(o, 5).State);
        // move Device/A (draft row b) into the unassigned row 5: the draft source row disappears
        Assert.True(o.AssignPathToRow(5, "Device/A"));
        Assert.Equal("Device/A", Row(o, 5).Path);
        Assert.DoesNotContain(o.Trackers, t => t.Index == b);
        Assert.Contains(b, _hub.FreeIndices());
        Assert.False(o.AssignPathToRow(5, ""));
    }

    [Fact]
    public void AssignPathToRow_UnroutedDisplacedDeviceGetsANewRow()
    {
        var o = Make();
        o.SyncRoutedPaths(["Device/A"]);
        Assert.True(o.AssignPathToRow(0, "Device/C")); // caller routed C itself; A was displaced but stays routed
        Assert.Equal("Device/C", Row(o, 0).Path);
        Assert.Equal(1, o.Trackers.Single(t => t.Path == "Device/A").Index);
    }

    [Fact]
    public void DisposeReleasesIndices()
    {
        var o = Make("tmp");
        o.SyncRoutedPaths(["Device/A"]);
        Assert.DoesNotContain(0, _hub.FreeIndices());
        o.Dispose();
        Assert.Contains(0, _hub.FreeIndices());
    }
}

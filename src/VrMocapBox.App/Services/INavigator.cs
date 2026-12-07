namespace VrMocapBox.App.Services;

/// <summary>Where a hint button leads. Buttons only name a target; the shell knows how to open it.</summary>
public enum NavigationTarget
{
    /// <summary>The SteamVR settings dialog (driver install / update, headless mode).</summary>
    SteamVrSettings,
    /// <summary>Starts SteamVR through Steam.</summary>
    StartSteamVr,
    /// <summary>The one-click "allow this app through the Windows Firewall" flow (confirmation, UAC, re-check).</summary>
    FirewallAllow,
    /// <summary>Tools / Windows Firewall: checks now and shows the result.</summary>
    FirewallCheck,
    /// <summary>The firewall page of Windows Security.</summary>
    FirewallSettings,
}

/// <summary>Opens a <see cref="NavigationTarget"/>. Implemented by the shell (<c>AppNavigator</c>).</summary>
public interface INavigator
{
    Task NavigateAsync(NavigationTarget target);

    /// <summary>Opens the receivers (<paramref name="receivers"/> = true) or transmitters window, selecting <paramref name="selectId"/> when given.</summary>
    void ShowTransceivers(bool receivers, string? selectId = null);
}

/// <summary>Navigator that does nothing (screenshots, headless runs).</summary>
public sealed class NoNavigator : INavigator
{
    public Task NavigateAsync(NavigationTarget target) => Task.CompletedTask;
    public void ShowTransceivers(bool receivers, string? selectId = null) { }
}

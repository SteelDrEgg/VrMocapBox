using VrMocapBox.App.Dialogs;
using VrMocapBox.App.Shell;
using VrMocapBox.App.Transceivers;

namespace VrMocapBox.App.Services;

public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message);
    Task MessageAsync(string title, string message);
    /// <summary>Shows the conflict dialog; returns true if the user chose an action (see <see cref="ConflictVm.Result"/>).</summary>
    Task<bool> ResolveConflictsAsync(ConflictVm conflict);
    Task<string?> PickOpenFileAsync();
    Task<string?> PickSaveFileAsync(string? suggestedName);
    Task ShowSteamVrSettingsAsync(SteamVrSettingsVm vm);
    /// <summary>Shows the receivers / transmitters window (modeless; an already open window of the same kind is brought forward).</summary>
    void ShowTransceivers(TransceiversVm vm);
    /// <summary>Shows the add window (modal); returns the kind the user clicked, or null when closed without choosing.</summary>
    Task<AddKindVm?> PickEndpointKindAsync(AddEndpointVm vm);
}

/// <summary>
/// Dialog service for smoke tests and headless runs: every confirmation is accepted, messages are recorded, nothing opens a window.
/// </summary>
public sealed class AutoDialogService : IDialogService
{
    /// <summary>Titles of the confirmations that were asked (and accepted).</summary>
    public List<string> Confirmations { get; } = new();
    /// <summary>Titles of the messages that were shown.</summary>
    public List<string> Messages { get; } = new();

    public Task<bool> ConfirmAsync(string title, string message) { Confirmations.Add(title); return Task.FromResult(true); }
    public Task MessageAsync(string title, string message) { Messages.Add(title); return Task.CompletedTask; }
    public Task<bool> ResolveConflictsAsync(ConflictVm conflict) => Task.FromResult(false);
    public Task<string?> PickOpenFileAsync() => Task.FromResult<string?>(null);
    public Task<string?> PickSaveFileAsync(string? suggestedName) => Task.FromResult<string?>(null);
    public Task ShowSteamVrSettingsAsync(SteamVrSettingsVm vm) => Task.CompletedTask;
    /// <summary>The windows that were asked for (receivers = true).</summary>
    public List<bool> Transceivers { get; } = new();
    public void ShowTransceivers(TransceiversVm vm) => Transceivers.Add(vm.IsReceiver);
    /// <summary>The add windows that were asked for (sources = true); nothing is chosen.</summary>
    public List<AddEndpointVm> AddWindows { get; } = new();
    public Task<AddKindVm?> PickEndpointKindAsync(AddEndpointVm vm) { AddWindows.Add(vm); return Task.FromResult<AddKindVm?>(null); }
}

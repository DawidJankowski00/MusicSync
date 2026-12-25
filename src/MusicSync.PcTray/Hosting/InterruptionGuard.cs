using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.Hosting;

/// <summary>What is about to stop the server.</summary>
public enum InterruptionReason
{
    /// <summary>"Restart server" in the tray menu.</summary>
    Restart,

    /// <summary>Saved settings that need a restart.</summary>
    SettingsSaved,

    /// <summary>Installing an app update.</summary>
    Update
}

/// <summary>Asks the user a yes/no question (a message box in the app, an answer in tests).</summary>
public interface IInterruptionPrompt
{
    bool Ask(string text);
}

/// <summary>
/// Stopping the server ends the downloads in progress and forgets the waiting ones, so with any of them the user decides.
/// </summary>
public sealed class InterruptionGuard(Func<int> activeJobs, IInterruptionPrompt prompt)
{
    private readonly Func<int> _activeJobs = activeJobs ?? throw new ArgumentNullException(nameof(activeJobs));
    private readonly IInterruptionPrompt _prompt = prompt ?? throw new ArgumentNullException(nameof(prompt));

    public bool HasActiveJobs => _activeJobs() > 0;

    /// <summary>True when nothing is downloading, or when the user agreed to interrupt it.</summary>
    public bool MayInterrupt(InterruptionReason reason)
    {
        var count = _activeJobs();
        return count <= 0 || _prompt.Ask(TrayStrings.Format(
            reason switch
            {
                InterruptionReason.SettingsSaved => "Interrupt_SettingsSaved",
                InterruptionReason.Update => "Interrupt_Update",
                _ => "Interrupt_Restart"
            },
            count));
    }

    /// <summary>Restarts the server unless the user refuses; false when nothing was restarted.</summary>
    public async Task<bool> RestartAsync(ServerHostController controller, InterruptionReason reason)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (!MayInterrupt(reason))
        {
            if (reason == InterruptionReason.SettingsSaved)
            {
                // Remembered, so that the next Save offers the restart again even without another change.
                controller.PostponeRestart();
            }

            return false;
        }

        await controller.RestartAsync().ConfigureAwait(false);
        return true;
    }
}

/// <summary>The question as a message box on the UI thread; "No" is the default button.</summary>
internal sealed class MessageBoxInterruptionPrompt : IInterruptionPrompt, IDisposable
{
    private readonly Control _ui = new();

    /// <summary>Must be created on the UI thread.</summary>
    public MessageBoxInterruptionPrompt() => _ = _ui.Handle;

    public bool Ask(string text) => _ui.InvokeRequired ? _ui.Invoke(() => Show(text)) : Show(text);

    public void Dispose() => _ui.Dispose();

    private static bool Show(string text)
    {
        // The tray has no window of its own; without a topmost owner the question could open behind other windows.
        using var fallbackOwner = new Form { TopMost = true };
        return MessageBox.Show(
            Form.ActiveForm ?? fallbackOwner,
            text,
            TrayStrings.Get("AppName"),
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }
}

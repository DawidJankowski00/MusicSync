using MusicSync.PcTray.Hosting;
using MusicSync.PcTray.Resources;

namespace MusicSync.PcTray.ViewModels;

/// <summary>After the port was changed: the Windows Firewall rule must follow it, or phones cannot connect.</summary>
public sealed partial class ConfigurationViewModel
{
    private bool _firewallNotUpdated;

    /// <summary>Null when the firewall is not managed (tests of other parts).</summary>
    public FirewallPortUpdater? Firewall { get; init; }

    /// <summary>Phones may not connect, and what to do about it; null when there is nothing to say.</summary>
    public string? FirewallWarning { get; private set; }

    /// <summary>The port in the settings file; null when it cannot be read.</summary>
    public int? ReadSavedPort()
    {
        try
        {
            return _settingsStore.Load().Port;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// After a successful save: the port for which the firewall rule should be updated, or null when nothing is needed.
    /// A computer without a rule of this program is left alone unless the port has changed.
    /// </summary>
    public int? GetFirewallPortToOffer(int? portBefore)
    {
        if (Firewall is null || ReadSavedPort() is not { } port)
        {
            return null;
        }

        var state = Firewall.GetState(port);
        var offer = state != FirewallPortState.Open &&
                    (state == FirewallPortState.OtherPort || portBefore != port || _firewallNotUpdated);
        if (!offer)
        {
            SetFirewallWarning(null);
        }

        return offer ? port : null;
    }

    /// <summary>Shows the administrator prompt and updates the rule; true when phones can connect.</summary>
    public async Task<bool> UpdateFirewallAsync(int port)
    {
        var firewall = Firewall ?? throw new InvalidOperationException("The firewall is not managed.");
        var status = await Task.Run(() => firewall.Update(port));
        SetFirewallWarning(status switch
        {
            FirewallUpdateStatus.Updated => null,
            FirewallUpdateStatus.Declined => TrayStrings.Format("Vm_FirewallDeclined", port),
            _ => TrayStrings.Format("Vm_FirewallFailed", port)
        });
        return status == FirewallUpdateStatus.Updated;
    }

    /// <summary>The user did not want to update the rule.</summary>
    public void DeclineFirewallUpdate(int port) => SetFirewallWarning(TrayStrings.Format("Vm_FirewallDeclined", port));

    private void SetFirewallWarning(string? warning)
    {
        _firewallNotUpdated = warning is not null;
        if (FirewallWarning != warning)
        {
            FirewallWarning = warning;
            NotifyChanged();
        }
    }
}

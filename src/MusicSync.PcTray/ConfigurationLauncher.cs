namespace MusicSync.PcTray;

/// <summary>Opens the PC server configuration window from the tray menu or on missing key.</summary>
public interface IConfigurationLauncher
{
    /// <summary>Shows configuration UI. Returns true if the user saved changes and the server needs restarting.</summary>
    bool Show(IWin32Window? owner);
}

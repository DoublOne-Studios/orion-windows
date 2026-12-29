namespace Orion
{
    public enum UpdateState
    {
        Checking,
        Downloading,
        Ready,
        UpToDate,
        NotInstalled,
        Failed,
    }

    /// <summary>
    /// Where an update check stands, and what the "Check for updates" dialog
    /// says about it. <paramref name="Version"/> is the new version while
    /// downloading or ready, and the running one when up to date.
    /// </summary>
    public sealed record UpdateCheck(UpdateState State, string Version = "", int Percent = 0)
    {
        public string Message => State switch
        {
            UpdateState.Checking => "Checking for updates\u2026",
            UpdateState.Downloading when Percent > 0 => $"Downloading version {Version} ({Percent}%). You can close this and keep browsing.",
            UpdateState.Downloading => $"Downloading version {Version}. You can close this and keep browsing.",
            UpdateState.Ready => $"Version {Version} is ready. It will be installed when you close Orion.",
            UpdateState.UpToDate => Version.Length > 0
                ? $"You have the latest version ({Version})."
                : "You have the latest version.",
            UpdateState.NotInstalled => "This copy of Orion can't update itself. You'll find new versions at github.com/DoublOne-Studios/orion-windows/releases.",
            _ => "Couldn't check for updates. Check your internet connection and try again.",
        };
    }
}

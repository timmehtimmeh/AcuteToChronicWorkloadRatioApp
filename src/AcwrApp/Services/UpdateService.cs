using System.Reflection;
using Velopack;
using Velopack.Sources;

namespace AcwrApp.Services;

/// <summary>
/// Checks GitHub Releases for a newer version and installs it (Velopack). Only works in a copy installed from a
/// release; when running from Visual Studio or <c>dotnet run</c> there's nothing to update.
/// </summary>
public sealed class UpdateService
{
    public const string RepoUrl = "https://github.com/timmehtimmeh/AcuteToChronicWorkloadRatioApp";
    public const string ReleasesUrl = RepoUrl + "/releases";

    private readonly UpdateManager? _manager;

    public UpdateService()
    {
        try
        {
            _manager = new UpdateManager(new GithubSource(RepoUrl, accessToken: null, prerelease: false, downloader: null), null, null);
        }
        catch
        {
            _manager = null;
        }
    }

    /// <summary>True when the app was installed from a release (so it can update itself).</summary>
    public bool IsInstalled => _manager?.IsInstalled == true;

    public string CurrentVersion =>
        _manager?.IsInstalled == true && _manager.CurrentVersion is { } v ? v.ToString()
        : (Assembly.GetEntryAssembly()?.GetName().Version is { } a ? $"{a.Major}.{a.Minor}.{a.Build}" : "dev");

    /// <summary>The newer release, or null if this is the latest (or the app isn't installed).</summary>
    public async Task<UpdateInfo?> CheckAsync()
    {
        if (_manager is not { IsInstalled: true }) return null;
        return await _manager.CheckForUpdatesAsync();
    }

    public Task DownloadAsync(UpdateInfo update, Action<int> progress, CancellationToken ct) =>
        _manager!.DownloadUpdatesAsync(update, progress, ct);

    /// <summary>Closes the app, installs the update and starts the new version.</summary>
    public void InstallAndRestart(UpdateInfo update) => _manager!.ApplyUpdatesAndRestart(update.TargetFullRelease, null);

    /// <summary>Installs the update once the app exits (and starts it again afterwards).</summary>
    public void InstallOnExit(UpdateInfo update) =>
        _manager!.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: true, restart: false, restartArgs: null);

    public static string ReleasePage(string version) => $"{ReleasesUrl}/tag/v{version}";
}

using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace BeharDB.App.Services;

/// <summary>Finds, downloads and installs new versions of BeharDB.</summary>
public interface IAppUpdater
{
    /// <summary>False when BeharDB runs from a build rather than from an installation, which cannot update itself.</summary>
    bool IsInstalled { get; }

    /// <summary>The version that runs, as text.</summary>
    string CurrentVersion { get; }

    /// <summary>The newest version there is, or null when this one is the newest.</summary>
    Task<string?> CheckAsync(CancellationToken ct = default);

    /// <summary>Downloads the version the last check found. It is installed by a restart, or the next time BeharDB starts.</summary>
    Task DownloadAsync(CancellationToken ct = default);

    /// <summary>Closes BeharDB, installs the downloaded version and starts it again.</summary>
    void ApplyAndRestart();
}

/// <summary>
/// Updates from the releases of the GitHub repository, as built by the release workflow.
/// The repository is public, so no token is needed to read them.
/// </summary>
public sealed class VelopackUpdater(string repositoryUrl) : IAppUpdater
{
    private readonly UpdateManager _manager = new(new GithubSource(repositoryUrl, accessToken: null, prerelease: false));
    private UpdateInfo? _update;

    public bool IsInstalled => _manager.IsInstalled;

    public string CurrentVersion => _manager.CurrentVersion?.ToString() ?? AssemblyVersion.Text;

    public async Task<string?> CheckAsync(CancellationToken ct = default)
    {
        _update = await _manager.CheckForUpdatesAsync();
        return _update?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(CancellationToken ct = default) =>
        _update is null
            ? throw new InvalidOperationException("Check for updates first.")
            : _manager.DownloadUpdatesAsync(_update, progress: null, ct);

    public void ApplyAndRestart()
    {
        if (_update is not null)
        {
            _manager.ApplyUpdatesAndRestart(_update.TargetFullRelease);
        }
    }
}

/// <summary>For a build that is not installed, such as one run from the source: it never finds an update.</summary>
public sealed class NoAppUpdater : IAppUpdater
{
    public bool IsInstalled => false;

    public string CurrentVersion => AssemblyVersion.Text;

    public Task<string?> CheckAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);

    public Task DownloadAsync(CancellationToken ct = default) => Task.CompletedTask;

    public void ApplyAndRestart()
    {
    }
}

internal static class AssemblyVersion
{
    /// <summary>The version the build was given, without the source revision that .NET appends.</summary>
    public static string Text { get; } =
        (typeof(AssemblyVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
            .Split('+')[0];
}

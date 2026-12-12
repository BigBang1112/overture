namespace Overture.Desktop.Updates;

/// <summary>Finds, downloads, and installs new releases of an installed copy of Overture.</summary>
internal interface IAppUpdates
{
    /// <summary>The version installed, such as 0.2.0.</summary>
    string InstalledVersion { get; }

    /// <summary>The version downloaded and waiting to be installed, or null when there is none.</summary>
    string? ReadyVersion { get; }

    /// <summary>Looks for a newer release; returns its version, or null when this copy is the latest.</summary>
    Task<string?> FindAsync(CancellationToken cancellationToken);

    /// <summary>Downloads the release <see cref="FindAsync"/> found last, so it becomes <see cref="ReadyVersion"/>.</summary>
    Task DownloadAsync(CancellationToken cancellationToken);

    /// <summary>Starts the installer, which waits for this app to exit, installs the ready version, and can start it.</summary>
    void InstallAfterExit(bool restart);
}

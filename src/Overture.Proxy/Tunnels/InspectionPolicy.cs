using System.Security.Cryptography;
using Overture.Contracts.Ipc.Events;
using Overture.Proxy.Transport;

namespace Overture.Proxy.Tunnels;

/// <summary>Decides which tunnels are decrypted, and manages the certificate authority that makes it possible.</summary>
/// <param name="directory">Where the certificate authority is kept.</param>
internal sealed class InspectionPolicy(ILogger<InspectionPolicy> logger, string directory) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly string _directory = directory;

    /// <summary>Deleted authorities, which tunnels opened before the delete may still use until the proxy stops.</summary>
    private readonly List<CertificateAuthority> _deleted = [];

    private volatile InspectionSnapshot _snapshot = new(false, null, [], []);

    public InspectionSnapshot Current => _snapshot;

    public static IReadOnlyList<string> NormalizeHosts(IEnumerable<string> hosts)
    {
        return hosts
            .Select(HostPatterns.Normalize)
            .Where(host => host.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Normalizes exact host names and drops wildcards, which would accept invalid certificates too widely.</summary>
    public static IReadOnlyList<string> NormalizeExactHosts(IEnumerable<string> hosts)
    {
        return NormalizeHosts(hosts.Where(host => !host.Contains('*')));
    }

    public static bool IsExcluded(IReadOnlyList<string> patterns, string host)
    {
        return patterns.Any(pattern => HostPatterns.Matches(pattern, host));
    }

    /// <summary>Loads an existing authority at startup, without creating one or enabling inspection.</summary>
    public InspectionChanged Initialize()
    {
        lock (_gate)
        {
            string? error = null;
            try
            {
                _snapshot = _snapshot with { Authority = CertificateAuthority.Load(_directory) };
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                error = Fail(exception);
            }

            return Describe(error);
        }
    }

    public InspectionChanged Configure(
        bool enabled, IReadOnlyList<string> excludedHosts, IReadOnlyList<string> invalidCertificateHosts)
    {
        lock (_gate)
        {
            var hosts = NormalizeHosts(excludedHosts);
            _snapshot = _snapshot with
            {
                ExcludedHosts = hosts,
                InvalidCertificateHosts = NormalizeExactHosts(invalidCertificateHosts)
            };

            if (!enabled)
            {
                _snapshot = _snapshot with { Enabled = false };
                ProxyLog.InspectionChanged(logger, "disabled", hosts.Count);
                return Describe(null);
            }

            if (!TryEnsureAuthority(out var authority, out var error))
            {
                _snapshot = _snapshot with { Enabled = false };
                return Describe(error);
            }

            _snapshot = _snapshot with { Enabled = true, Authority = authority };
            ProxyLog.InspectionChanged(logger, "enabled", hosts.Count);
            return Describe(null);
        }
    }

    public InspectionChanged Prepare()
    {
        lock (_gate)
        {
            TryEnsureAuthority(out _, out var error);
            return Describe(error);
        }
    }

    public InspectionChanged Delete()
    {
        lock (_gate)
        {
            var authority = _snapshot.Authority;
            if (authority is not null)
            {
                _deleted.Add(authority);
            }

            _snapshot = _snapshot with { Enabled = false, Authority = null };
            string? error = null;
            try
            {
                CertificateAuthority.Delete(_directory);
                ProxyLog.AuthorityDeleted(logger);
            }
            catch (Exception exception) when (IsStorageFailure(exception))
            {
                error = Fail(exception);
            }

            return Describe(error);
        }
    }

    /// <summary>Releases the authorities, which on Windows removes their host certificates' keys from the profile.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _snapshot.Authority?.Dispose();
            foreach (var authority in _deleted)
            {
                authority.Dispose();
            }

            _deleted.Clear();
        }
    }

    private static bool IsStorageFailure(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException or CryptographicException;
    }

    private bool TryEnsureAuthority(out CertificateAuthority? authority, out string? error)
    {
        error = null;
        authority = _snapshot.Authority;
        if (authority is not null)
        {
            return true;
        }

        try
        {
            authority = CertificateAuthority.Load(_directory);
            if (authority is null)
            {
                authority = CertificateAuthority.Create(_directory);
                ProxyLog.AuthorityCreated(logger);
            }

            _snapshot = _snapshot with { Authority = authority };
            return true;
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            error = Fail(exception);
            return false;
        }
    }

    private string Fail(Exception exception)
    {
        ProxyLog.AuthorityStorageFailed(logger, exception.GetType().FullName);
        return "Overture could not read or write its certificate files. See the log folder for details.";
    }

    private InspectionChanged Describe(string? error)
    {
        var snapshot = _snapshot;
        return new InspectionChanged(
            snapshot.Enabled, snapshot.ExcludedHosts, snapshot.InvalidCertificateHosts, snapshot.Authority?.Info, error);
    }
}

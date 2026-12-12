using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Inspection;

/// <summary>
/// HTTPS inspection state and its one-time setup: creating Overture's certificate authority, getting it trusted,
/// and remembering the choice so later runs inspect without asking again.
/// </summary>
internal sealed class InspectionViewModel : INotifyPropertyChanged
{
    public const string TunneledText = "Off · HTTPS is tunneled without decryption";

    private static readonly string[] DerivedProperties =
    [
        nameof(StatusText),
        nameof(ToolbarText),
        nameof(ShowSetupOffer),
        nameof(HasAuthority),
        nameof(NeedsSetup),
        nameof(CanAct),
        nameof(ToggleText),
        nameof(TrustText),
        nameof(ShowTrustButton),
        nameof(TrustInstructions),
        nameof(ShowTrustInstructions),
        nameof(RemovalInstructions),
        nameof(OtherClientsText),
        nameof(Subject),
        nameof(Fingerprint),
        nameof(ExpiresText),
        nameof(CertificatePath)
    ];

    private readonly SettingsStore _store;
    private readonly ICertificateTrust _trust;
    private readonly ILogger _logger;
    private Func<ProxyCommand, CancellationToken, Task>? _send;
    private CancellationToken _cancellation;
    private bool _initialized;
    private bool _offeredSetup;
    private bool _setUpRequested;
    private bool _isEnabled;
    private bool _isAvailable;
    private bool _isBusy;
    private bool _showSetupOffer;
    private bool? _isTrusted;
    private CertificateAuthorityInfo? _authority;

    public InspectionViewModel(SettingsStore store, ICertificateTrust trust, ILogger logger, Action? openCertificateFolder = null)
    {
        _store = store;
        _trust = trust;
        _logger = logger;
        ExcludedHostsText = string.Join('\n', store.Current.ExcludedHosts);
        SetUpCommand = new UiCommand(() => SetUpAsync().Forget(_logger));
        DismissSetupCommand = new UiCommand(DismissSetup);
        ToggleCommand = new UiCommand(() => SetEnabledAsync(!IsEnabled).Forget(_logger));
        TrustCommand = new UiCommand(() => TrustAsync().Forget(_logger));
        CheckTrustCommand = new UiCommand(() => CheckTrustAsync().Forget(_logger));
        SaveExclusionsCommand = new UiCommand(() => SaveExclusionsAsync().Forget(_logger));
        RemoveCommand = new UiCommand(() => RemoveAsync().Forget(_logger));
        OpenCertificateFolderCommand = openCertificateFolder is null ? null : new UiCommand(openCertificateFolder);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsEnabled => _isEnabled;

    public bool? IsTrusted => _isTrusted;

    public CertificateAuthorityInfo? Authority => _authority;

    public bool ShowSetupOffer => _showSetupOffer && NeedsSetup;

    public ICommand SetUpCommand { get; }
    public ICommand DismissSetupCommand { get; }
    public ICommand ToggleCommand { get; }
    public ICommand TrustCommand { get; }
    public ICommand CheckTrustCommand { get; }
    public ICommand SaveExclusionsCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand? OpenCertificateFolderCommand { get; }

    public string? Message
    {
        get;
        private set => SetField(ref field, value);
    }

    public string ExcludedHostsText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    }

    public string StatusText => (_isAvailable, _isEnabled, _isTrusted) switch
    {
        (false, _, _) or (_, false, _) => TunneledText,
        (_, _, false) => "On · this system does not trust the certificate",
        _ => "On"
    };

    public string ToolbarText => (_isAvailable, _isEnabled, _isTrusted) switch
    {
        (false, _, _) => "HTTPS unavailable",
        (_, false, _) when ShowSetupOffer => "Set up HTTPS · tunneled",
        (_, false, _) => "HTTPS: Tunneled",
        (_, _, false) => "HTTPS: On · untrusted",
        _ => "HTTPS: Inspecting"
    };

    public bool HasAuthority => _authority is not null;

    public bool NeedsSetup => _authority is null;

    /// <summary>Whether the proxy is ready for inspection commands and none is in flight.</summary>
    public bool CanAct => _isAvailable && !_isBusy;

    public bool CanChangeTrust => _trust.CanChangeTrust;

    public string SetUpButtonText => CanChangeTrust ? "Create and trust certificate" : "Create certificate";

    public string ToggleText => _isEnabled ? "Turn off inspection" : "Turn on inspection";

    public string TrustText => _isTrusted switch
    {
        true => "Trusted by this system",
        false => "Not trusted by this system",
        null => "Checking trust…"
    };

    public bool ShowTrustButton => CanChangeTrust && _isTrusted == false;

    public string? TrustInstructions => _authority is { } authority ? Inspection.TrustInstructions.ForTrust(authority) : null;

    public bool ShowTrustInstructions => _isTrusted != true;

    public string? RemovalInstructions =>
        _authority is { } authority ? Inspection.TrustInstructions.ForRemoval(authority) : null;

    public string? OtherClientsText => _authority is { } authority ? Inspection.TrustInstructions.OtherClients(authority) : null;

    public string? Subject => _authority?.Subject;

    public string? Fingerprint => _authority?.Sha256Fingerprint;

    public string? ExpiresText => _authority?.NotAfter.ToLocalTime().ToString("D", CultureInfo.CurrentCulture);

    public string? CertificatePath => _authority?.CertificatePath;

    /// <summary>Gives the view model a running proxy to send commands to.</summary>
    public void Connect(Func<ProxyCommand, CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        _send = send;
        _cancellation = cancellationToken;
    }

    public void Disconnect()
    {
        _send = null;
        _initialized = false;
        _setUpRequested = false;
        _isAvailable = false;
        _isBusy = false;
        Changed();
    }

    /// <summary>Applies the proxy's inspection state, and on the first report restores the saved choice.</summary>
    public async Task ApplyAsync(InspectionChanged changed)
    {
        var authorityChanged = _authority?.Thumbprint != changed.Authority?.Thumbprint;
        _isEnabled = changed.Enabled;
        _authority = changed.Authority;
        _isBusy = false;
        if (authorityChanged)
        {
            _isTrusted = null;
        }

        if (changed.Error is { } error)
        {
            Message = error;
            SetSetupOffer(true);
        }

        if (!_initialized)
        {
            _initialized = true;
            _isAvailable = true;
            Changed();
            await RestoreAsync(changed);
            return;
        }

        Changed();
        _store.Update(settings => settings with { InspectionEnabled = changed.Enabled, ExcludedHosts = changed.ExcludedHosts });
        ExcludedHostsText = string.Join('\n', changed.ExcludedHosts);

        if (_setUpRequested)
        {
            _setUpRequested = false;
            if (changed.Authority is { } created)
            {
                await CompleteSetUpAsync(created);
                return;
            }
        }

        if (authorityChanged)
        {
            await RefreshTrustAsync();
        }
    }

    public async Task SetUpAsync()
    {
        Message = "Creating Overture's certificate…";
        _setUpRequested = await SendAsync(new PrepareCertificateAuthority());
    }

    public void DismissSetup()
    {
        SetSetupOffer(false);
        _store.Update(settings => settings with { InspectionSetupDismissed = true });
    }

    public async Task SetEnabledAsync(bool enabled)
    {
        if (!await SendAsync(new ConfigureInspection(enabled, ParseHosts(ExcludedHostsText))))
        {
            return;
        }

        Message = enabled && _isTrusted == false
            ? "HTTPS inspection is on, but this system does not trust Overture's certificate yet. Clients that " +
              "use the system's certificates will fail to connect until you trust it."
            : null;
    }

    public async Task SaveExclusionsAsync()
    {
        if (await SendAsync(new ConfigureInspection(_isEnabled, ParseHosts(ExcludedHostsText))))
        {
            Message = "Exclusions saved. Excluded hosts are tunneled without decryption.";
        }
    }

    public async Task TrustAsync()
    {
        if (_authority is not { } authority)
        {
            return;
        }

        Message = "Confirm the system prompt to trust Overture's certificate.";
        var trusted = await _trust.TrustAsync(authority, _cancellation);
        await RefreshTrustAsync();
        Message = trusted && _isTrusted == true
            ? "This system now trusts Overture's certificate. Clients that were already running may need a restart."
            : "The certificate was not trusted. You can try again, or follow the steps below.";
    }

    public async Task CheckTrustAsync()
    {
        await RefreshTrustAsync();
        Message = _isTrusted == true
            ? "This system trusts Overture's certificate."
            : "This system does not trust Overture's certificate yet.";
    }

    /// <summary>Stops trusting the authority where Overture can, then deletes its files.</summary>
    public async Task RemoveAsync()
    {
        if (_authority is not { } authority)
        {
            return;
        }

        var removal = Inspection.TrustInstructions.ForRemoval(authority);
        if (CanChangeTrust)
        {
            Message = "Confirm the system prompt to stop trusting Overture's certificate.";
            if (!await _trust.RemoveTrustAsync(authority, _cancellation))
            {
                Message = "The certificate is still trusted, so it was not removed. " + removal;
                return;
            }
        }

        var stillTrusted = await _trust.IsTrustedAsync(authority, _cancellation);
        if (await SendAsync(new DeleteCertificateAuthority()))
        {
            Message = stillTrusted
                ? "Overture's certificate files were removed, and HTTPS inspection is off. " + removal
                : "Overture's certificate was removed, and HTTPS inspection is off.";
        }
    }

    private static IReadOnlyList<string> ParseHosts(string text)
    {
        return text.Split(['\n', '\r', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Applies the saved choice to a newly started proxy, which begins with inspection off.</summary>
    private async Task RestoreAsync(InspectionChanged changed)
    {
        var settings = _store.Current;
        var enable = settings.InspectionEnabled && changed.Authority is not null;
        if (settings.InspectionEnabled && changed.Authority is null)
        {
            Message = "Overture's certificate is missing, so HTTPS inspection is off. Set it up again to inspect HTTPS.";
            SetSetupOffer(true);
            _store.Update(current => current with { InspectionEnabled = false });
        }
        else if (changed.Authority is null && !settings.InspectionSetupDismissed && !_offeredSetup)
        {
            // First run: offer the one-time setup next to the capture list, once per session.
            SetSetupOffer(true);
        }

        _offeredSetup = true;
        if (enable || settings.ExcludedHosts.Count > 0)
        {
            await SendAsync(new ConfigureInspection(enable, settings.ExcludedHosts));
        }

        await RefreshTrustAsync();
    }

    private void SetSetupOffer(bool show)
    {
        if (SetField(ref _showSetupOffer, show, nameof(ShowSetupOffer)))
        {
            Notify(nameof(ToolbarText));
        }
    }

    private async Task CompleteSetUpAsync(CertificateAuthorityInfo authority)
    {
        if (!CanChangeTrust)
        {
            await RefreshTrustAsync();
            Message = _isTrusted == true
                ? "Certificate created, and this system already trusts it. Turn on inspection to start."
                : "Certificate created. Trust it using the steps below, then turn on inspection.";
            return;
        }

        Message = "Confirm the system prompt to trust Overture's certificate.";
        var trusted = await _trust.TrustAsync(authority, _cancellation);
        await RefreshTrustAsync();
        if (!trusted || _isTrusted != true)
        {
            Message = "The certificate was not trusted, so HTTPS inspection stays off. Select Trust certificate " +
                "to try again, or follow the steps below.";
            return;
        }

        if (await SendAsync(new ConfigureInspection(true, ParseHosts(ExcludedHostsText))))
        {
            Message = "HTTPS inspection is on. Clients that were already running may need a restart to trust it.";
        }
    }

    private async Task RefreshTrustAsync()
    {
        var authority = _authority;
        var trusted = authority is null ? (bool?)null : await _trust.IsTrustedAsync(authority, _cancellation);
        if (ReferenceEquals(authority, _authority))
        {
            _isTrusted = trusted;
            Changed();
        }
    }

    /// <summary>Sends a command whose answer arrives as <see cref="InspectionChanged"/>.</summary>
    private async Task<bool> SendAsync(ProxyCommand command)
    {
        if (_send is not { } send || !_isAvailable)
        {
            Message = "The proxy is not running.";
            return false;
        }

        _isBusy = true;
        Changed();
        try
        {
            await send(command, _cancellation);
            return true;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            DesktopLog.ProxyChannelFailed(_logger, exception.GetType().FullName);
            _isBusy = false;
            Changed();
            Message = "The proxy is not running.";
            return false;
        }
    }

    private void Changed()
    {
        Notify(DerivedProperties);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Notify(property);
        return true;
    }

    private void Notify(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }
}

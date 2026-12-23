using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Desktop.Proxy;
using Overture.Desktop.Settings;

namespace Overture.Desktop.Inspection;

/// <summary>
/// HTTPS inspection state and its one-time setup: creating Overture's certificate authority, getting it trusted,
/// and remembering the choice so later runs inspect without asking again.
/// </summary>
internal sealed class InspectionViewModel : INotifyPropertyChanged
{
    public const string TunneledText = "Off · HTTPS stays encrypted";

    private const string RestartClientsHint = "Restart clients if they still reject the certificate.";

    private static readonly TimeSpan TrustCheckTimeout = TimeSpan.FromSeconds(5);

    private static readonly string[] DerivedProperties =
    [
        nameof(StatusText),
        nameof(ToolbarText),
        nameof(ShowSetupOffer),
        nameof(HasAuthority),
        nameof(NeedsSetup),
        nameof(CanAct),
        nameof(CanCheckTrust),
        nameof(ToggleText),
        nameof(TrustText),
        nameof(ShowTrustButton),
        nameof(RemovalInstructions),
        nameof(Subject),
        nameof(Fingerprint),
        nameof(ExpiresText),
        nameof(CertificatePath)
    ];

    private readonly SettingsStore _store;
    private readonly ICertificateTrust _trust;
    private readonly ProxyConnection _connection;
    private readonly ILogger _logger;
    private bool _initialized;
    private bool _offeredSetup;
    private bool _setUpRequested;
    private bool _isEnabled;
    private bool _isAvailable;
    private bool _isBusy;
    private bool _showSetupOffer;
    private bool? _isTrusted;
    private bool _trustCheckFailed;
    private CancellationTokenSource? _trustCheck;
    private CertificateAuthorityInfo? _authority;

    public InspectionViewModel(
        SettingsStore store, ICertificateTrust trust, ProxyConnection connection, ILogger logger, Action? openCertificateFolder = null)
    {
        _store = store;
        _trust = trust;
        _connection = connection;
        _logger = logger;
        ExcludedHostsText = string.Join('\n', store.Current.ExcludedHosts);
        InvalidCertificateHostsText = string.Join('\n', store.Current.InvalidCertificateHosts);
        SetUpCommand = new UiCommand(() => SetUpAsync().Forget(_logger));
        DismissSetupCommand = new UiCommand(DismissSetup);
        ToggleCommand = new UiCommand(() => SetEnabledAsync(!IsEnabled).Forget(_logger));
        TrustCommand = new UiCommand(() => TrustAsync().Forget(_logger));
        CheckTrustCommand = new UiCommand(() => CheckTrustAsync().Forget(_logger));
        SaveExclusionsCommand = new UiCommand(() => SaveExclusionsAsync().Forget(_logger));
        SaveInvalidCertificateHostsCommand = new UiCommand(() => SaveInvalidCertificateHostsAsync().Forget(_logger));
        RemoveCommand = new UiCommand(() => RemoveAsync().Forget(_logger));
        OpenCertificateFolderCommand = openCertificateFolder is null ? null : new UiCommand(openCertificateFolder);
        connection.Disconnected += (_, _) => OnDisconnected();
        connection.On<InspectionChanged>(changed => ApplyAsync(changed).Forget(_logger));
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
    public ICommand SaveInvalidCertificateHostsCommand { get; }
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

    public string InvalidCertificateHostsText
    {
        get;
        set => SetField(ref field, value ?? string.Empty);
    }

    public string StatusText => (_isAvailable, _isEnabled, _isTrusted) switch
    {
        (false, _, _) or (_, false, _) => TunneledText,
        (_, _, false) => "On · certificate not trusted by this system",
        _ => "On"
    };

    public string ToolbarText => (_isAvailable, _isEnabled, _isTrusted) switch
    {
        (false, _, _) => "HTTPS unavailable",
        (_, false, _) when ShowSetupOffer => "Set up HTTPS",
        (_, false, _) => "HTTPS: Tunneled",
        (_, _, false) => "HTTPS: Untrusted",
        _ => "HTTPS: Inspecting"
    };

    public bool HasAuthority => _authority is not null;

    public bool NeedsSetup => _authority is null;

    /// <summary>Whether the proxy is ready for inspection commands and none is in flight.</summary>
    public bool CanAct => _isAvailable && !_isBusy;

    public bool CanCheckTrust => _isAvailable && HasAuthority && _trustCheck is null;

    public bool CanChangeTrust => _trust.CanChangeTrust;

    public string SetUpButtonText => CanChangeTrust ? "Create and trust certificate" : "Create certificate";

    public string ToggleText => _isEnabled ? "Turn off inspection" : "Turn on inspection";

    public string TrustText => (_trustCheck, _isTrusted, _trustCheckFailed) switch
    {
        (not null, _, _) => "Checking trust…",
        (_, true, _) => "Trusted by this system",
        (_, false, _) => "Not trusted by this system",
        (_, _, true) => "Could not verify certificate trust. Select Check again to retry.",
        _ => "Certificate trust has not been checked."
    };

    public bool ShowTrustButton => CanChangeTrust && _isTrusted == false;

    public string? RemovalInstructions =>
        _authority is not null ? Inspection.TrustInstructions.ForRemoval(_authority) : null;

    public string? Subject => _authority?.Subject;

    public string? Fingerprint => _authority?.Sha256Fingerprint;

    public string? ExpiresText => _authority?.NotAfter.ToLocalTime().ToString("D", CultureInfo.CurrentCulture);

    public string? CertificatePath => _authority?.CertificatePath;

    /// <summary>
    /// Applies the proxy's inspection state, and on the first report restores the saved choice. Every proxy reports
    /// its state when it starts, so this is what makes a newly connected proxy available.
    /// </summary>
    public async Task ApplyAsync(InspectionChanged changed)
    {
        var authorityChanged = _authority != changed.Authority;
        _isEnabled = changed.Enabled;
        _isBusy = false;
        if (authorityChanged)
        {
            // IPC sends a fresh copy even when the certificate hasn't changed. Keep the current check in that case.
            _authority = changed.Authority;
            ResetTrust();
        }

        if (changed.Error is not null)
        {
            Message = changed.Error;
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
        _store.Update(settings => settings with
        {
            InspectionEnabled = changed.Enabled,
            ExcludedHosts = changed.ExcludedHosts,
            InvalidCertificateHosts = changed.InvalidCertificateHosts
        });
        ExcludedHostsText = string.Join('\n', changed.ExcludedHosts);
        InvalidCertificateHostsText = string.Join('\n', changed.InvalidCertificateHosts);

        if (_setUpRequested)
        {
            _setUpRequested = false;
            if (changed.Error is null && _authority is not null)
            {
                await CompleteSetUpAsync(_authority);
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
        if (!CanAct)
        {
            return;
        }

        Message = "Creating Overture's certificate…";
        _setUpRequested = true;
        if (!await SendAsync(new PrepareCertificateAuthority()))
        {
            _setUpRequested = false;
        }
    }

    public void DismissSetup()
    {
        SetSetupOffer(false);
        _store.Update(settings => settings with { InspectionSetupDismissed = true });
    }

    public async Task SetEnabledAsync(bool enabled)
    {
        if (!await ConfigureAsync(enabled))
        {
            return;
        }

        Message = enabled && _isTrusted == false
            ? "Trust the certificate if your clients report HTTPS errors."
            : null;
    }

    public async Task SaveExclusionsAsync()
    {
        if (await ConfigureAsync(_isEnabled))
        {
            Message = "Exclusions saved.";
        }
    }

    public async Task SaveInvalidCertificateHostsAsync()
    {
        if (await ConfigureAsync(_isEnabled))
        {
            Message = "Allowed invalid certificates saved.";
        }
    }

    public async Task TrustAsync()
    {
        var authority = _authority;
        if (!CanCheckTrust || authority is null)
        {
            return;
        }

        var cancellationToken = _connection.Lifetime;
        Message = "Confirm the system trust prompt.";
        await _trust.TrustAsync(authority, cancellationToken);
        if (!IsCurrentAuthority(authority, cancellationToken))
        {
            return;
        }

        var trusted = await RefreshTrustAsync();
        if (IsCurrentAuthority(authority, cancellationToken))
        {
            Message = trusted switch
            {
                true => RestartClientsHint,
                false => "Select Trust certificate to retry.",
                null => null // TrustText shows the retry instruction instead.
            };
        }
    }

    public async Task CheckTrustAsync()
    {
        if (!CanCheckTrust)
        {
            return;
        }

        Message = null;
        await RefreshTrustAsync();
    }

    /// <summary>Stops trusting the authority where Overture can, then deletes its files.</summary>
    public async Task RemoveAsync()
    {
        var authority = _authority;
        if (authority is null)
        {
            return;
        }

        var cancellationToken = _connection.Lifetime;
        var removal = Inspection.TrustInstructions.ForRemoval(authority);
        if (CanChangeTrust)
        {
            Message = "Confirm the system removal prompt.";
            if (!await _trust.RemoveTrustAsync(authority, cancellationToken))
            {
                Message = "The certificate is still trusted and was kept. " + removal;
                return;
            }
        }

        if (!IsCurrentAuthority(authority, cancellationToken))
        {
            return;
        }

        var stillTrusted = await RefreshTrustAsync();
        if (IsCurrentAuthority(authority, cancellationToken) && await SendAsync(new DeleteCertificateAuthority()))
        {
            Message = stillTrusted == false
                ? "Certificate removed."
                : "Certificate files removed. " + removal;
        }
    }

    private static IReadOnlyList<string> ParseHosts(string text)
    {
        return text.Split(['\n', '\r', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>Sends the inspection state with both host lists as they are in the settings.</summary>
    private async Task<bool> ConfigureAsync(bool enabled)
    {
        var invalidCertificateHosts = ParseHosts(InvalidCertificateHostsText);
        if (invalidCertificateHosts.Any(host => host.Contains('*')))
        {
            Message = "Allowed invalid certificates can't use wildcards. Enter each full host name.";
            return false;
        }

        return await SendAsync(new ConfigureInspection(enabled, ParseHosts(ExcludedHostsText), invalidCertificateHosts));
    }

    private void OnDisconnected()
    {
        _initialized = false;
        _setUpRequested = false;
        _isAvailable = false;
        _isBusy = false;
        ResetTrust();
        Changed();
    }

    /// <summary>Applies the saved choice to a newly started proxy, which begins with inspection off.</summary>
    private async Task RestoreAsync(InspectionChanged changed)
    {
        var settings = _store.Current;
        var enable = settings.InspectionEnabled && changed.Authority is not null;
        if (settings.InspectionEnabled && changed.Authority is null)
        {
            Message = "Certificate missing. Create a new one to turn on inspection.";
            SetSetupOffer(true);
            _store.Update(current => current with { InspectionEnabled = false });
        }
        else if (changed.Authority is null && !settings.InspectionSetupDismissed && !_offeredSetup)
        {
            // First run: offer the one-time setup next to the capture list, once per session.
            SetSetupOffer(true);
        }

        _offeredSetup = true;
        var checkingTrust = RefreshTrustAsync();
        if (enable || settings.ExcludedHosts.Count > 0 || settings.InvalidCertificateHosts.Count > 0)
        {
            await SendAsync(new ConfigureInspection(
                enable, settings.ExcludedHosts, settings.InvalidCertificateHosts));
        }

        await checkingTrust;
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
        var cancellationToken = _connection.Lifetime;
        if (!CanChangeTrust)
        {
            var trustedBySystem = await RefreshTrustAsync();
            if (IsCurrentAuthority(authority, cancellationToken))
            {
                Message = trustedBySystem == true
                    ? "Certificate ready. Turn on inspection to start."
                    : "Certificate created. Your clients must trust it before inspection will work.";
            }
            return;
        }

        Message = "Confirm the system trust prompt.";
        var trusted = await _trust.TrustAsync(authority, cancellationToken);
        if (!IsCurrentAuthority(authority, cancellationToken))
        {
            return;
        }

        var verified = await RefreshTrustAsync();
        if (!IsCurrentAuthority(authority, cancellationToken))
        {
            return;
        }

        if (verified is null)
        {
            Message = "Inspection stays off. Check certificate trust again.";
            return;
        }

        if (!trusted || verified != true)
        {
            Message = verified == true ? "Certificate ready. Turn on inspection to start." : "Select Trust certificate to retry.";
            return;
        }

        if (await ConfigureAsync(true))
        {
            Message = RestartClientsHint;
        }
    }

    private bool IsCurrentAuthority(CertificateAuthorityInfo authority, CancellationToken cancellationToken)
    {
        return _isAvailable && ReferenceEquals(authority, _authority) &&
            cancellationToken == _connection.Lifetime && !cancellationToken.IsCancellationRequested;
    }

    private void ResetTrust()
    {
        _isTrusted = null;
        _trustCheckFailed = false;
        var previous = _trustCheck;
        _trustCheck = null;
        previous?.Cancel();
    }

    private async Task<bool?> RefreshTrustAsync()
    {
        var authority = _authority;
        if (!_isAvailable || authority is null)
        {
            return null;
        }

        var cancellationToken = _connection.Lifetime;
        using var check = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = _trustCheck;
        _trustCheck = check;
        previous?.Cancel();
        Changed();

        bool? trusted = null;
        Task<bool>? read = null;
        try
        {
            check.CancelAfter(TrustCheckTimeout);
            read = _trust.IsTrustedAsync(authority, check.Token);
            // An OS trust check can be stuck in native code and not see our cancellation token.
            trusted = await read.WaitAsync(check.Token);
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested)
        {
            read?.Forget(_logger);
        }
        catch (Exception exception)
        {
            DesktopLog.BackgroundOperationFailed(_logger, exception.GetType().FullName);
        }

        if (!ReferenceEquals(_trustCheck, check))
        {
            return null;
        }

        _trustCheck = null;
        _isTrusted = trusted;
        _trustCheckFailed = trusted is null && !cancellationToken.IsCancellationRequested;
        Changed();
        return trusted;
    }

    /// <summary>Sends a command whose answer arrives as <see cref="InspectionChanged"/>.</summary>
    private async Task<bool> SendAsync(ProxyCommand command)
    {
        if (!_connection.IsConnected || !_isAvailable)
        {
            Message = "The proxy is not running.";
            return false;
        }

        _isBusy = true;
        Changed();
        if (await _connection.SendAsync(command))
        {
            return true;
        }

        _isBusy = false;
        Changed();
        Message = "The proxy is not running.";
        return false;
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

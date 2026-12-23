using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Rules;
using Overture.Contracts.Throttling;
using Overture.Desktop.Agents;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Proxy;
using Overture.Desktop.Rules;
using Overture.Desktop.Settings;
using Overture.Desktop.Sharing;
using Overture.Desktop.Throttling;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class AgentServiceTests
{
    private readonly CaptureStore _captures = new();
    private readonly ProxyConnection _connection = new();
    private readonly ProxyStatusViewModel _proxy;
    private ThrottlingViewModel? _throttling;

    public AgentServiceTests()
    {
        _proxy = new ProxyStatusViewModel(_connection);
    }

    [Test]
    public async Task HandleAsync_AccessOff_RefusesCapturesButReportsStatus()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.None);
        captures.Apply(Capture(1));

        // Act
        var list = await service.HandleAsync(new ListCapturesRequest(), CancellationToken.None);
        var get = await service.HandleAsync(new GetCaptureRequest(1), CancellationToken.None);
        var status = await service.HandleAsync(new GetStatusRequest(), CancellationToken.None);

        // Assert
        await Assert.That(((AgentError)list).Code).IsEqualTo(AgentErrorCode.AccessOff);
        await Assert.That(((AgentError)get).Code).IsEqualTo(AgentErrorCode.AccessOff);
        await Assert.That(((AgentStatus)status).Access).IsEqualTo(AgentAccess.None);
        await Assert.That(((AgentStatus)status).DetailForAll).IsNull();
    }

    [Test]
    public async Task HandleAsync_WaitForCaptureAfterAnId_ReturnsTheFirstFinishedMatchAndRecordsIt()
    {
        // Arrange
        var activity = new AgentActivityLog();
        var (service, captures, _) = Create(AgentAccess.All, activity: activity);
        captures.Apply(Capture(1));
        captures.Apply(Capture(2) with { State = CaptureState.InProgress, StatusCode = null });
        captures.Apply(Capture(3) with { Url = "https://other.example.com/" });
        captures.Apply(Capture(4));

        // Act
        var reply = await service.HandleAsync(
            new WaitForCaptureRequest { After = 1, Host = "api.example.com", TimeoutSeconds = 5 }, CancellationToken.None);

        // Assert
        await Assert.That(((CaptureDetails)reply).Capture.Summary.Id).IsEqualTo(4);
        await Assert.That(activity.Entries[0].Text).IsEqualTo("Waited for a request: got request 4");
    }

    [Test]
    public async Task HandleAsync_WaitForCaptureWithNothingNew_SaysWhatItWaitedForWhenTimeRunsOut()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All);
        captures.Apply(Capture(1));

        // Act
        var reply = await service.HandleAsync(new WaitForCaptureRequest { TimeoutSeconds = 1 }, CancellationToken.None);

        // Assert
        await Assert.That(((AgentDone)reply).Message).IsEqualTo("No matching request finished within 1 second.");
    }

    [Test]
    public async Task HandleAsync_WaitForCaptureInSharedMode_IgnoresRequestsTheUserHasNotShared()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.Shared);
        captures.Apply(Capture(1));
        captures.Apply(Capture(2));
        captures.Apply(Capture(3) with { State = CaptureState.InProgress, StatusCode = null });
        captures.Share([3], AgentDetail.Summary);

        // Act
        var reply = await service.HandleAsync(new WaitForCaptureRequest { After = 1, TimeoutSeconds = 1 }, CancellationToken.None);

        // Assert
        await Assert.That(((AgentDone)reply).Message)
            .Contains("Request 3 matches but is still in progress.")
            .And.Contains("counts once the user shares it");
    }

    [Test]
    public async Task HandleAsync_WaitForCaptureThatFinishesLater_ReturnsItWhenItFinishes()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All);
        captures.Apply(Capture(1));
        var waiting = service.HandleAsync(new WaitForCaptureRequest { After = 1, TimeoutSeconds = 30 }, CancellationToken.None);
        captures.Apply(Capture(2) with { State = CaptureState.InProgress, StatusCode = null });

        // Act
        captures.Apply(Capture(2));
        var reply = await waiting.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        await Assert.That(((CaptureDetails)reply).Capture.Summary.Id).IsEqualTo(2);
    }

    [Test]
    public async Task HandleAsync_WaitForCaptureThatTheUserSharesLater_ReturnsItWhenShared()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.Shared);
        captures.Apply(Capture(1));
        var waiting = service.HandleAsync(new WaitForCaptureRequest { After = 0, TimeoutSeconds = 30 }, CancellationToken.None);

        // Act
        captures.Share([1], AgentDetail.Summary);
        var reply = await waiting.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        await Assert.That(((CaptureDetails)reply).Capture.Summary.Id).IsEqualTo(1);
    }

    [Test]
    public async Task HandleAsync_WaitForCaptureWhenAccessTurnsOff_RefusesWithoutWaitingForTheTimeout()
    {
        // Arrange
        var (service, _, settings) = Create(AgentAccess.All);
        var waiting = service.HandleAsync(new WaitForCaptureRequest { TimeoutSeconds = 30 }, CancellationToken.None);

        // Act
        settings.Update(current => current with { AgentAccess = AgentAccess.None });
        var reply = await waiting.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        await Assert.That(((AgentError)reply).Code).IsEqualTo(AgentErrorCode.AccessOff);
    }

    [Test]
    public async Task HandleAsync_WaitForCaptureTooLong_RefusesIt()
    {
        // Arrange
        var (service, _, _) = Create(AgentAccess.All);

        // Act
        var reply = await service.HandleAsync(new WaitForCaptureRequest { TimeoutSeconds = 61 }, CancellationToken.None);

        // Assert
        await Assert.That(((AgentError)reply).Code).IsEqualTo(AgentErrorCode.InvalidRequest);
    }

    [Test]
    public async Task HandleAsync_ListAllInPages_ReturnsNewestFirstWithRedactedUrls()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All);
        captures.Apply(Capture(1));
        captures.Apply(Capture(2));
        captures.Apply(Capture(3) with { Url = "https://api.example.com/items?access_token=s3cr3t&page=2" });

        // Act
        var first = (CaptureList)await service.HandleAsync(new ListCapturesRequest { Limit = 2 }, CancellationToken.None);
        var second = (CaptureList)await service.HandleAsync(
            new ListCapturesRequest { Limit = 2, Before = first.NextBefore }, CancellationToken.None);

        // Assert
        await Assert.That(first.Captures.Select(capture => capture.Id)).IsEquivalentTo([3L, 2L]);
        await Assert.That(first.NextBefore).IsEqualTo(2);
        await Assert.That(first.Captures[0].Url).IsEqualTo("https://api.example.com/items?access_token=[redacted]&page=2");
        await Assert.That(second.Captures.Select(capture => capture.Id)).IsEquivalentTo([1L]);
        await Assert.That(second.NextBefore).IsNull();
    }

    [Test]
    public async Task HandleAsync_ListWithFilters_ReturnsOnlyMatchingCaptures()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All);
        captures.Apply(Capture(1) with { Method = "POST", StatusCode = 404 });
        captures.Apply(Capture(2) with { Url = "https://other.example.com/", StatusCode = 404 });
        captures.Apply(Capture(3) with { StatusCode = 500 });
        captures.Apply(Capture(4) with { StatusCode = 404 });

        // Act
        var reply = (CaptureList)await service.HandleAsync(
            new ListCapturesRequest { Host = "API.example.com", StatusClass = 4, Method = "get", NewerThan = 1 },
            CancellationToken.None);

        // Assert
        await Assert.That(reply.Captures.Select(capture => capture.Id)).IsEquivalentTo([4L]);
    }

    [Test]
    public async Task HandleAsync_GetInSharedMode_ShowsSharedCapturesOnlyInTheirDetail()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.Shared);
        captures.Apply(Capture(1) with { RequestHeaders = [new("Accept", "text/plain")] });
        captures.Apply(Capture(2));
        captures.Share([1], AgentDetail.Summary);

        // Act
        var shared = (CaptureDetails)await service.HandleAsync(new GetCaptureRequest(1), CancellationToken.None);
        var unshared = (AgentError)await service.HandleAsync(new GetCaptureRequest(2), CancellationToken.None);
        var list = (CaptureList)await service.HandleAsync(new ListCapturesRequest(), CancellationToken.None);

        // Assert
        await Assert.That(shared.Capture.Summary.Detail).IsEqualTo(AgentDetail.Summary);
        await Assert.That(shared.Capture.RequestHeaders).IsNull();
        await Assert.That(shared.Text).DoesNotContain("Accept");
        await Assert.That(unshared.Code).IsEqualTo(AgentErrorCode.NotShared);
        await Assert.That(list.Captures.Select(capture => capture.Id)).IsEquivalentTo([1L]);
    }

    [Test]
    public async Task HandleAsync_GetClearedOrUnknownCapture_SaysWhichItIs()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All);
        captures.Apply(Capture(1));
        captures.Clear();

        // Act
        var cleared = (AgentError)await service.HandleAsync(new GetCaptureRequest(1), CancellationToken.None);
        var unknown = (AgentError)await service.HandleAsync(new GetCaptureRequest(7), CancellationToken.None);

        // Assert
        await Assert.That(cleared.Code).IsEqualTo(AgentErrorCode.Cleared);
        await Assert.That(unknown.Code).IsEqualTo(AgentErrorCode.NotFound);
    }

    [Test]
    public async Task HandleAsync_GetWithBodies_RedactsTheSameFieldsAsTheCopySummary()
    {
        // Arrange
        var (service, captures, settings) = Create(AgentAccess.All, AgentDetail.HeadersAndBodies);
        var capture = Capture(1) with
        {
            Method = "POST",
            Url = "https://api.example.com/login?code=c0d3",
            RequestHeaders = [new("Authorization", "Bearer t0k3n-value"), new("Content-Type", "application/json")],
            RequestBody = CapturedBodies.Write(
                Encoding.UTF8.GetBytes("""{"user":"ann","password":"pa55w0rd"}"""), "agent-request"),
            ResponseHeaders = [new("Set-Cookie", "sid=s3ss10n; Path=/"), new("Content-Type", "text/plain")],
            ResponseBody = CapturedBodies.Write("ok"u8.ToArray(), "agent-response")
        };
        captures.Apply(capture);
        var redactor = new SharingSettingsViewModel(settings).CreateRedactor();

        // Act
        var reply = (CaptureDetails)await service.HandleAsync(new GetCaptureRequest(1), CancellationToken.None);
        var (copied, _) = await CaptureCopy.SummaryAsync(capture, redactor, CancellationToken.None);

        // Assert
        await Assert.That(reply.Text).IsEqualTo(copied);
        foreach (var secret in new[] { "c0d3", "t0k3n-value", "pa55w0rd", "s3ss10n" })
        {
            await Assert.That(reply.Text).DoesNotContain(secret);
            await Assert.That(reply.Capture.RequestBody!.Text!).DoesNotContain(secret);
            await Assert.That(string.Join('\n', reply.Capture.RequestHeaders!.Concat(reply.Capture.ResponseHeaders!)))
                .DoesNotContain(secret);
        }

        await Assert.That(reply.Capture.ResponseBody).IsEqualTo(new AgentBody("ok", "text/plain", 2, false, null));
        await Assert.That(reply.Capture.Redacted).IsEquivalentTo(
        [
            "URL: code", "Request headers: Authorization", "Request body: password", "Response headers: Set-Cookie"
        ]);
    }

    [Test]
    public async Task HandleAsync_ControlRequestsWithControlOff_RefusesThem()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All);
        var list = new CaptureViewModel(captures, _proxy);
        captures.Apply(Capture(1));

        // Act
        var recording = (AgentError)await service.HandleAsync(new SetRecordingRequest(false), CancellationToken.None);
        var show = (AgentError)await service.HandleAsync(new ShowCaptureRequest(1), CancellationToken.None);

        // Assert
        await Assert.That(recording.Code).IsEqualTo(AgentErrorCode.ControlOff);
        await Assert.That(show.Code).IsEqualTo(AgentErrorCode.ControlOff);
        await Assert.That(_proxy.IsRecording).IsTrue();
        await Assert.That(list.SelectedRequest).IsNull();
    }

    [Test]
    public async Task HandleAsync_SetRecordingWithControlOn_UsesTheAppHandlerAndWaitsForTheProxy()
    {
        // Arrange
        var actions = new AgentActions(
            (isRecording, _) =>
            {
                _connection.Receive(new RecordingChanged(isRecording));
                return Task.FromResult(true);
            },
            _ => { });
        var (service, _, _) = Create(AgentAccess.None, control: true, actions: actions);

        // Act
        var reply = await service.HandleAsync(new SetRecordingRequest(false), CancellationToken.None);

        // Assert
        await Assert.That(((AgentDone)reply).Message).StartsWith("Recording is paused.");
        await Assert.That(_proxy.IsRecording).IsFalse();
    }

    [Test]
    public async Task HandleAsync_SetRecordingConfirmedLater_AnswersWhenTheProxyConfirms()
    {
        // Arrange
        var actions = new AgentActions((_, _) => Task.FromResult(true), _ => { });
        var (service, _, _) = Create(AgentAccess.None, control: true, actions: actions);
        var setting = service.HandleAsync(new SetRecordingRequest(false), CancellationToken.None);

        // Act
        _connection.Receive(new RecordingChanged(false));
        var reply = await setting.WaitAsync(TimeSpan.FromSeconds(4));

        // Assert
        await Assert.That(((AgentDone)reply).Message).StartsWith("Recording is paused.");
    }

    [Test]
    public async Task HandleAsync_ShowCapture_SelectsOnlyRequestsAgentsCanSee()
    {
        // Arrange
        var shown = new List<long>();
        var list = new CaptureViewModel(_captures, _proxy);
        var actions = new AgentActions((_, _) => Task.FromResult(true), id => { shown.Add(id); list.Show(id); });
        var (service, captures, _) = Create(AgentAccess.Shared, control: true, actions: actions);
        captures.Apply(Capture(1));
        captures.Apply(Capture(2));
        captures.Share([1], AgentDetail.Headers);

        // Act
        var visible = await service.HandleAsync(new ShowCaptureRequest(1), CancellationToken.None);
        var hidden = await service.HandleAsync(new ShowCaptureRequest(2), CancellationToken.None);

        // Assert
        await Assert.That(visible).IsTypeOf<AgentDone>();
        await Assert.That(((AgentError)hidden).Code).IsEqualTo(AgentErrorCode.NotShared);
        await Assert.That(shown).IsEquivalentTo([1L]);
        await Assert.That(list.SelectedRequest?.Capture.Id).IsEqualTo(1);
    }

    [Test]
    public async Task HandleAsync_Requests_AreRecordedAsActivityNewestFirst()
    {
        // Arrange
        var activity = new AgentActivityLog();
        var (service, captures, _) = Create(AgentAccess.All, activity: activity);
        captures.Apply(Capture(1));

        // Act
        await service.HandleAsync(new ListCapturesRequest(), CancellationToken.None);
        await service.HandleAsync(new GetCaptureRequest(1), CancellationToken.None);
        await service.HandleAsync(new SetRecordingRequest(false), CancellationToken.None);

        // Assert
        await Assert.That(activity.Entries.Select(entry => entry.Text)).IsEquivalentTo(
            ["Paused recording: refused, agent control is off", "Read request 1", "Listed requests: 1 shown"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task HandleAsync_SetSlowNetworkWithControlOff_LeavesItOff()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All);

        // Act
        var reply = await service.HandleAsync(
            new SetSlowNetworkRequest(true) { AllHosts = new NetworkLimits(2_000, 400, 400) }, CancellationToken.None);

        // Assert
        await Assert.That(((AgentError)reply).Code).IsEqualTo(AgentErrorCode.ControlOff);
        await Assert.That(_throttling!.IsEnabled).IsFalse();
    }

    [Test]
    public async Task HandleAsync_SetSlowNetworkWithControlOn_TurnsItOnWithTheLimitsAndReportsThem()
    {
        // Arrange
        var (service, captures, settings) = Create(AgentAccess.None, control: true);
        var request = new SetSlowNetworkRequest(true)
        {
            AllHosts = new NetworkLimits(2_000, 400, 0),
            Hosts = [new HostLimits(" API.Example.com. ", new NetworkLimits(0, 100, 0)), new HostLimits("localhost", NetworkLimits.None)]
        };

        // Act
        var reply = await service.HandleAsync(request, CancellationToken.None);
        var status = (AgentStatus)await service.HandleAsync(new GetStatusRequest(), CancellationToken.None);

        // Assert
        await Assert.That(((AgentDone)reply).Message).StartsWith(
            "The slow network is on. All hosts: 2,000 ms latency · 400 kbit/s down. api.example.com: 100 kbit/s down. " +
            "localhost: full speed.");
        await Assert.That(_throttling!.IsEnabled).IsTrue();
        await Assert.That(_throttling.Message).IsEqualTo("An agent turned the slow network on.");
        await Assert.That(settings.Current.ThrottledHosts[0].Host).IsEqualTo("api.example.com");
        await Assert.That(status.SlowNetwork!.On).IsTrue();
        await Assert.That(status.SlowNetwork.AllHosts).IsEqualTo(new NetworkLimits(2_000, 400, 0));
    }

    [Test]
    [Arguments("not a host", 0)]
    [Arguments("api.example.com", -1)]
    [Arguments(null, 0)]
    public async Task HandleAsync_SetSlowNetworkWithInvalidHost_ChangesNothing(string? host, int latency)
    {
        // Arrange
        var (service, captures, settings) = Create(AgentAccess.None, control: true);
        var request = new SetSlowNetworkRequest(true)
        {
            AllHosts = new NetworkLimits(2_000, 0, 0),
            Hosts = [new HostLimits(host!, new NetworkLimits(latency, 0, 0))]
        };

        // Act
        var reply = await service.HandleAsync(request, CancellationToken.None);

        // Assert
        await Assert.That(((AgentError)reply).Code).IsEqualTo(AgentErrorCode.InvalidRequest);
        await Assert.That(_throttling!.IsEnabled).IsFalse();
        await Assert.That(settings.Current.ThrottleAllHosts.IsNone).IsTrue();
    }

    [Test]
    public async Task HandleAsync_SetSlowNetworkOffWithoutLimits_KeepsTheSavedLimits()
    {
        // Arrange
        var (service, captures, settings) = Create(AgentAccess.None, control: true);
        await service.HandleAsync(
            new SetSlowNetworkRequest(true) { AllHosts = new NetworkLimits(560, 1_600, 750) }, CancellationToken.None);

        // Act
        var reply = await service.HandleAsync(new SetSlowNetworkRequest(false), CancellationToken.None);

        // Assert
        await Assert.That(((AgentDone)reply).Message).StartsWith(
            "The slow network is off, so traffic goes through at full speed. Saved limits: All hosts: 560 ms latency");
        await Assert.That(_throttling!.IsEnabled).IsFalse();
        await Assert.That(settings.Current.ThrottleAllHosts).IsEqualTo(new NetworkLimits(560, 1_600, 750));
    }

    [Test]
    public async Task HandleAsync_RulesAccessOff_RefusesToReadOrProposeRules()
    {
        // Arrange
        var (service, _, _, rules) = CreateWithRules(AgentAccess.All);

        // Act
        var get = await service.HandleAsync(new GetRulesRequest(), CancellationToken.None);
        var propose = await service.HandleAsync(
            new ProposeRulesRequest("void OnRequest(Request request) { }", "Does nothing."), CancellationToken.None);

        // Assert
        await Assert.That(((AgentError)get).Code).IsEqualTo(AgentErrorCode.RulesOff);
        await Assert.That(((AgentError)propose).Code).IsEqualTo(AgentErrorCode.RulesOff);
        await Assert.That(rules.HasProposal).IsFalse();
    }

    [Test]
    public async Task HandleAsync_GetRulesAllowed_ReturnsTheSavedScriptAndTheApi()
    {
        // Arrange
        var (service, _, _, rules) = CreateWithRules(AgentAccess.None, rulesAccess: true);
        rules.EditedText = "// unsaved";

        // Act
        var reply = (AgentRules)await service.HandleAsync(new GetRulesRequest(), CancellationToken.None);

        // Assert
        await Assert.That(reply.Script).IsEqualTo(RulesStore.Template);
        await Assert.That(reply.HasUnsavedEdits).IsTrue();
        await Assert.That(reply.RunRules).IsFalse();
        await Assert.That(reply.LastProposal).IsNull();
        await Assert.That(reply.ApiReference).Contains("void OnRequest(Request request)");
    }

    [Test]
    public async Task HandleAsync_ProposedScriptDoesNotCompile_ListsTheErrorsAndOffersNothing()
    {
        // Arrange
        var (service, _, _, rules) = CreateWithRules(AgentAccess.None, rulesAccess: true);

        // Act
        var reply = await service.HandleAsync(
            new ProposeRulesRequest("void OnRequest(Request request) { request.Missing = 1; }", "Breaks."),
            CancellationToken.None);

        // Assert
        await Assert.That(((AgentError)reply).Code).IsEqualTo(AgentErrorCode.InvalidScript);
        await Assert.That(((AgentError)reply).Message).Contains("Line 1");
        await Assert.That(rules.HasProposal).IsFalse();
    }

    [Test]
    public async Task HandleAsync_ProposedScriptCompiles_WaitsForTheUserWithoutSaving()
    {
        // Arrange
        var notified = 0;
        var actions = new AgentActions((_, _) => Task.FromResult(false), _ => { }, () => notified++);
        var (service, _, _, rules) = CreateWithRules(AgentAccess.None, actions: actions, rulesAccess: true);
        const string script = "void OnRequest(Request request) { request.Headers[\"X-Debug\"] = \"1\"; }";

        // Act
        var reply = await service.HandleAsync(new ProposeRulesRequest(script, "  Adds X-Debug.  "), CancellationToken.None);
        var state = (AgentRules)await service.HandleAsync(new GetRulesRequest(), CancellationToken.None);

        // Assert
        await Assert.That(reply).IsTypeOf<AgentDone>();
        await Assert.That(rules.Proposal).IsEqualTo(new RulesProposal(script, "Adds X-Debug."));
        await Assert.That(rules.SavedText).IsEqualTo(RulesStore.Template);
        await Assert.That(notified).IsEqualTo(1);
        await Assert.That(state.LastProposal).IsEqualTo(RulesProposalState.Pending);
    }

    [Test]
    public async Task HandleAsync_CaptureWithRuleRun_ReportsChangedHeaderNamesButNotValues()
    {
        // Arrange
        var (service, captures, _) = Create(AgentAccess.All, AgentDetail.Headers);
        captures.Apply(Capture(1) with
        {
            RequestRule = new CapturedRuleRun(3, RuleOutcome.Applied,
                [new HeaderEdit(HeaderEditKind.Set, "Authorization", "Bearer hidden-token"), new HeaderEdit(HeaderEditKind.Remove, "authorization", null)],
                null)
        });

        // Act
        var reply = (CaptureDetails)await service.HandleAsync(new GetCaptureRequest(1), CancellationToken.None);

        // Assert
        await Assert.That(reply.Capture.RequestRule).IsNotNull();
        await Assert.That(reply.Capture.RequestRule!.ChangedHeaders).IsEquivalentTo(["Authorization"]);
        await Assert.That(reply.Capture.RequestRule.ScriptVersion).IsEqualTo(3);
        await Assert.That(reply.Capture.ResponseRule).IsNull();
    }

    private (AgentService Service, CaptureStore Captures, SettingsStore Settings) Create(
        AgentAccess access,
        AgentDetail detail = AgentDetail.Summary,
        bool control = false,
        AgentActions? actions = null,
        AgentActivityLog? activity = null)
    {
        var (service, captures, settings, _) = CreateWithRules(access, detail, control, actions, activity);
        return (service, captures, settings);
    }

    private (AgentService Service, CaptureStore Captures, SettingsStore Settings, RulesViewModel Rules) CreateWithRules(
        AgentAccess access,
        AgentDetail detail = AgentDetail.Summary,
        bool control = false,
        AgentActions? actions = null,
        AgentActivityLog? activity = null,
        bool rulesAccess = false)
    {
        var logger = NullLogger.Instance;
        var file = Path.Combine(TestEnvironment.Root, "agent-service", Guid.NewGuid().ToString("N"), "settings.json");
        var settings = new SettingsStore(logger, file);
        settings.Update(current => current with
        {
            AgentAccess = access,
            AgentDetail = detail,
            AgentControl = control,
            AgentRules = rulesAccess
        });
        _throttling = new ThrottlingViewModel(settings, _connection, () => { }, logger);
        var sharing = new SharingSettingsViewModel(settings);
        actions ??= new AgentActions((_, _) => Task.FromResult(false), _ => { });
        var rules = new RulesViewModel(
            settings, new RulesStore(logger, Path.Combine(Path.GetDirectoryName(file)!, "rules.csx")), _connection, logger);
        var service = new AgentService(
            _captures,
            _proxy,
            new InspectionViewModel(settings, new FakeCertificateTrust(), _connection, logger),
            _throttling,
            rules,
            settings,
            sharing.CreateRedactor,
            actions,
            activity ?? new AgentActivityLog());
        return (service, _captures, settings, rules);
    }

    private static CapturedExchange Capture(long id)
    {
        return new CapturedExchange
        {
            Id = id,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch,
            Method = "GET",
            Url = $"https://api.example.com/items/{id}",
            StatusCode = 200
        };
    }
}

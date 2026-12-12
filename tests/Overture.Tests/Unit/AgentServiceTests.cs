using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Agents;
using Overture.Contracts.Captures;
using Overture.Desktop.Agents;
using Overture.Desktop.Capture;
using Overture.Desktop.Inspection;
using Overture.Desktop.Settings;
using Overture.Desktop.Sharing;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class AgentServiceTests
{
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

    private static (AgentService Service, CaptureViewModel Captures, SettingsStore Settings) Create(
        AgentAccess access, AgentDetail detail = AgentDetail.Summary)
    {
        var logger = NullLogger.Instance;
        var file = Path.Combine(TestEnvironment.Root, "agent-service", Guid.NewGuid().ToString("N"), "settings.json");
        var settings = new SettingsStore(logger, file);
        settings.Update(current => current with { AgentAccess = access, AgentDetail = detail });
        var captures = new CaptureViewModel(new InspectionViewModel(settings, new FakeCertificateTrust(), logger));
        var sharing = new SharingSettingsViewModel(settings);
        return (new AgentService(captures, settings, sharing.CreateRedactor), captures, settings);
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

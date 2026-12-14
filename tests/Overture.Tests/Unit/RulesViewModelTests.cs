using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Agents;
using Overture.Contracts.Ipc.Commands;
using Overture.Contracts.Ipc.Events;
using Overture.Contracts.Rules;
using Overture.Desktop.Proxy;
using Overture.Desktop.Rules;
using Overture.Desktop.Settings;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class RulesViewModelTests
{
    private readonly List<ProxyCommand> _sent = [];
    private readonly ProxyConnection _connection = new();

    [Test]
    public async Task Attach_RulesOn_SendsSavedScriptNotEdits()
    {
        // Arrange
        var (rules, _, _) = Create("void OnRequest(Request request) { }", enabled: true);
        rules.EditedText = "unsaved";

        // Act
        _connection.Attach(SendAsync, CancellationToken.None);

        // Assert
        await Assert.That(_sent).IsEquivalentTo(new ProxyCommand[]
        {
            new SetRuleBodyLimit(RuleLimits.DefaultBodyMiB),
            new ConfigureRules("void OnRequest(Request request) { }")
        });
        await Assert.That(rules.StatusText).IsEqualTo("Loading the script…");
        await Assert.That(rules.Title).IsEqualTo("rules.csx (not saved)");
    }

    [Test]
    public async Task IsEnabled_TurnedOff_StopsRulesAndRemembersIt()
    {
        // Arrange
        var (rules, settings, _) = Create("// saved", enabled: true);
        _connection.Attach(SendAsync, CancellationToken.None);

        // Act
        rules.IsEnabled = false;

        // Assert
        await Assert.That(_sent[^1]).IsEqualTo(new ConfigureRules(null));
        await Assert.That(settings.Current.RulesEnabled).IsFalse();
        await Assert.That(rules.StatusText).StartsWith("Off");
    }

    [Test]
    public async Task BodyLimitIndex_Changed_SendsItAndRemembersIt()
    {
        // Arrange
        var (rules, settings, _) = Create("// saved", enabled: true);
        _connection.Attach(SendAsync, CancellationToken.None);
        var index = rules.BodyLimitChoices.ToList().IndexOf("64 MB");

        // Act
        rules.BodyLimitIndex = index;

        // Assert
        await Assert.That(_sent[^1]).IsEqualTo(new SetRuleBodyLimit(64));
        await Assert.That(settings.Current.RulesBodyLimitMiB).IsEqualTo(64);
        await Assert.That(rules.BodyLimitIndex).IsEqualTo(index);
    }

    [Test]
    public async Task Attach_LimitSetByHand_SendsItWithNoChoiceSelected()
    {
        // Arrange
        var (rules, settings, _) = Create("// saved", enabled: false);
        settings.Update(current => current with { RulesBodyLimitMiB = 12 });

        // Act
        _connection.Attach(SendAsync, CancellationToken.None);

        // Assert
        await Assert.That(_sent[0]).IsEqualTo(new SetRuleBodyLimit(12));
        await Assert.That(rules.BodyLimitIndex).IsEqualTo(-1);
    }

    [Test]
    public async Task SaveAsync_RulesOn_WritesFileAndLoadsIt()
    {
        // Arrange
        var (rules, _, store) = Create("// old", enabled: true);
        _connection.Attach(SendAsync, CancellationToken.None);
        rules.EditedText = "// new";

        // Act
        await rules.SaveAsync();

        // Assert
        await Assert.That(store.Load()).IsEqualTo("// new");
        await Assert.That(_sent[^1]).IsEqualTo(new ConfigureRules("// new"));
        await Assert.That(rules.IsDirty).IsFalse();
    }

    [Test]
    public async Task SaveAsync_RulesOff_WritesFileWithoutLoadingIt()
    {
        // Arrange
        var (rules, _, store) = Create("// old", enabled: false);
        _connection.Attach(SendAsync, CancellationToken.None);
        _sent.Clear();
        rules.EditedText = "// new";

        // Act
        await rules.SaveAsync();

        // Assert
        await Assert.That(store.Load()).IsEqualTo("// new");
        await Assert.That(_sent).IsEmpty();
    }

    [Test]
    public async Task Receive_RulesLoadFailed_ShowsErrorAndLoadProblem()
    {
        // Arrange
        var (rules, _, _) = Create("// saved", enabled: true);
        _connection.Attach(SendAsync, CancellationToken.None);
        var failed = new RulesChanged(true, 1, 2,
            [new ScriptDiagnostic(ScriptDiagnosticSeverity.Error, "OVR0002", 0, 0, "The script's top-level code threw.")],
            "The script's top-level code threw. Version 1 is still running.");

        // Act
        _connection.Receive(failed);

        // Assert
        await Assert.That(rules.StatusText).IsEqualTo(failed.Error);
        await Assert.That(rules.HasStatusError).IsTrue();
        await Assert.That(rules.Problems.Single().Id).IsEqualTo("OVR0002");
        await Assert.That(rules.ProblemsTitle).IsEqualTo("1 error");
    }

    [Test]
    public async Task AnalyzeNowAsync_EditedScriptHasError_ListsItWithItsSpan()
    {
        // Arrange
        var (rules, _, _) = Create("// saved", enabled: false);
        rules.EditedText = "var x = ;";

        // Act
        await rules.AnalyzeNowAsync();

        // Assert
        await Assert.That(rules.HasProblems).IsTrue();
        await Assert.That(rules.Problems.First().Start).IsEqualTo(8);
        await Assert.That(rules.ProblemsTitle).IsEqualTo("1 error");
    }

    [Test]
    public async Task StartAnalysis_EditedScriptHasError_ListsItAfterThePause()
    {
        // Arrange
        var (rules, _, _) = Create("var x = ;", enabled: false);

        // Act
        rules.StartAnalysis();

        // Assert
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!rules.HasProblems && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await Assert.That(rules.ProblemsTitle).IsEqualTo("1 error");
    }

    [Test]
    public async Task ApplyProposalAsync_PendingProposal_ShowsSavesAndLoadsIt()
    {
        // Arrange
        var (rules, _, store) = Create("// saved", enabled: true);
        _connection.Attach(SendAsync, CancellationToken.None);
        rules.EditedText = "// unsaved";
        var replaced = 0;
        rules.TextReplaced += (_, _) => replaced++;
        rules.Propose(new RulesProposal("// proposed", "Proposes."));

        // Act
        var applied = await rules.ApplyProposalAsync();

        // Assert
        await Assert.That(applied).IsTrue();
        await Assert.That(replaced).IsEqualTo(1);
        await Assert.That(rules.EditedText).IsEqualTo("// proposed");
        await Assert.That(store.Load()).IsEqualTo("// proposed");
        await Assert.That(_sent[^1]).IsEqualTo(new ConfigureRules("// proposed"));
        await Assert.That(rules.HasProposal).IsFalse();
        await Assert.That(rules.LastProposalState).IsEqualTo(RulesProposalState.Applied);
    }

    [Test]
    public async Task DiscardProposal_PendingProposal_LeavesTheScriptAlone()
    {
        // Arrange
        var (rules, _, store) = Create("// saved", enabled: true);
        _connection.Attach(SendAsync, CancellationToken.None);
        var sent = _sent.Count;
        rules.Propose(new RulesProposal("// proposed", "Proposes."));

        // Act
        rules.DiscardProposal();

        // Assert
        await Assert.That(rules.HasProposal).IsFalse();
        await Assert.That(rules.LastProposalState).IsEqualTo(RulesProposalState.Discarded);
        await Assert.That(rules.EditedText).IsEqualTo("// saved");
        await Assert.That(store.Load()).IsEqualTo("// saved");
        await Assert.That(_sent.Count).IsEqualTo(sent);
    }

    private (RulesViewModel Rules, SettingsStore Settings, RulesStore Store) Create(string saved, bool enabled)
    {
        var directory = TestEnvironment.CreateDataDirectory();
        var settings = new SettingsStore(NullLogger.Instance, Path.Combine(directory, "settings.json"));
        settings.Update(current => current with { RulesEnabled = enabled });
        var store = new RulesStore(NullLogger.Instance, Path.Combine(directory, "rules.csx"));
        store.Save(saved);
        return (new RulesViewModel(settings, store, _connection, NullLogger.Instance), settings, store);
    }

    private Task SendAsync(ProxyCommand command, CancellationToken cancellationToken)
    {
        _sent.Add(command);
        return Task.CompletedTask;
    }
}

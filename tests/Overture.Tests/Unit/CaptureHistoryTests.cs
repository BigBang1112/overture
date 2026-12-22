using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts.Captures;
using Overture.Desktop.Capture;
using Overture.Desktop.Settings;
using Overture.Tests.Support;

namespace Overture.Tests.Unit;

[UnitTest]
public sealed class CaptureHistoryTests
{
    private readonly string _data = TestEnvironment.CreateDataDirectory();
    private readonly List<string> _notices = [];

    private string Captures => Path.Combine(_data, "captures");

    private string SettingsFile => Path.Combine(_data, "settings.json");

    [Test]
    public async Task RestoreAsync_CapturesKeptByAnEarlierRun_BringsThemBackWithTheirBodies()
    {
        // Arrange
        var first = Start(keep: true);
        first.Store.BeginRun();
        first.Store.Apply(Finished(1) with
        {
            Method = "POST",
            RequestHeaders = [new CapturedHeader("X-Test", "příklad")],
            ResponseBody = WriteBody(first.Storage, "hello")
        });
        first.Store.Apply(Finished(2) with { State = CaptureState.InProgress });
        first.History.Close();

        // Act
        var second = Start(keep: true);
        await second.History.RestoreAsync(CancellationToken.None);
        second.Store.BeginRun();
        second.Store.Apply(Finished(1));

        // Assert
        await Assert.That(second.Store.Captures.Select(capture => capture.Id).ToArray()).IsEquivalentTo([1L, 2L]);
        second.Store.Find(1, out var restored);
        await Assert.That(restored!.Method).IsEqualTo("POST");
        await Assert.That(restored.RequestHeaders.Single().Value).IsEqualTo("příklad");
        await Assert.That(await CapturedBodies.TextAsync(restored.ResponseBody!)).IsEqualTo("hello");
        await Assert.That(second.Store.BodyBytes).IsEqualTo(5);
        await Assert.That(_notices).IsEmpty();
    }

    [Test]
    public async Task RestoreAsync_SeveralEarlierRuns_ListsThemInOrder()
    {
        // Arrange
        for (var run = 1; run <= 3; run++)
        {
            var earlier = Start(keep: true);
            await earlier.History.RestoreAsync(CancellationToken.None);
            earlier.Store.BeginRun();
            earlier.Store.Apply(Finished(1) with { Url = $"http://example.test/run{run}", StartedAt = DateTimeOffset.UnixEpoch.AddDays(run) });
            earlier.History.Close();
        }

        // Act
        var last = Start(keep: true);
        await last.History.RestoreAsync(CancellationToken.None);

        // Assert
        await Assert.That(string.Join(' ', last.Store.Captures.Select(capture => $"{capture.Id}:{capture.Url}")))
            .IsEqualTo("1:http://example.test/run1 2:http://example.test/run2 3:http://example.test/run3");
    }

    [Test]
    public async Task RestoreAsync_ListCutShortByACrash_BringsBackTheWholeLines()
    {
        // Arrange
        var crashed = Start(keep: true);
        crashed.Store.Apply(Finished(1) with { ResponseBody = WriteBody(crashed.Storage, "kept") });
        var folder = LeaveBehind(crashed.Storage.Root);
        await File.AppendAllTextAsync(Path.Combine(folder, CaptureIndex.FileName), "{\"id\":2,\"kind\":");

        // Act
        var next = Start(keep: true);
        await next.History.RestoreAsync(CancellationToken.None);

        // Assert
        await Assert.That(next.Store.Captures.Single().Id).IsEqualTo(1);
        await Assert.That(await CapturedBodies.TextAsync(next.Store.Captures.Single().ResponseBody!)).IsEqualTo("kept");
    }

    [Test]
    public async Task RestoreAsync_BodyOutsideTheFolder_LeavesTheFileOut()
    {
        // Arrange
        var outside = Path.Combine(_data, "outside.txt");
        await File.WriteAllTextAsync(outside, "private");
        var folder = Path.Combine(Captures, "saved-1");
        Directory.CreateDirectory(folder);
        using (var index = CaptureIndex.Create(folder))
        {
            index.Append(Finished(1) with { ResponseBody = new CapturedBody(7, IsComplete: true, Path.Combine(folder, "body")) });
        }

        var list = Path.Combine(folder, CaptureIndex.FileName);
        var text = await File.ReadAllTextAsync(list);
        await File.WriteAllTextAsync(list, text.Replace("\"body\"", "\"../../outside.txt\"", StringComparison.Ordinal));

        // Act
        var next = Start(keep: true);
        await next.History.RestoreAsync(CancellationToken.None);

        // Assert
        await Assert.That(text).Contains("\"body\"");
        await Assert.That(next.Store.Captures.Single().ResponseBody!.File).IsNull();
        await Assert.That(File.Exists(outside)).IsTrue();
    }

    [Test]
    public async Task Clear_RestoredAndNewCaptures_DeletesBothForGood()
    {
        // Arrange
        var first = Start(keep: true);
        first.Store.Apply(Finished(1) with { ResponseBody = WriteBody(first.Storage, "old") });
        first.History.Close();
        var second = Start(keep: true);
        await second.History.RestoreAsync(CancellationToken.None);
        second.Store.BeginRun();
        second.Store.Apply(Finished(1) with { ResponseBody = WriteBody(second.Storage, "new") });

        // Act
        second.Store.Clear();
        second.Store.Apply(Finished(2));
        second.History.Close();

        // Assert
        var third = Start(keep: true);
        await third.History.RestoreAsync(CancellationToken.None);
        await Assert.That(third.Store.Captures.Select(capture => capture.Url).ToArray()).IsEquivalentTo(["http://example.test/2"]);
        await Assert.That(Directory.EnumerateFiles(Captures, "*.body", SearchOption.AllDirectories)).IsEmpty();
    }

    [Test]
    public async Task Close_SettingTurnedOff_DeletesEarlierCapturesToo()
    {
        // Arrange
        var first = Start(keep: true);
        first.Store.Apply(Finished(1));
        first.History.Close();
        var second = Start(keep: true);
        await second.History.RestoreAsync(CancellationToken.None);
        second.Store.BeginRun();
        second.Store.Apply(Finished(1));

        // Act
        second.Settings.Update(current => current with { KeepCaptures = false });
        second.History.Close();

        // Assert
        await Assert.That(Directory.EnumerateFileSystemEntries(Captures)).IsEmpty();
    }

    [Test]
    public async Task Close_SettingTurnedOnLater_KeepsWhatWasCapturedBefore()
    {
        // Arrange
        var first = Start(keep: false);
        first.Store.Apply(Finished(1));

        // Act
        first.Settings.Update(current => current with { KeepCaptures = true });
        first.History.Close();

        // Assert
        var second = Start(keep: true);
        await second.History.RestoreAsync(CancellationToken.None);
        await Assert.That(second.Store.Captures.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Close_SettingsLostAndSavedAfresh_LeavesEarlierCapturesForLater()
    {
        // Arrange
        var first = Start(keep: true);
        first.Store.Apply(Finished(1));
        first.History.Close();
        await File.WriteAllTextAsync(SettingsFile, "{ not json");

        // Act
        var second = Start();
        second.Settings.Update(current => current with { SearchHeadersAndBodies = true });
        second.History.Close();
        Start().History.Close();

        // Assert
        var last = Start(keep: true);
        await last.History.RestoreAsync(CancellationToken.None);
        await Assert.That(last.Store.Captures.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Clear_SettingsLost_DeletesEarlierCapturesForGood()
    {
        // Arrange
        var first = Start(keep: true);
        first.Store.Apply(Finished(1) with { ResponseBody = WriteBody(first.Storage, "secret") });
        first.History.Close();
        await File.WriteAllTextAsync(SettingsFile, "{ not json");
        var second = Start();
        await second.History.RestoreAsync(CancellationToken.None);
        var shown = second.Store.Count;
        second.Settings.Update(current => current with { KeepCaptures = true });

        // Act
        second.Store.Clear();
        second.History.Close();

        // Assert
        await Assert.That(shown).IsEqualTo(1);
        var third = Start();
        await third.History.RestoreAsync(CancellationToken.None);
        await Assert.That(third.Store.Count).IsEqualTo(0);
        await Assert.That(Directory.EnumerateFiles(Captures, "*.body", SearchOption.AllDirectories)).IsEmpty();
    }

    [Test]
    public async Task Close_NothingCaptured_LeavesNoFolder()
    {
        // Arrange
        var run = Start(keep: true);

        // Act
        run.History.Close();

        // Assert
        await Assert.That(Directory.EnumerateFileSystemEntries(Captures)).IsEmpty();
    }

    [Test]
    public async Task Constructor_FolderThatCannotBeCreated_TellsTheUser()
    {
        // Arrange
        await File.WriteAllTextAsync(Captures, "a file where the folder belongs");

        // Act
        var run = Start(keep: true);
        run.Store.Apply(Finished(1));

        // Assert
        await Assert.That(_notices).IsEquivalentTo([CaptureHistory.SaveFailed]);
    }

    private static CapturedExchange Finished(long id)
    {
        return new CapturedExchange
        {
            Id = id,
            Kind = CaptureKind.Http,
            State = CaptureState.Completed,
            StartedAt = DateTimeOffset.UnixEpoch.AddSeconds(id),
            Method = "GET",
            Url = $"http://example.test/{id}"
        };
    }

    private static CapturedBody WriteBody(CaptureStorage storage, string text)
    {
        var path = Path.Combine(storage.NextRunFolder(), "1.body");
        File.WriteAllText(path, text);
        return new CapturedBody(text.Length, IsComplete: true, path);
    }

    /// <summary>Copies a folder to the name a desktop that no longer runs would have left, as a crash does.</summary>
    private string LeaveBehind(string folder)
    {
        var left = Path.Combine(Captures, $"desktop-{int.MaxValue}-1-crashed");
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(left, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = File.Create(copy);
            source.CopyTo(target);
        }

        return left;
    }

    /// <summary>Starts a run of the desktop.</summary>
    /// <param name="keep">What the user chose before it started, or null to go by the saved settings.</param>
    private (CaptureStore Store, CaptureStorage Storage, SettingsStore Settings, CaptureHistory History) Start(bool? keep = null)
    {
        var settings = new SettingsStore(NullLogger.Instance, SettingsFile);
        if (keep is not null)
        {
            settings.Update(current => current with { KeepCaptures = keep });
        }

        var storage = CaptureStorage.ForThisProcess(Captures, keepSaved: settings.Current.KeepCaptures is not false);
        var store = new CaptureStore();
        return (store, storage, settings, new CaptureHistory(store, storage, settings, NullLogger.Instance, _notices.Add));
    }
}

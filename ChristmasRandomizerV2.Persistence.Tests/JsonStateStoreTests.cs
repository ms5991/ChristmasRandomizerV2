using System.Text.Json;
using ChristmasRandomizerV2.Core.Persistence;
using Xunit;

namespace ChristmasRandomizerV2.Persistence.Tests;

public sealed class JsonStateStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(
        Path.GetTempPath(), "ChristmasRandomizerV2.Tests", Guid.NewGuid().ToString("N"));

    private string StatePath => Path.Combine(directory, "state.json");
    private JsonStateStore Store => new(directory);

    [Fact]
    public void MissingStoreReturnsEmptyWithoutCreatingDirectory()
    {
        StateSnapshot state = Store.Load();

        Assert.Equal(1, state.SchemaVersion);
        Assert.Null(state.Revision);
        Assert.Null(state.Configuration);
        Assert.Empty(state.Assignments);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void RoundTripUsesCamelCaseAndUpdatesRevision()
    {
        StateSnapshot state = Sample();
        Store.Save(state);
        string firstRevision = state.Revision;
        StateSnapshot loaded = Store.Load();

        Assert.True(Guid.TryParse(firstRevision, out _));
        Assert.Equal(firstRevision, loaded.Revision);
        Assert.Equal("Alice", loaded.Configuration.Names[0].Name);
        Assert.Equal("alice@example.invalid", loaded.Configuration.Names[0].Email);
        Assert.Equal("Bob", loaded.Configuration.Restrictions[0].CannotHave);
        Assert.Equal(state.Assignments[0].RunId, loaded.Assignments[0].RunId);
        Assert.Equal("Bob", loaded.Assignments[0].Mapping[0].Has);
        Assert.Equal("not-sent", loaded.Assignments[0].NotificationStatus);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(StatePath));
        Assert.True(document.RootElement.TryGetProperty("schemaVersion", out _));
        Assert.False(document.RootElement.TryGetProperty("SchemaVersion", out _));

        loaded.Assignments[0].NotificationStatus = "sent";
        Store.Save(loaded);
        Assert.NotEqual(firstRevision, loaded.Revision);
        Assert.Equal("sent", Store.Load().Assignments[0].NotificationStatus);
        AssertNoTemporaryFiles();
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("null")]
    [InlineData("{\"schemaVersion\":2}")]
    [InlineData("{\"assignments\":null}")]
    public void InvalidExistingStateIsNeverOverwritten(string json)
    {
        WriteSyntheticState(json);
        StateSnapshot state = Sample();

        Assert.Throws<InvalidDataException>(() => Store.Load());
        Assert.Throws<InvalidDataException>(() => Store.Save(state));
        Assert.Equal(json, File.ReadAllText(StatePath));
        Assert.Null(state.Revision);
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void StaleWriterCannotReplaceNewerSnapshot()
    {
        JsonStateStore firstStore = Store;
        JsonStateStore secondStore = Store;
        StateSnapshot first = firstStore.Load();
        StateSnapshot second = secondStore.Load();
        firstStore.Save(first);
        string contents = File.ReadAllText(StatePath);

        Assert.Throws<InvalidOperationException>(() => secondStore.Save(second));
        Assert.Null(second.Revision);
        Assert.Equal(contents, File.ReadAllText(StatePath));

        StateSnapshot stale = secondStore.Load();
        string staleRevision = stale.Revision;
        firstStore.Save(first);
        contents = File.ReadAllText(StatePath);
        Assert.Throws<InvalidOperationException>(() => secondStore.Save(stale));
        Assert.Equal(staleRevision, stale.Revision);
        Assert.Equal(contents, File.ReadAllText(StatePath));
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void LockContentionPreservesSnapshotAndCallerRevision()
    {
        StateSnapshot state = Sample();
        Store.Save(state);
        string revision = state.Revision;
        string contents = File.ReadAllText(StatePath);
        using var heldLock = new FileStream(Path.Combine(directory, "state.lock"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Throws<IOException>(() => Store.Save(state));
        Assert.Equal(revision, state.Revision);
        Assert.Equal(contents, File.ReadAllText(StatePath));
        Assert.Equal(revision, Store.Load().Revision);
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void FailedAtomicReplacementCleansUpTemporaryFile()
    {
        if (!OperatingSystem.IsWindows())
            return;

        StateSnapshot state = Sample();
        Store.Save(state);
        string revision = state.Revision;
        string contents = File.ReadAllText(StatePath);
        using var reader = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        Exception failure = Record.Exception(() => Store.Save(state));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.Equal(revision, state.Revision);
        Assert.Equal(contents, File.ReadAllText(StatePath));
        AssertNoTemporaryFiles();
    }

    [Fact]
    public void UnknownCredentialFieldsAreNotPersisted()
    {
        const string sentinel = "synthetic-secret-do-not-persist";
        WriteSyntheticState(
            "{\"schemaVersion\":1,\"credentials\":{\"password\":\"" + sentinel +
            "\"},\"configuration\":{\"names\":[{\"name\":\"Alice\",\"email\":\"alice@example.invalid\"," +
            "\"password\":\"" + sentinel + "\"}],\"restrictions\":[]},\"assignments\":[]}");

        StateSnapshot state = Store.Load();
        Store.Save(state);

        string contents = File.ReadAllText(StatePath);
        Assert.DoesNotContain(sentinel, contents);
        Assert.DoesNotContain("password", contents);
        Assert.DoesNotContain("credentials", contents);
        Assert.Equal("Alice", Store.Load().Configuration.Names[0].Name);
    }

    public static IEnumerable<object[]> InvalidSnapshots()
    {
        yield return new object[] { new StateSnapshot { SchemaVersion = 2 } };
        yield return new object[] { new StateSnapshot { Assignments = null } };
        yield return new object[] { new StateSnapshot
            { Configuration = new StateConfiguration { Names = null } } };
        yield return new object[] { new StateSnapshot
            { Configuration = new StateConfiguration { Restrictions = null } } };
        yield return new object[] { new StateSnapshot
            { Configuration = new StateConfiguration { Names = new() { null } } } };
        yield return new object[] { new StateSnapshot
            { Configuration = new StateConfiguration { Names = new() { new Participant() } } } };
        yield return new object[] { new StateSnapshot
            { Configuration = new StateConfiguration { Restrictions = new() { null } } } };
        yield return new object[] { new StateSnapshot
            { Configuration = new StateConfiguration { Restrictions = new() { new ExcludedPair { Person = "A" } } } } };
        yield return new object[] { new StateSnapshot { Assignments = new() { null } } };
        yield return new object[] { WithAssignment(new AnnualAssignment { Year = 0 }) };
        yield return new object[] { WithAssignment(new AnnualAssignment { Year = 10000 }) };
        yield return new object[] { new StateSnapshot { Assignments = new()
            { new AnnualAssignment { Year = 2026 }, new AnnualAssignment { Year = 2026 } } } };
        yield return new object[] { WithAssignment(new AnnualAssignment { Year = 2026, Mapping = null }) };
        yield return new object[] { WithAssignment(new AnnualAssignment { Year = 2026, Mapping = new() { null } }) };
        yield return new object[] { WithAssignment(new AnnualAssignment
            { Year = 2026, Mapping = new() { new AssignmentPair { Person = "A" } } }) };
        yield return new object[] { WithAssignment(new AnnualAssignment { Year = 2026, NotificationStatus = null }) };
        yield return new object[] { WithAssignment(new AnnualAssignment { Year = 2026, NotificationStatus = "unknown" }) };
        yield return new object[] { WithAssignment(new AnnualAssignment { Year = 2026, NotificationStatus = "failed" }) };
    }

    [Theory]
    [MemberData(nameof(InvalidSnapshots))]
    public void InvalidStructuresAreRejectedOnLoadAndSave(StateSnapshot invalid)
    {
        StateSnapshot original = Sample();
        Store.Save(original);
        string contents = File.ReadAllText(StatePath);
        invalid.Revision = original.Revision;

        Assert.Throws<InvalidDataException>(() => Store.Save(invalid));
        Assert.Equal(original.Revision, invalid.Revision);
        Assert.Equal(contents, File.ReadAllText(StatePath));
        AssertNoTemporaryFiles();

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        WriteSyntheticState(JsonSerializer.Serialize(invalid, options));
        Assert.Throws<InvalidDataException>(() => Store.Load());
    }

    [Theory]
    [InlineData(1, "not-sent")]
    [InlineData(9999, "sent")]
    [InlineData(2026, "started")]
    public void SupportedBoundaryYearsAndStatusesRoundTrip(int year, string status)
    {
        StateSnapshot state = WithAssignment(new AnnualAssignment { Year = year, NotificationStatus = status });
        Store.Save(state);
        Assert.Equal(year, Store.Load().Assignments[0].Year);
        Assert.Equal(status, Store.Load().Assignments[0].NotificationStatus);
    }

    [Fact]
    public void NotificationTransitionsAreDurableWithoutChangingAssignment()
    {
        StateSnapshot state = Sample();
        Store.Save(state);
        Guid runId = state.Assignments[0].RunId;
        string previousRevision = state.Revision;

        foreach (string status in new[] { "started", "sent" })
        {
            state = Store.Load();
            state.Assignments[0].NotificationStatus = status;
            Store.Save(state);

            StateSnapshot persisted = Store.Load();
            Assert.Equal(status, persisted.Assignments[0].NotificationStatus);
            Assert.Equal(runId, persisted.Assignments[0].RunId);
            Assert.Equal("Alice", persisted.Assignments[0].Mapping[0].Person);
            Assert.Equal("Bob", persisted.Assignments[0].Mapping[0].Has);
            Assert.NotEqual(previousRevision, persisted.Revision);
            previousRevision = persisted.Revision;
        }

        AssertNoTemporaryFiles();
    }

    [Fact]
    public void OverrideChainRetainsOriginalMappingsAndDeliveryStatusesAcrossReloads()
    {
        StateSnapshot state = Sample();
        var original = state.Assignments[0];
        original.NotificationStatus = "sent";
        var replacement = new AnnualAssignment
        {
            Year = original.Year,
            RunId = Guid.NewGuid(),
            Mapping = new() { new AssignmentPair { Person = "Alice", Has = "Casey" } }
        };
        original.OverriddenByRunId = replacement.RunId;
        state.Assignments.Add(replacement);
        Store.Save(state);

        var loaded = Store.Load();
        var archived = Assert.Single(loaded.Assignments, a => a.OverriddenByRunId.HasValue);
        var current = Assert.Single(loaded.Assignments, a => !a.OverriddenByRunId.HasValue);
        Assert.Equal(original.RunId, archived.RunId);
        Assert.Equal(current.RunId, archived.OverriddenByRunId);
        Assert.Equal("sent", archived.NotificationStatus);
        Assert.Equal("Bob", archived.Mapping[0].Has);
        Assert.Equal("not-sent", current.NotificationStatus);
        Assert.Equal("Casey", current.Mapping[0].Has);
        Assert.Contains("\"overriddenByRunId\"", File.ReadAllText(StatePath));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("self")]
    [InlineData("cycle")]
    [InlineData("different-year")]
    [InlineData("duplicate-id")]
    [InlineData("empty-link")]
    public void InvalidOverrideLinksAreRejected(string problem)
    {
        var original = new AnnualAssignment { Year = 2026, RunId = Guid.NewGuid() };
        var successor = new AnnualAssignment { Year = 2026, RunId = Guid.NewGuid() };
        original.OverriddenByRunId = successor.RunId;
        switch (problem)
        {
            case "missing": original.OverriddenByRunId = Guid.NewGuid(); break;
            case "self": original.OverriddenByRunId = original.RunId; break;
            case "cycle": successor.OverriddenByRunId = original.RunId; break;
            case "different-year": successor.Year = 2027; break;
            case "duplicate-id": successor.RunId = original.RunId; break;
            case "empty-link": original.OverriddenByRunId = Guid.Empty; break;
        }
        var state = new StateSnapshot { Assignments = new() { original, successor } };
        Assert.Throws<InvalidDataException>(() => Store.Save(state));
        Assert.False(File.Exists(StatePath));
        WriteSyntheticState(JsonSerializer.Serialize(state,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Assert.Throws<InvalidDataException>(() => Store.Load());
    }

    [Fact]
    public void LegacyEmailBackfillIsInMemoryOnReadAndPersistsOnceOnNextSave()
    {
        const string legacy = """
            {"schemaVersion":1,"assignments":[
              {"year":2025,"notificationStatus":"not-sent","mapping":[]},
              {"year":2026,"notificationStatus":"started","mapping":[]},
              {"year":2027,"notificationStatus":"not-sent","mapping":[]}
            ]}
            """;
        WriteSyntheticState(legacy);

        var loaded = Store.Load();

        Assert.Equal(legacy, File.ReadAllText(StatePath));
        Assert.Equal(new[] { "sent", "sent", "not-sent" },
            loaded.Assignments.Select(a => a.NotificationStatus));
        Assert.Equal(2026, loaded.EmailStatusBackfilledThroughYear);
        Store.Save(loaded);
        Assert.Equal(2026, Store.Load().EmailStatusBackfilledThroughYear);
        loaded.Assignments.Single(a => a.Year == 2026).NotificationStatus = "not-sent";
        Store.Save(loaded);
        Assert.Equal("not-sent", Store.Load().Assignments.Single(a => a.Year == 2026).NotificationStatus);
    }

    private static StateSnapshot WithAssignment(AnnualAssignment assignment) =>
        new() { Assignments = new() { assignment } };

    private static StateSnapshot Sample() => new()
    {
        Configuration = new StateConfiguration
        {
            Names = new() { new Participant { Name = "Alice", Email = "alice@example.invalid" } },
            Restrictions = new() { new ExcludedPair { Person = "Alice", CannotHave = "Bob" } }
        },
        Assignments = new()
        {
            new AnnualAssignment
            {
                Year = 2026,
                RunId = Guid.NewGuid(),
                Mapping = new() { new AssignmentPair { Person = "Alice", Has = "Bob" } }
            }
        }
    };

    private void WriteSyntheticState(string json)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(StatePath, json);
    }

    private void AssertNoTemporaryFiles() =>
        Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}

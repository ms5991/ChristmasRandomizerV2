using ChristmasRandomizerV2.ConsoleApp;
using ChristmasRandomizerV2.Core.Persistence;
using Xunit;

namespace ChristmasRandomizerV2.Tool.Tests;

public sealed class CliApplicationTests
{
    [Fact]
    public void OneYearExcludesOnlyPreviousCalendarYearAndExplicitDirectionalRestrictions()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2025, 1));
        store.State.Assignments.Add(Annual(2024, 3));
        store.State.Configuration.Restrictions.Add(new ExcludedPair { Person = "a", CannotHave = "c" });
        var result = Run(store, "generate", "--year", "2026");
        Assert.Equal(0, result.Code);
        var generated = store.State.Assignments.Single(a => a.Year == 2026);
        Assert.DoesNotContain(generated.Mapping, p => p.Person == "A" && p.Has == "B");
        Assert.DoesNotContain(generated.Mapping, p => p.Person == "A" && p.Has == "C");
        Assert.Contains(generated.Mapping, p => p.Person == "A" && p.Has == "D");
        Assert.StartsWith("Possible valid assignments: 1" + Environment.NewLine, result.Output);
        Assert.DoesNotContain(" -> ", result.Output);
        Assert.Equal(1, store.Saves);
    }

    [Theory]
    [InlineData(0, false, 9)]
    [InlineData(1, false, 2)]
    [InlineData(2, false, 1)]
    [InlineData(0, true, 9)]
    [InlineData(1, true, 2)]
    [InlineData(2, true, 1)]
    public void GenerationPrintsExactCountForSelectedHistoryBeforeResults(int historyYears, bool dryRun, int expected)
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2024, 2));
        if (historyYears > 0)
            store.State.Assignments.Add(Annual(2025, 1));
        var args = new List<string>
        {
            "generate", "--year", "2026", "--allow-missing-history",
            "--exclude-years", historyYears == 2 ? "2" : "1"
        };
        if (dryRun) args.Add("--dry-run");

        var result = Run(store, args.ToArray());

        Assert.Equal(0, result.Code);
        using var lines = new StringReader(result.Output);
        Assert.Equal($"Possible valid assignments: {expected}", lines.ReadLine());
        Assert.StartsWith(dryRun ? "Dry run:" : "Saved 2026:", lines.ReadLine());
        Assert.Equal(dryRun ? 0 : 1, store.Saves);
    }

    [Fact]
    public void TwoYearsUnionBothCalendarYears()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2025, 1));
        store.State.Assignments.Add(Annual(2024, 2));
        Assert.Equal(0, Run(store, "generate", "--year", "2026", "--exclude-years", "2").Code);
        Assert.Equal(Annual(2026, 3).Mapping.Select(p => (p.Person, p.Has)),
            store.State.Assignments.Single(a => a.Year == 2026).Mapping
                .OrderBy(p => p.Person).Select(p => (p.Person, p.Has)));
    }

    [Fact]
    public void MissingCalendarYearIsNotReplacedByLatestAvailableHistory()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2023, 1));
        var failure = Run(store, "generate", "--year", "2026");
        Assert.Equal(1, failure.Code);
        Assert.Contains("2025", failure.Error);
        Assert.Contains("--allow-missing-history", failure.Error);
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, Run(store, "generate", "--year", "2026", "--allow-missing-history").Code);
    }

    [Fact]
    public void BothMissingYearsRequireExplicitOverride()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2025, 1));
        Assert.Equal(1, Run(store, "generate", "--year", "2026", "--exclude-years", "2").Code);
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, Run(store, "generate", "--year", "2026", "--exclude-years", "2",
            "--allow-missing-history").Code);
    }

    [Fact]
    public void DepartedHistoricalParticipantsAreIgnoredAndCaseIsCanonical()
    {
        var store = Configured();
        store.State.Assignments.Add(new AnnualAssignment
        {
            Year = 2025,
            RunId = Guid.NewGuid(),
            Mapping = [
                Pair("a", "Left"), Pair("Left", "a"), Pair("b", "Gone"),
                Pair("Gone", "b"), Pair("c", "d"), Pair("d", "c")
            ]
        });
        Assert.Equal(0, Run(store, "generate", "--year", "2026").Code);
        var mapping = store.State.Assignments.Single(a => a.Year == 2026).Mapping;
        Assert.All(mapping, p => Assert.Contains(p.Person, new[] { "A", "B", "C", "D" }));
        Assert.DoesNotContain(mapping, p => p.Person == "C" && p.Has == "D");
        Assert.DoesNotContain(mapping, p => p.Person == "D" && p.Has == "C");
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("started")]
    public void EmailedOrPossiblyEmailedYearRequiresForce(string status)
    {
        var store = Configured();
        var original = Annual(2026, 1);
        original.NotificationStatus = status;
        store.State.Assignments.Add(original);
        var result = Run(store, "generate", "--year", "2026", "--allow-missing-history");
        Assert.Equal(1, result.Code);
        Assert.Contains("--force", result.Error);
        Assert.Contains("--dry-run", result.Error);
        Assert.Equal(0, store.Saves);
        Assert.Same(original, Assert.Single(store.State.Assignments));
    }

    [Fact]
    public void UnemailedRunsAreDiscardedWhenReplacedWithoutForce()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2024, 2));
        store.State.Assignments.Add(Annual(2025, 1));
        var original = Annual(2026, 1);
        store.State.Assignments.Add(original);

        for (int i = 0; i < 2; i++)
        {
            var result = RunWithInput(store, null, new FakeSender(),
                "generate", "--year", "2026", "--exclude-years", "2");
            Assert.Equal(0, result.Code);
            Assert.DoesNotContain("Are you sure?", result.Output);
        }

        var runs = store.State.Assignments.Where(a => a.Year == 2026).ToList();
        var current = Assert.Single(runs);
        Assert.NotEqual(original.RunId, current.RunId);
        Assert.Null(current.OverriddenByRunId);
        Assert.Equal("not-sent", current.NotificationStatus);
        Assert.Equal(2, store.Saves);
    }

    [Theory]
    [InlineData("y", "not-sent")]
    [InlineData(" YES ", "sent")]
    [InlineData("Y", "started")]
    public void ConfirmedForceReplacesOnlyRequestedYearWithNewRunAndNoNotifications(string answer, string status)
    {
        var store = Configured();
        var previous = Annual(2025, 1);
        store.State.Assignments.Add(Annual(2024, 2));
        store.State.Assignments.Add(previous);
        var original = Annual(2026, 1);
        original.NotificationStatus = status;
        store.State.Assignments.Add(original);
        var sender = new FakeSender();

        var result = RunWithInput(store, answer, sender,
            "generate", "--year", "2026", "--exclude-years", "2", "--force");

        Assert.Equal(0, result.Code);
        var replacement = Assert.Single(store.State.Assignments, a => a.Year == 2026 && !a.OverriddenByRunId.HasValue);
        Assert.NotEqual(original.RunId, replacement.RunId);
        Assert.Equal("not-sent", replacement.NotificationStatus);
        Assert.Equal(Annual(2026, 3).Mapping.Select(p => (p.Person, p.Has)),
            replacement.Mapping.OrderBy(p => p.Person).Select(p => (p.Person, p.Has)));
        Assert.Same(previous, store.State.Assignments.Single(a => a.Year == 2025));
        Assert.Equal(status == "not-sent" ? 3 : 4, store.State.Assignments.Count);
        if (status == "not-sent")
            Assert.DoesNotContain(store.State.Assignments, a => a.RunId == original.RunId);
        else
        {
            var retained = Assert.Single(store.State.Assignments, a => a.RunId == original.RunId);
            Assert.Equal(replacement.RunId, retained.OverriddenByRunId);
            Assert.Equal(status, retained.NotificationStatus);
            Assert.Equal(original.Mapping, retained.Mapping);
        }
        Assert.Null(original.OverriddenByRunId);
        Assert.Equal(1, store.Saves);
        Assert.Contains("Are you sure?", result.Output);
        Assert.Contains("cannot be recalled", result.Output);
        Assert.DoesNotContain(" -> ", result.Output);
        Assert.Equal(0, sender.Prepares);
        Assert.Equal(0, sender.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("n")]
    [InlineData("no")]
    [InlineData("sure")]
    public void ForceRequiresExplicitAffirmativeConfirmation(string answer)
    {
        var store = Configured();
        var original = Annual(2026, 1);
        original.NotificationStatus = "sent";
        store.State.Assignments.Add(original);
        var result = RunWithInput(store, answer, new FakeSender(),
            "generate", "--year", "2026", "--allow-missing-history", "--force");

        Assert.Equal(1, result.Code);
        Assert.Contains("cancelled", result.Error);
        Assert.Same(original, Assert.Single(store.State.Assignments));
        Assert.Equal("sent", original.NotificationStatus);
        Assert.Equal(0, store.Saves);
    }

    [Theory]
    [InlineData("not-sent", false)]
    [InlineData("sent", false)]
    [InlineData("started", false)]
    [InlineData("not-sent", true)]
    [InlineData("sent", true)]
    [InlineData("started", true)]
    public void DryRunAlwaysPreviewsWithoutConfirmationOrReplacingSavedAssignments(string status, bool force)
    {
        var store = Configured();
        var original = Annual(2026, 1);
        original.NotificationStatus = status;
        store.State.Assignments.Add(original);
        var sender = new FakeSender();
        var args = new List<string>
            { "generate", "--year", "2026", "--allow-missing-history", "--dry-run" };
        if (force) args.Add("--force");
        var result = RunWithInput(store, null, sender, args.ToArray());

        Assert.Equal(0, result.Code);
        Assert.DoesNotContain("Are you sure?", result.Output);
        Assert.Contains(" -> ", result.Output);
        Assert.Same(original, Assert.Single(store.State.Assignments));
        Assert.Equal(status, original.NotificationStatus);
        Assert.Null(original.OverriddenByRunId);
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, sender.Prepares);
        Assert.Equal(0, sender.Calls);
    }

    [Fact]
    public void ShowListAndNotifyUseOnlyCurrentRunAndPreserveArchivedDeliveryStatus()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2024, 2));
        store.State.Assignments.Add(Annual(2025, 1));
        var original = Annual(2026, 1);
        original.NotificationStatus = "sent";
        store.State.Assignments.Add(original);
        Assert.Equal(0, RunWithInput(store, "yes", new FakeSender(),
            "generate", "--year", "2026", "--exclude-years", "2", "--force").Code);
        var current = Assert.Single(store.State.Assignments, a => a.Year == 2026 && !a.OverriddenByRunId.HasValue);

        var shown = Run(store, "show", "--year", "2026");
        Assert.Equal(0, shown.Code);
        Assert.Contains("A -> D", shown.Output);
        Assert.DoesNotContain("A -> B", shown.Output);
        var listed = Run(store, "list");
        Assert.Equal(0, listed.Code);
        Assert.Contains(current.RunId.ToString(), listed.Output);
        Assert.DoesNotContain(original.RunId.ToString(), listed.Output);
        var sender = new FakeSender
        {
            OnSend = messages => Assert.All(messages, m => Assert.Equal(current.RunId, m.RunId))
        };
        Assert.Equal(0, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(1, sender.Calls);
        Assert.All(store.State.Assignments.Where(a => a.Year == 2026),
            a => Assert.Equal("sent", a.NotificationStatus));
        Assert.Equal(current.RunId, store.State.Assignments.Single(a => a.RunId == original.RunId).OverriddenByRunId);
    }

    [Fact]
    public void CalendarExclusionsUseCurrentRunRatherThanOverriddenRuns()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2024, 2));
        store.State.Assignments.Add(Annual(2025, 1));
        store.State.Assignments.Add(Annual(2026, 1));
        Assert.Equal(0, Run(store, "generate", "--year", "2026", "--exclude-years", "2").Code);
        store.State.Configuration.Restrictions.Add(new ExcludedPair { Person = "A", CannotHave = "C" });

        var result = Run(store, "generate", "--year", "2027");

        Assert.Equal(0, result.Code);
        Assert.Contains(store.State.Assignments.Single(a => a.Year == 2027).Mapping,
            p => p.Person == "A" && p.Has == "B");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForceDoesNotBypassMissingHistoryOrImpossibleRestrictions(bool impossible)
    {
        var store = Configured();
        var original = Annual(2026, 1);
        store.State.Assignments.Add(original);
        if (impossible)
            store.State.Configuration.Restrictions = new[] { "B", "C", "D" }
                .Select(n => new ExcludedPair { Person = "A", CannotHave = n }).ToList();
        string[] args = impossible
            ? ["generate", "--year", "2026", "--force", "--allow-missing-history"]
            : ["generate", "--year", "2026", "--force"];
        var result = RunWithInput(store, "yes", new FakeSender(), args);

        Assert.Equal(1, result.Code);
        Assert.Contains(impossible ? "No valid assignment" : "Missing history", result.Error);
        if (impossible)
            Assert.Contains("Possible valid assignments: 0" + Environment.NewLine, result.Output);
        Assert.Same(original, Assert.Single(store.State.Assignments));
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void ForceAlsoRequiresConfirmationForAnUnsavedYear()
    {
        var store = Configured();
        var result = RunWithInput(store, null, new FakeSender(),
            "generate", "--year", "2026", "--force", "--allow-missing-history");
        Assert.Equal(1, result.Code);
        Assert.Contains("Are you sure?", result.Output);
        Assert.Empty(store.State.Assignments);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void DryRunPrintsAssignmentsWithoutSavingOrSending()
    {
        var store = Configured();
        var sender = new FakeSender();
        var result = Run(store, sender, "generate", "--allow-missing-history", "--dry-run");
        Assert.Equal(0, result.Code);
        Assert.Contains(" -> ", result.Output);
        Assert.Empty(store.State.Assignments);
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, sender.Calls);
    }

    [Fact]
    public void DefaultYearUsesInjectedLocalClock()
    {
        var store = Configured();
        Assert.Equal(0, Run(store, "generate", "--allow-missing-history").Code);
        Assert.Equal(2026, Assert.Single(store.State.Assignments).Year);
    }

    [Fact]
    public void UnsupportedResidualGroupFailsClearlyWithoutSaving()
    {
        var store = Configured();
        store.State.Configuration.Names = Enumerable.Range(1, 21)
            .Select(i => new Participant { Name = $"Synthetic{i}", Email = $"synthetic{i}@example.org" }).ToList();
        var result = Run(store, "generate", "--allow-missing-history");
        Assert.Equal(1, result.Code);
        Assert.Contains("20 residual participants", result.Error);
        Assert.Empty(store.State.Assignments);
        Assert.Equal(0, store.Saves);
    }

    [Theory]
    [InlineData("generate", "--year")]
    [InlineData("generate", "--year", "2026", "--year", "2027")]
    [InlineData("generate", "--year", "0")]
    [InlineData("generate", "--year", "abc")]
    [InlineData("generate", "--exclude-years", "3")]
    [InlineData("generate", "--unknown")]
    [InlineData("generate", "--force", "--force")]
    [InlineData("show", "--year", "2026", "--force")]
    [InlineData("import", "--year", "2026", "--file", "synthetic.json", "--force")]
    [InlineData("notify", "--year", "2026", "--send", "--force")]
    [InlineData("show")]
    [InlineData("notify", "--year", "2026")]
    [InlineData("notify", "--year", "2026", "--send")]
    [InlineData("notify", "--year", "2026", "--send", "--file")]
    [InlineData("notify", "--year", "2026", "--send", "--file", "synthetic.json", "--file", "other.json")]
    [InlineData("list", "--dry-run")]
    [InlineData("init", "extra")]
    [InlineData("unknown")]
    [InlineData("import-config")]
    [InlineData("import", "--year", "2026")]
    [InlineData("path", "--data-dir")]
    [InlineData("--data-dir", "synthetic", "path", "--data-dir", "other")]
    public void InvalidArgumentsFailWithoutWrites(params string[] args)
    {
        var store = Configured();
        var result = Run(store, args);
        Assert.Equal(1, result.Code);
        Assert.NotEmpty(result.Error);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void GlobalDirectoryIsAcceptedInEitherPositionWithoutLoadingState()
    {
        var store = Configured();
        var first = Run(store, "--data-dir", "synthetic-state", "path");
        var last = Run(store, "path", "--data-dir", "synthetic-state");
        Assert.Equal(0, first.Code);
        Assert.Equal(first.Output, last.Output);
        Assert.Equal(Path.GetFullPath("synthetic-state"), first.Output.Trim());
        Assert.Equal(0, store.Loads);
    }

    [Fact]
    public void InitCreatesSafeTemplateAndRefusesOverwrite()
    {
        var store = new MemoryStore();
        Assert.Equal(0, Run(store, "init").Code);
        Assert.All(store.State.Configuration.Names, p => Assert.EndsWith("@example.invalid", p.Email));
        Assert.Equal(1, Run(store, "init").Code);
        Assert.Equal(1, store.Saves);
    }

    [Fact]
    public void ConfigImportKeepsEmailSettingsOutOfStateAndPreservesHistory()
    {
        using var file = new SyntheticFile("""
            {"names":[{"name":"A","email":"a@example.org"},{"name":"B","email":"b@example.org"}],
             "restrictions":[{"person":"a","cannotHave":"B"}],
             "email":{"username":"synthetic-secret","password":"synthetic-password","smtpServer":"synthetic-host"}}
            """);
        var store = Configured();
        store.State.Assignments.Add(Annual(2023, 1));
        var result = Run(store, "import-config", "--file", file.Path);
        Assert.Equal(0, result.Code);
        Assert.Equal(2, store.State.Configuration.Names.Count);
        Assert.Single(store.State.Assignments);
        Assert.DoesNotContain("synthetic-secret", result.Output + result.Error);
        Assert.DoesNotContain("synthetic-password", System.Text.Json.JsonSerializer.Serialize(store.State));
    }

    [Theory]
    [InlineData("""{"names":[{"name":"A"},{"name":"a"}],"restrictions":[]}""")]
    [InlineData("""{"names":[{"name":"A"},{"name":"B"}],"restrictions":[{"person":"A","cannotHave":"Missing"}]}""")]
    [InlineData("""{"names":[{"name":" A"},{"name":"B"}],"restrictions":[]}""")]
    [InlineData("""{"names":null,"restrictions":[]}""")]
    [InlineData("""{"names":[{"name":"A"},{"name":"B"}],"restrictions":null}""")]
    [InlineData("""{"names":[{"name":"A"},{"name":"B"}],"email":{"password":"synthetic-secret"}""")]
    public void InvalidConfigImportsAreSanitizedAndDoNotSave(string json)
    {
        using var file = new SyntheticFile(json);
        var store = Configured();
        var result = Run(store, "import-config", "--file", file.Path);
        Assert.Equal(1, result.Code);
        Assert.Equal(0, store.Saves);
        Assert.Contains(file.Path, result.Error);
        Assert.DoesNotContain("synthetic-secret", result.Error);
    }

    [Theory]
    [InlineData("""{"names":[{"name":"PrivateRecipient"},{"name":"privaterecipient"}],"restrictions":[]}""",
        "names[1].name duplicates")]
    [InlineData("""{"names":[{"name":"PrivateRecipient"},{"name":"Other"}],"restrictions":[{"person":"PrivateRecipient","cannotHave":"Missing"}]}""",
        "restrictions[0]")]
    public void ConfigValidationIdentifiesFileAndEntryWithoutDisclosingValues(string json, string problem)
    {
        using var directory = new SyntheticDirectory();
        string path = Path.Combine(directory.Path, "config.json");
        File.WriteAllText(path, json);
        var store = Configured();
        var result = Run(store, "list", "--data-dir", directory.Path);

        Assert.Equal(1, result.Code);
        Assert.Contains(path, result.Error);
        Assert.Contains(problem, result.Error);
        Assert.DoesNotContain("PrivateRecipient", result.Error);
        Assert.DoesNotContain("Missing", result.Error);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void JsonErrorsIncludeOneBasedLocationWithoutRawJsonOrPropertyPaths()
    {
        using var file = new SyntheticFile("{\n\"names\": \"synthetic-secret\"\n}");
        var result = Run(Configured(), "import-config", "--file", file.Path);

        Assert.Equal(1, result.Code);
        Assert.Contains(file.Path, result.Error);
        Assert.Contains("incorrect JSON value type", result.Error);
        Assert.Contains("Line 2, byte", result.Error);
        Assert.Contains("(1-based)", result.Error);
        Assert.DoesNotContain("synthetic-secret", result.Error);
    }

    [Theory]
    [InlineData("""{"mapping":[{"person":"PrivateRecipient","has":"PrivateRecipient"},{"person":"Other","has":"PrivateRecipient"}]}""",
        "mapping[0] contains a self assignment")]
    [InlineData("""{"mapping":[{"person":"PrivateRecipient","has":"Other"},{"person":"privaterecipient","has":"Third"}]}""",
        "mapping[1].person duplicates")]
    [InlineData("""{"mapping":[{"person":"PrivateRecipient","has":"Other"},{"person":"Third","has":"Other"}]}""",
        "mapping[1].has duplicates")]
    public void HistoryValidationIdentifiesFileAndProblemWithoutAssignments(string json, string problem)
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        string path = Path.Combine(directory.Path, "years", "2025.json");
        File.WriteAllText(path, json);
        var store = Configured();
        var result = Run(store, "list", "--data-dir", directory.Path);

        Assert.Equal(1, result.Code);
        Assert.Contains(path, result.Error);
        Assert.Contains(problem, result.Error);
        Assert.DoesNotContain("PrivateRecipient", result.Error);
        Assert.Equal(0, store.Saves);
    }

    [Theory]
    [InlineData("{\n\"synthetic-secret\":", "Line 2, byte")]
    [InlineData("""{"assignments":[{"year":2025,"notificationStatus":"synthetic-secret"}]}""",
        "assignments[0].notificationStatus")]
    public void StateErrorsReachCliWithFileAndSafeReason(string json, string problem)
    {
        using var directory = new SyntheticDirectory();
        string path = Path.Combine(directory.Path, "state.json");
        File.WriteAllText(path, json);
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(1, CliApplication.Run(["list", "--data-dir", directory.Path], output, error));
        Assert.Contains(path, error.ToString());
        Assert.Contains(problem, error.ToString());
        Assert.DoesNotContain("synthetic-secret", error.ToString());
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void LockedImportReportsFileAccessProblemWithoutSaving()
    {
        using var file = new SyntheticFile("{}");
        using var held = new FileStream(file.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var store = Configured();
        var result = Run(store, "import-config", "--file", file.Path);

        Assert.Equal(1, result.Code);
        Assert.Contains(file.Path, result.Error);
        Assert.Contains("Unable to access the file", result.Error);
        Assert.Equal(0, store.Saves);
    }

    [Theory]
    [InlineData("""{"email":{}}""", "email.smtpServer")]
    [InlineData("""{"email":{"smtpServer":"smtp.example.org","username":"synthetic-secret"}}""", "email.username")]
    [InlineData("""{"email":{"smtpServer":"smtp.example.org","username":"sender@example.org"}}""", "email.password")]
    [InlineData("""{"email":{"smtpServer":"smtp.example.org","username":"sender@example.org","password":"synthetic-secret","port":65536}}""",
        "email.port")]
    public void SmtpPreflightIdentifiesFileAndInvalidFieldWithoutSettings(string json, string problem)
    {
        using var file = new SyntheticFile(json);
        var store = Configured();
        store.State.Assignments.Add(Annual(2026, 1));
        var sender = new SmtpNotificationSender(file.Path, (_, _) =>
            throw new InvalidOperationException("Delivery must not be attempted."));
        var result = Run(store, sender, "notify", "--year", "2026", "--send", "--file", file.Path);

        Assert.Equal(1, result.Code);
        Assert.Contains(file.Path, result.Error);
        Assert.Contains(problem, result.Error);
        Assert.Contains("preflight", result.Error);
        Assert.DoesNotContain("synthetic-secret", result.Error);
        Assert.DoesNotContain("sender@example.org", result.Error);
        Assert.Equal(0, store.Saves);
        Assert.Equal("not-sent", store.State.Assignments.Single().NotificationStatus);
    }

    [Fact]
    public void HistoricalImportAllowsDepartedNamesButRefusesExistingYear()
    {
        using var file = new SyntheticFile("""{"mapping":[{"person":"Departed","has":"Other"},{"person":"Other","has":"Departed"}]}""");
        var store = Configured();
        Assert.Equal(0, Run(store, "import", "--year", "2020", "--file", file.Path).Code);
        Assert.Equal("sent", Assert.Single(store.State.Assignments).NotificationStatus);
        Assert.Equal(1, Run(store, "import", "--year", "2020", "--file", file.Path).Code);
        Assert.Equal(1, store.Saves);
    }

    [Theory]
    [InlineData("""{"mapping":[{"person":"A","has":"A"},{"person":"B","has":"B"}]}""")]
    [InlineData("""{"mapping":[{"person":"A","has":"B"},{"person":"a","has":"C"}]}""")]
    [InlineData("""{"mapping":[{"person":"A","has":"B"},{"person":"C","has":"B"}]}""")]
    [InlineData("""{"mapping":[{"person":"A","has":"B"},{"person":"B","has":"C"}]}""")]
    [InlineData("""{"mapping":[]}""")]
    [InlineData("""{"mapping":null}""")]
    [InlineData("""{"mapping":[null,{"person":"B","has":"A"}]}""")]
    [InlineData("""{"year":2024,"mapping":[{"person":"A","has":"B"},{"person":"B","has":"A"}]}""")]
    [InlineData("""{"runId":"00000000-0000-0000-0000-000000000000","mapping":[{"person":"A","has":"B"},{"person":"B","has":"A"}]}""")]
    [InlineData("""{"notificationStatus":"unknown","mapping":[{"person":"A","has":"B"},{"person":"B","has":"A"}]}""")]
    [InlineData("""{"overriddenByRunId":"11111111-1111-1111-1111-111111111111","mapping":[{"person":"A","has":"B"},{"person":"B","has":"A"}]}""")]
    public void InvalidHistoryCannotBeImported(string json)
    {
        using var file = new SyntheticFile(json);
        var store = Configured();
        var result = Run(store, "import", "--year", "2025", "--file", file.Path);
        Assert.Equal(1, result.Code);
        Assert.Contains(file.Path, result.Error);
        Assert.Empty(store.State.Assignments);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void ShowIsExplicitAndListContainsMetadataOnly()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2025, 1));
        var list = Run(store, "list");
        Assert.Equal(0, list.Code);
        Assert.Contains("2025: 4 assignments; not-sent", list.Output);
        Assert.DoesNotContain(" -> ", list.Output);
        Assert.Contains("A -> B", Run(store, "show", "--year", "2025").Output);
        Assert.Equal(1, Run(store, "show", "--year", "2000").Code);
    }

    [Fact]
    public void NotifyPersistsStartedBeforeSendingAndSentAfterwards()
    {
        var store = Configured();
        var annual = Annual(2026, 1);
        store.State.Assignments.Add(annual);
        var sender = new FakeSender
        {
            OnSend = messages =>
            {
                Assert.Equal(new[] { "started" }, store.SavedStatuses);
                Assert.Equal("started", annual.NotificationStatus);
                Assert.All(messages, m =>
                {
                    Assert.Equal(2026, m.Year);
                    Assert.Equal(annual.RunId, m.RunId);
                });
            }
        };
        Assert.Equal(0, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(new[] { "started", "sent" }, store.SavedStatuses);
        Assert.Equal(1, sender.Calls);
        Assert.Equal(1, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(1, sender.Calls);
    }

    [Fact]
    public void NotificationFailureRemainsStartedAndRefusesRetryWithSanitizedError()
    {
        var store = Configured();
        var annual = Annual(2026, 1);
        store.State.Assignments.Add(annual);
        var sender = new FakeSender { OnSend = _ => throw new Exception("synthetic-password") };
        var result = Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json");
        Assert.Equal(1, result.Code);
        Assert.Contains("manual resolution", result.Error);
        Assert.DoesNotContain("synthetic-password", result.Error);
        Assert.Equal("started", annual.NotificationStatus);
        Assert.Equal(1, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(1, sender.Calls);
        Assert.Equal(new[] { "started" }, store.SavedStatuses);
    }

    [Fact]
    public void InvalidEmailAnywherePreventsAllSendingAndStatusWrites()
    {
        var store = Configured();
        store.State.Configuration.Names.Last().Email = "not-an-address";
        store.State.Assignments.Add(Annual(2026, 1));
        var sender = new FakeSender();
        Assert.Equal(1, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(0, sender.Calls);
        Assert.Equal(0, store.Saves);
        Assert.Equal("not-sent", store.State.Assignments.Single().NotificationStatus);
    }

    [Fact]
    public void FailureToPersistStartedPreventsSending()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2026, 1));
        store.FailOnSave = 1;
        var sender = new FakeSender();
        Assert.Equal(1, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(0, sender.Calls);
    }

    [Fact]
    public void PreflightFailureLeavesNotSentWithoutSavingOrSending()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2026, 1));
        var sender = new FakeSender { OnPrepare = _ => throw new Exception("synthetic-secret") };
        var result = Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json");
        Assert.Equal(1, result.Code);
        Assert.Contains("preflight", result.Error);
        Assert.DoesNotContain("synthetic-secret", result.Error);
        Assert.Equal(1, sender.Prepares);
        Assert.Equal(0, sender.Calls);
        Assert.Equal(0, store.Saves);
        Assert.Equal("not-sent", store.State.Assignments.Single().NotificationStatus);
    }

    [Fact]
    public void DepartedGiftRecipientPreventsNotificationBeforePreflight()
    {
        var store = Configured();
        store.State.Assignments.Add(new AnnualAssignment
        {
            Year = 2020,
            RunId = Guid.NewGuid(),
            Mapping = [Pair("A", "Departed"), Pair("Departed", "A")]
        });
        var sender = new FakeSender();
        Assert.Equal(1, Run(store, sender, "notify", "--year", "2020", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(0, sender.Prepares);
        Assert.Equal(0, sender.Calls);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void RealJsonStorePersistsStartedBeforeSendThenSent()
    {
        using var directory = new SyntheticDirectory();
        var store = new JsonStateStore(directory.Path);
        var initial = Configured().State;
        initial.Assignments.Add(Annual(2026, 1));
        store.Save(initial);
        var sender = new FakeSender
        {
            OnPrepare = _ => Assert.Equal("not-sent", store.Load().Assignments.Single().NotificationStatus),
            OnSend = _ => Assert.Equal("started", store.Load().Assignments.Single().NotificationStatus)
        };
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CliApplication.Run(["notify", "--year", "2026", "--send", "--file", "synthetic.json"],
            output, error, store, sender));
        Assert.Equal(1, sender.Calls);
        Assert.Equal("sent", new JsonStateStore(directory.Path).Load().Assignments.Single().NotificationStatus);
        string historyPath = Path.Combine(directory.Path, "years", "2026.json");
        using var history = System.Text.Json.JsonDocument.Parse(File.ReadAllText(historyPath));
        Assert.Equal(2026, history.RootElement.GetProperty("year").GetInt32());
        Assert.Equal(initial.Assignments[0].RunId, history.RootElement.GetProperty("runId").GetGuid());
        Assert.Equal("sent", history.RootElement.GetProperty("notificationStatus").GetString());
        Assert.Equal(initial.Assignments[0].Mapping.Select(p => (p.Person, p.Has)),
            history.RootElement.GetProperty("mapping").EnumerateArray()
                .Select(p => (p.GetProperty("person").GetString(), p.GetProperty("has").GetString())));
        Assert.Empty(Directory.GetFiles(Path.Combine(directory.Path, "years"), "*.tmp"));

        var restored = new MemoryStore();
        var listed = Run(restored, "list", "--data-dir", directory.Path);
        Assert.Equal(0, listed.Code);
        Assert.Contains("sent", listed.Output);
        Assert.Contains(initial.Assignments[0].RunId.ToString(), listed.Output);
        Assert.Equal("sent", Assert.Single(restored.State.Assignments).NotificationStatus);
    }

    [Fact]
    public void RealJsonStorePreservesStartedAfterFailureAndRefusesFreshProcessRetry()
    {
        using var directory = new SyntheticDirectory();
        var store = new JsonStateStore(directory.Path);
        var initial = Configured().State;
        initial.Assignments.Add(Annual(2026, 1));
        store.Save(initial);
        var sender = new FakeSender { OnSend = _ => throw new IOException("synthetic-secret") };
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliApplication.Run(["notify", "--year", "2026", "--send", "--file", "synthetic.json"],
            output, error, store, sender));
        var reopened = new JsonStateStore(directory.Path);
        Assert.Equal("started", reopened.Load().Assignments.Single().NotificationStatus);
        Assert.DoesNotContain("synthetic-secret", error.ToString());
        Assert.Equal(1, CliApplication.Run(["notify", "--year", "2026", "--send", "--file", "synthetic.json"],
            output, error, reopened, sender));
        Assert.Equal(1, sender.Calls);
        Assert.Equal(1, sender.Prepares);
        Assert.False(File.Exists(Path.Combine(directory.Path, "years", "2026.json")));
    }

    [Fact]
    public void FailedStandaloneExportLeavesSentDurableAndNeverResends()
    {
        using var directory = new SyntheticDirectory();
        var store = new JsonStateStore(directory.Path);
        var initial = Configured().State;
        initial.Assignments.Add(Annual(2026, 1));
        store.Save(initial);
        File.WriteAllText(Path.Combine(directory.Path, "years"), "synthetic path obstruction");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var sender = new FakeSender();
        string[] args = ["notify", "--year", "2026", "--send", "--file", "synthetic.json"];

        Assert.Equal(1, CliApplication.Run(args, output, error, store, sender));
        Assert.Contains("Do not resend", error.ToString());
        Assert.Equal("sent", Assert.Single(store.Load().Assignments).NotificationStatus);
        Assert.Equal(1, CliApplication.Run(args, output, error, store, sender));
        Assert.Equal(1, sender.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NotificationThenRegenerationPreservesAuditAndYearFile(bool explicitDirectory)
    {
        using var directory = new SyntheticDirectory();
        var store = new JsonStateStore(directory.Path);
        var initial = Configured().State;
        var original = Annual(2026, 1);
        initial.Assignments.Add(original);
        store.Save(initial);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CliApplication.Run(
            ["notify", "--year", "2026", "--send", "--file", "synthetic.json"],
            output, error, store, new FakeSender()));
        using var confirmation = new StringReader("yes");
        Assert.Equal(0, CliApplication.Run(
            ["generate", "--year", "2026", "--force", "--allow-missing-history"],
            output, error, store, input: confirmation));
        var generateArgs = new List<string>
            { "generate", "--year", "2026", "--allow-missing-history" };
        if (explicitDirectory) generateArgs.AddRange(["--data-dir", directory.Path]);
        for (int i = 0; i < 2; i++)
            Assert.Equal(0, CliApplication.Run(generateArgs.ToArray(), output, error, store));

        var saved = store.Load();
        Assert.Equal(2, saved.Assignments.Count);
        var archived = Assert.Single(saved.Assignments, a => a.RunId == original.RunId);
        Assert.Equal("sent", archived.NotificationStatus);
        Assert.NotNull(archived.OverriddenByRunId);
        var current = Assert.Single(saved.Assignments, a => !a.OverriddenByRunId.HasValue);
        Assert.Equal(current.RunId, archived.OverriddenByRunId);
        Assert.Equal(original.Mapping.Select(p => (p.Person, p.Has)),
            archived.Mapping.Select(p => (p.Person, p.Has)));
        Assert.Equal("not-sent", current.NotificationStatus);
        using var history = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(directory.Path, "years", "2026.json")));
        Assert.Equal(current.RunId, history.RootElement.GetProperty("runId").GetGuid());
        Assert.Equal("not-sent", history.RootElement.GetProperty("notificationStatus").GetString());
        Assert.Equal(0, CliApplication.Run(["list", "--data-dir", directory.Path], output, error));
    }

    [Fact]
    public void LegacyStateDryRunBackfillsOnlyInMemoryWithoutTouchingJsonFiles()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        string statePath = Path.Combine(directory.Path, "state.json");
        File.WriteAllText(statePath, System.Text.Json.JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            assignments = new[] { new
            {
                year = 2026, runId = Guid.NewGuid(), notificationStatus = "not-sent",
                mapping = Annual(2026, 1).Mapping
            } }
        }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
        var before = Directory.GetFiles(directory.Path, "*.json", SearchOption.AllDirectories)
            .ToDictionary(p => p, File.ReadAllText);
        var sender = new FakeSender();

        var result = RunWithInput(new JsonStateStore(directory.Path), null, sender,
            "generate", "--year", "2026", "--dry-run", "--force", "--data-dir", directory.Path);

        Assert.Equal(0, result.Code);
        Assert.Contains(" -> ", result.Output);
        Assert.DoesNotContain("Are you sure?", result.Output);
        Assert.All(before, pair => Assert.Equal(pair.Value, File.ReadAllText(pair.Key)));
        Assert.Equal(before.Keys.OrderBy(p => p),
            Directory.GetFiles(directory.Path, "*.json", SearchOption.AllDirectories).OrderBy(p => p));
        Assert.False(File.Exists(Path.Combine(directory.Path, "regeneration.lock")));
        Assert.Equal(0, sender.Prepares);
        Assert.Equal(0, sender.Calls);
    }

    [Theory]
    [InlineData(2025, null, "sent")]
    [InlineData(2026, null, "sent")]
    [InlineData(2027, null, "not-sent")]
    [InlineData(2026, "not-sent", "not-sent")]
    [InlineData(2027, "sent", "sent")]
    public void HistoryBackfillsLegacyYearsButPreservesExplicitRunStatus(int year, string status, string expected)
    {
        var annual = Annual(year, 1);
        using var file = new SyntheticFile(System.Text.Json.JsonSerializer.Serialize(new
        {
            year, runId = annual.RunId, mapping = annual.Mapping, notificationStatus = status
        }));
        var store = Configured();

        Assert.Equal(0, Run(store, "import", "--year", year.ToString(), "--file", file.Path).Code);
        var saved = Assert.Single(store.State.Assignments);
        Assert.Equal(expected, saved.NotificationStatus);
        Assert.Equal(annual.RunId, saved.RunId);
    }

    [Fact]
    public void FailureToPersistSentLeavesDurableStartedAndRefusesRetry()
    {
        var store = Configured();
        store.State.Assignments.Add(Annual(2026, 1));
        store.FailOnSave = 2;
        var sender = new FakeSender();
        Assert.Equal(1, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal("started", store.State.Assignments.Single().NotificationStatus);
        Assert.Equal(new[] { "started" }, store.SavedStatuses);
        Assert.Equal(1, Run(store, sender, "notify", "--year", "2026", "--send", "--file", "synthetic.json").Code);
        Assert.Equal(1, sender.Calls);
    }

    [Theory]
    [InlineData(587)]
    [InlineData(2525)]
    public void JsonEmailSettingsConfigureSmtpAndDeliveryWithoutPersistingSecrets(int port)
    {
        using var file = new SyntheticFile($$"""
            {
              "names": [
                {"name":"A","email":"a@example.org"},
                {"name":"B","email":"b@example.org"}
              ],
              "restrictions": [],
              "email": {
                "username":"synthetic-sender@example.org",
                "password":"synthetic-password",
                "smtpServer":"smtp.gmail.com",
                "port":{{port}}
              }
            }
            """);
        var store = Configured();
        var annual = new AnnualAssignment
        {
            Year = 2026, RunId = Guid.NewGuid(), Mapping = [Pair("A", "B"), Pair("B", "A")]
        };
        store.State.Assignments.Add(annual);
        Assert.Equal(0, Run(store, "import-config", "--file", file.Path).Code);
        int deliveries = 0;
        var sender = new SmtpNotificationSender(file.Path, (client, message) =>
        {
            Assert.Equal("started", annual.NotificationStatus);
            Assert.Equal("smtp.gmail.com", client.Host);
            Assert.Equal(port, client.Port);
            Assert.True(client.EnableSsl);
            var credential = Assert.IsType<System.Net.NetworkCredential>(client.Credentials);
            Assert.Equal("synthetic-sender@example.org", credential.UserName);
            Assert.Equal("synthetic-password", credential.Password);
            Assert.Equal(credential.UserName, message.From.Address);
            Assert.Equal(annual.Mapping[deliveries].Person.ToLowerInvariant() + "@example.org",
                Assert.Single(message.To).Address);
            Assert.Contains(annual.RunId.ToString(), message.Subject);
            Assert.Contains(annual.Mapping[deliveries].Has, message.Body);
            deliveries++;
        });
        var result = Run(store, sender, "notify", "--year", "2026", "--send", "--file", file.Path);
        Assert.Equal(0, result.Code);
        Assert.Equal(2, deliveries);
        Assert.Equal(new[] { "not-sent", "started", "sent" }, store.SavedStatuses);
        string persisted = System.Text.Json.JsonSerializer.Serialize(store.State);
        Assert.DoesNotContain("synthetic-password", persisted + result.Output + result.Error);
        Assert.DoesNotContain("synthetic-sender", persisted + result.Output + result.Error);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"email":null}""")]
    [InlineData("""{"email":{}}""")]
    [InlineData("""{"email":{"password":"synthetic-password","smtpServer":"smtp.gmail.com","port":587}}""")]
    [InlineData("""{"email":{"username":"invalid","password":"synthetic-password","smtpServer":"smtp.gmail.com","port":587}}""")]
    [InlineData("""{"email":{"username":"sender@example.invalid","password":"synthetic-password","smtpServer":"smtp.gmail.com","port":587}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","smtpServer":"smtp.gmail.com","port":587}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":" ","smtpServer":"smtp.gmail.com","port":587}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":"synthetic-password","port":587}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":"synthetic-password","smtpServer":"https://smtp.gmail.com","port":587}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":"synthetic-password","smtpServer":"smtp.gmail.com"}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":"synthetic-password","smtpServer":"smtp.gmail.com","port":0}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":"synthetic-password","smtpServer":"smtp.gmail.com","port":65536}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":"synthetic-password","smtpServer":"smtp.gmail.com","port":"587"}}""")]
    [InlineData("""{"email":{"username":"sender@example.org","password":"synthetic-password","smtpServer":"smtp.gmail.com","port":587.5}}""")]
    [InlineData("""{"email":"synthetic-password"}""")]
    [InlineData("""{"email":{"password":"synthetic-password"}""")]
    public void InvalidJsonEmailPreflightLeavesNotSentAndDisclosesNoSettings(string json)
    {
        using var file = new SyntheticFile(json);
        var store = Configured();
        store.State.Assignments.Add(Annual(2026, 1));
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CliApplication.Run(["notify", "--year", "2026", "--send", "--file", file.Path],
            output, error, store);
        Assert.Equal(1, code);
        Assert.Contains("preflight", error.ToString());
        Assert.Equal(0, store.Saves);
        Assert.Equal("not-sent", Assert.Single(store.State.Assignments).NotificationStatus);
        Assert.DoesNotContain("synthetic-password", output.ToString() + error);
        Assert.DoesNotContain("sender@example", error.ToString());
        Assert.Contains(file.Path, error.ToString());
    }

    [Fact]
    public void UnreadableEmailFileFailsBeforeStatusWrites()
    {
        using var directory = new SyntheticDirectory();
        var store = Configured();
        store.State.Assignments.Add(Annual(2026, 1));
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliApplication.Run(
            ["notify", "--year", "2026", "--send", "--file", Path.Combine(directory.Path, "missing.json")],
            output, error, store));
        Assert.Contains("preflight", error.ToString());
        Assert.Equal(0, store.Saves);
        Assert.Equal("not-sent", Assert.Single(store.State.Assignments).NotificationStatus);
        Assert.Contains(Path.Combine(directory.Path, "missing.json"), error.ToString());
        Assert.Contains("File not found", error.ToString());
    }

    [Fact]
    public void SmtpSettingsAreReadAtPreflightAndFailedReprepareCannotReuseCredentials()
    {
        using var file = new SyntheticFile("{}");
        int deliveries = 0;
        var sender = new SmtpNotificationSender(file.Path, (_, _) => deliveries++);
        var messages = new[] { new AssignmentNotification(2026, Guid.NewGuid(), "A", "a@example.org", "B") };
        File.WriteAllText(file.Path, """
            {"EMAIL":{"USERNAME":"sender@example.org","PASSWORD":"synthetic-password",
              "SMTPSERVER":"smtp.gmail.com","PORT":587}}
            """);
        sender.Prepare(messages);
        File.WriteAllText(file.Path, "{}");
        Assert.Throws<InvalidOperationException>(() => sender.Prepare(messages));
        Assert.Throws<InvalidOperationException>(() => sender.Send(messages));
        Assert.Equal(0, deliveries);
    }

    [Fact]
    public void DirectoryLoadsConfigurationAndBothYearsWithoutImportsAndPersistsTogether()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        var sender = new FakeSender();
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CliApplication.Run(
            ["--data-dir", directory.Path, "generate", "--year", "2026", "--exclude-years", "2"],
            output, error, sender: sender));
        var saved = new JsonStateStore(directory.Path).Load();
        Assert.Equal(3, saved.Assignments.Count);
        Assert.Equal(Annual(2026, 3).Mapping.Select(p => (p.Person, p.Has)),
            saved.Assignments.Single(a => a.Year == 2026).Mapping.OrderBy(p => p.Person).Select(p => (p.Person, p.Has)));
        Assert.DoesNotContain(" -> ", output.ToString());
        Assert.DoesNotContain("synthetic-password", File.ReadAllText(Path.Combine(directory.Path, "state.json")));
        Assert.Equal(0, sender.Prepares);
        Assert.Equal(0, sender.Calls);
        Assert.Equal(0, CliApplication.Run(
            ["generate", "--data-dir", directory.Path, "--year", "2026", "--dry-run"],
            output, error));
        Assert.Equal(saved.Revision, new JsonStateStore(directory.Path).Load().Revision);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("show")]
    [InlineData("generate")]
    public void DirectoryReadOnlyCommandsAndDryRunDoNotWriteInputsOrState(string command)
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        string configuration = File.ReadAllText(Path.Combine(directory.Path, "config.json"));
        var args = new List<string> { command, "--data-dir", directory.Path };
        if (command == "show") args.AddRange(["--year", "2025"]);
        if (command == "generate") args.AddRange(["--year", "2026", "--dry-run"]);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CliApplication.Run(args.ToArray(), output, error));
        Assert.False(File.Exists(Path.Combine(directory.Path, "state.json")));
        Assert.Equal(configuration, File.ReadAllText(Path.Combine(directory.Path, "config.json")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(directory.Path, "years")).Length);
        Assert.Equal(command != "list", output.ToString().Contains(" -> "));
    }

    [Theory]
    [InlineData("2025.json", """{"mapping":[{"person":"A","has":"A"}]}""")]
    [InlineData("2025.json", """{"mapping":"synthetic-password"}""")]
    [InlineData("25.json", """{"mapping":[]}""")]
    [InlineData("0000.json", """{"mapping":[]}""")]
    public void InvalidDirectoryHistoryFailsBeforeAnyWriteOrSend(string filename, string content)
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        File.WriteAllText(Path.Combine(directory.Path, "years", filename), content);
        var store = new MemoryStore();
        var sender = new FakeSender();
        var result = Run(store, sender, "notify", "--data-dir", directory.Path, "--year", "2025", "--send");
        Assert.Equal(1, result.Code);
        Assert.Equal(0, store.Saves);
        Assert.Null(store.State.Configuration);
        Assert.Empty(store.State.Assignments);
        Assert.Equal(0, sender.Prepares);
        Assert.Equal(0, sender.Calls);
        Assert.DoesNotContain("synthetic-password", result.Error);
        Assert.Contains(Path.Combine(directory.Path, "years", filename), result.Error);
    }

    [Fact]
    public void DirectoryHistoryCannotChangeSavedMappingOrResetNotificationStatus()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        var store = Configured();
        var annual = Annual(2025, 1);
        annual.NotificationStatus = "sent";
        store.State.Assignments.Add(annual);
        var sender = new FakeSender();
        Assert.Equal(1, Run(store, sender, "notify", "--data-dir", directory.Path,
            "--year", "2025", "--send").Code);
        Assert.Equal("sent", annual.NotificationStatus);
        Assert.Equal(0, sender.Prepares);
        File.WriteAllText(Path.Combine(directory.Path, "years", "2025.json"),
            System.Text.Json.JsonSerializer.Serialize(new { mapping = Annual(2025, 2).Mapping }));
        var result = Run(store, "generate", "--data-dir", directory.Path, "--year", "2026");
        Assert.Equal(1, result.Code);
        Assert.Contains("conflicts", result.Error);
        Assert.Equal(0, store.Saves);
        Assert.Equal("sent", annual.NotificationStatus);
        Assert.Equal(annual.RunId, store.State.Assignments.Single(a => a.Year == 2025).RunId);
    }

    [Theory]
    [InlineData("sent")]
    [InlineData("started")]
    public void StandaloneDeliveryStatusCannotBeDowngradedByUnemailedState(string status)
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        var store = Configured();
        var annual = Annual(2026, 1);
        store.State.Assignments.Add(annual);
        File.WriteAllText(Path.Combine(directory.Path, "years", "2026.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                year = annual.Year, runId = annual.RunId, mapping = annual.Mapping, notificationStatus = status
            }));

        var result = RunWithInput(store, "yes", new FakeSender(),
            "generate", "--year", "2026", "--force", "--data-dir", directory.Path);

        Assert.Equal(1, result.Code);
        Assert.Contains("conflicts", result.Error);
        Assert.Equal(0, store.Saves);
        Assert.Same(annual, Assert.Single(store.State.Assignments));
        Assert.Null(annual.OverriddenByRunId);
    }

    [Theory]
    [InlineData("yes", false)]
    [InlineData("yes", true)]
    [InlineData(null, true)]
    [InlineData("no", false)]
    public void ForceKeepsDirectoryHistoryAndDurableStateConsistent(string answer, bool dryRun)
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        var store = new JsonStateStore(directory.Path);
        var initial = Configured().State;
        var original = Annual(2026, 1);
        original.NotificationStatus = "sent";
        initial.Assignments.Add(original);
        store.Save(initial);
        string historyPath = Path.Combine(directory.Path, "years", "2026.json");
        File.WriteAllText(historyPath,
            System.Text.Json.JsonSerializer.Serialize(new { mapping = original.Mapping }));
        string historyBefore = File.ReadAllText(historyPath);
        string stateBefore = File.ReadAllText(Path.Combine(directory.Path, "state.json"));
        string configBefore = File.ReadAllText(Path.Combine(directory.Path, "config.json"));
        string previousBefore = File.ReadAllText(Path.Combine(directory.Path, "years", "2025.json"));
        var args = new List<string>
            { "generate", "--year", "2026", "--exclude-years", "2", "--force", "--data-dir", directory.Path };
        if (dryRun) args.Add("--dry-run");
        var sender = new FakeSender();

        var result = RunWithInput(store, answer, sender, args.ToArray());

        Assert.Equal(dryRun || answer == "yes" ? 0 : 1, result.Code);
        var persisted = store.Load();
        var saved = Assert.Single(persisted.Assignments, a => a.Year == 2026 && !a.OverriddenByRunId.HasValue);
        if (dryRun || answer != "yes")
        {
            Assert.Equal(stateBefore, File.ReadAllText(Path.Combine(directory.Path, "state.json")));
            Assert.Equal(historyBefore, File.ReadAllText(historyPath));
            Assert.Equal(original.RunId, saved.RunId);
            Assert.Equal("sent", saved.NotificationStatus);
        }
        else
        {
            Assert.NotEqual(original.RunId, saved.RunId);
            Assert.Equal("not-sent", saved.NotificationStatus);
            var retained = Assert.Single(persisted.Assignments, a => a.RunId == original.RunId);
            Assert.Equal("sent", retained.NotificationStatus);
            Assert.Equal(saved.RunId, retained.OverriddenByRunId);
            Assert.Equal(original.Mapping.Select(p => (p.Person, p.Has)),
                retained.Mapping.Select(p => (p.Person, p.Has)));
            Assert.Equal(Annual(2026, 3).Mapping.Select(p => (p.Person, p.Has)),
                saved.Mapping.OrderBy(p => p.Person).Select(p => (p.Person, p.Has)));
            using var history = System.Text.Json.JsonDocument.Parse(File.ReadAllText(historyPath));
            Assert.Equal(saved.Mapping.Select(p => (p.Person, p.Has)),
                history.RootElement.GetProperty("mapping").EnumerateArray()
                    .Select(p => (p.GetProperty("person").GetString(), p.GetProperty("has").GetString())));
        }
        Assert.Equal(configBefore, File.ReadAllText(Path.Combine(directory.Path, "config.json")));
        Assert.Equal(previousBefore, File.ReadAllText(Path.Combine(directory.Path, "years", "2025.json")));
        Assert.Empty(Directory.GetFiles(directory.Path, ".history.*"));
        Assert.Equal(0, sender.Calls);
        Assert.Equal(0, RunWithInput(store, null, sender,
            "show", "--year", "2026", "--data-dir", directory.Path).Code);
    }

    [Fact]
    public void FailedForceSaveRestoresOriginalHistoryFileAndAssignments()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        var store = Configured();
        var original = Annual(2026, 1);
        original.NotificationStatus = "sent";
        store.State.Assignments.Add(original);
        store.FailOnSave = 1;
        string historyPath = Path.Combine(directory.Path, "years", "2026.json");
        File.WriteAllText(historyPath,
            System.Text.Json.JsonSerializer.Serialize(new { mapping = original.Mapping }));
        string historyBefore = File.ReadAllText(historyPath);

        var result = RunWithInput(store, "yes", new FakeSender(), "generate", "--year", "2026",
            "--exclude-years", "2", "--force", "--data-dir", directory.Path);

        Assert.Equal(1, result.Code);
        Assert.Equal(historyBefore, File.ReadAllText(historyPath));
        Assert.Same(original, store.State.Assignments.Single(a => a.Year == 2026));
        Assert.Equal("sent", original.NotificationStatus);
        Assert.Empty(Directory.GetFiles(directory.Path, ".history.*"));
    }

    [Fact]
    public void ConcurrentRegenerationLockPreventsForcedReplacementBeforeSavingState()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        var store = Configured();
        var original = Annual(2026, 1);
        store.State.Assignments.Add(original);
        string historyPath = Path.Combine(directory.Path, "years", "2026.json");
        File.WriteAllText(historyPath,
            System.Text.Json.JsonSerializer.Serialize(new { mapping = original.Mapping }));
        string historyBefore = File.ReadAllText(historyPath);
        using (var regenerationLock = new FileStream(Path.Combine(directory.Path, "regeneration.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var result = RunWithInput(store, "yes", new FakeSender(), "generate", "--year", "2026",
                "--exclude-years", "2", "--force", "--data-dir", directory.Path);
            Assert.Equal(1, result.Code);
            Assert.Contains(Path.Combine(directory.Path, "regeneration.lock"), result.Error);
            Assert.Equal(0, store.Saves);
            Assert.Same(original, store.State.Assignments.Single(a => a.Year == 2026));
        }
        Assert.Equal(historyBefore, File.ReadAllText(historyPath));
        Assert.Empty(Directory.GetFiles(directory.Path, ".history.*"));
    }

    [Fact]
    public void DirectoryNotifyUsesDefaultConfigurationAndPersistsStatusBeforeFakeDelivery()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        File.WriteAllText(Path.Combine(directory.Path, "years", "2025.json"),
            System.Text.Json.JsonSerializer.Serialize(Annual(2025, 1)));
        var store = new JsonStateStore(directory.Path);
        var sender = new FakeSender
        {
            OnSend = _ => Assert.Equal("started",
                store.Load().Assignments.Single(a => a.Year == 2025).NotificationStatus)
        };
        using var output = new StringWriter();
        using var error = new StringWriter();
        string[] args = ["notify", "--data-dir", directory.Path, "--year", "2025", "--send"];
        Assert.Equal(0, CliApplication.Run(args, output, error, sender: sender));
        Assert.Equal("sent", store.Load().Assignments.Single(a => a.Year == 2025).NotificationStatus);
        Assert.Equal(1, sender.Calls);
        Assert.Equal(1, CliApplication.Run(args, output, error, sender: sender));
        Assert.Equal(1, sender.Calls);
    }

    [Fact]
    public void DirectoryNotifyReadsSmtpFromConfigAndInvalidSettingsLeaveStateUnwritten()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        File.WriteAllText(Path.Combine(directory.Path, "years", "2025.json"),
            System.Text.Json.JsonSerializer.Serialize(Annual(2025, 1)));
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliApplication.Run(
            ["notify", "--data-dir", directory.Path, "--year", "2025", "--send"], output, error));
        Assert.Contains("preflight", error.ToString());
        Assert.False(File.Exists(Path.Combine(directory.Path, "state.json")));
        Assert.DoesNotContain("synthetic-password", error.ToString());
    }

    private static void WriteDirectoryData(string directory)
    {
        File.WriteAllText(Path.Combine(directory, "config.json"), """
            {"names":[{"name":"A","email":"a@example.org"},{"name":"B","email":"b@example.org"},
              {"name":"C","email":"c@example.org"},{"name":"D","email":"d@example.org"}],
             "restrictions":[], "email":{"password":"synthetic-password"}}
            """);
        Directory.CreateDirectory(Path.Combine(directory, "years"));
        foreach (int year in new[] { 2024, 2025 })
            File.WriteAllText(Path.Combine(directory, "years", $"{year}.json"),
                System.Text.Json.JsonSerializer.Serialize(new { mapping = Annual(year, year == 2024 ? 2 : 1).Mapping }));
    }

    [Theory]
    [InlineData("""{"email":"synthetic-password","names":null}""")]
    [InlineData("""{"email":{"password":"synthetic-password"}""")]
    [InlineData("null")]
    public void InvalidDirectoryConfigNeverFallsBackToSavedConfiguration(string content)
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        File.WriteAllText(Path.Combine(directory.Path, "config.json"), content);
        var store = Configured();
        var configuration = store.State.Configuration;
        var result = Run(store, "generate", "--data-dir", directory.Path, "--year", "2026");
        Assert.Equal(1, result.Code);
        Assert.Same(configuration, store.State.Configuration);
        Assert.Empty(store.State.Assignments);
        Assert.Equal(0, store.Saves);
        Assert.DoesNotContain("synthetic-password", result.Error);
    }

    [Fact]
    public void DirectoryMissingCalendarHistoryStillRequiresExplicitOverride()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        File.Move(Path.Combine(directory.Path, "years", "2025.json"),
            Path.Combine(directory.Path, "years", "2023.json"));
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliApplication.Run(
            ["generate", "--data-dir", directory.Path, "--year", "2026"], output, error));
        Assert.Contains("2025", error.ToString());
        Assert.False(File.Exists(Path.Combine(directory.Path, "state.json")));
        Assert.Equal(0, CliApplication.Run(
            ["generate", "--data-dir", directory.Path, "--year", "2026", "--allow-missing-history"],
            output, error));
    }

    [Fact]
    public void DirectoryConfigEditsOverrideSavedParticipantsAndMissingConfigPreservesStateWorkflow()
    {
        using var directory = new SyntheticDirectory();
        WriteDirectoryData(directory.Path);
        var store = Configured();
        store.State.Configuration.Names[0].Email = "old@example.org";
        var result = Run(store, "generate", "--data-dir", directory.Path, "--year", "2026");
        Assert.Equal(0, result.Code);
        Assert.Equal("a@example.org", store.State.Configuration.Names[0].Email);
        File.Delete(Path.Combine(directory.Path, "config.json"));
        Assert.Equal(0, Run(store, "show", "--data-dir", directory.Path, "--year", "2026").Code);
        Assert.Equal(1, store.Saves);
    }

    private static MemoryStore Configured() => new()
    {
        State = new StateSnapshot
        {
            Configuration = new StateConfiguration
            {
                Names = new[] { "A", "B", "C", "D" }
                    .Select(n => new Participant { Name = n, Email = $"{n.ToLowerInvariant()}@example.org" }).ToList()
            }
        }
    };

    private static AnnualAssignment Annual(int year, int shift)
    {
        string[] names = ["A", "B", "C", "D"];
        return new AnnualAssignment
        {
            Year = year,
            RunId = Guid.NewGuid(),
            Mapping = names.Select((n, i) => Pair(n, names[(i + shift) % names.Length])).ToList()
        };
    }

    private static AssignmentPair Pair(string person, string has) => new() { Person = person, Has = has };

    private static (int Code, string Output, string Error) Run(MemoryStore store, params string[] args) =>
        Run(store, new FakeSender(), args);

    private static (int Code, string Output, string Error) Run(MemoryStore store,
        INotificationSender sender, params string[] args)
    {
        using var directory = args.Contains("notify") && !args.Contains("--data-dir") ? new SyntheticDirectory() : null;
        if (directory != null)
            args = [.. args, "--data-dir", directory.Path];
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CliApplication.Run(args, output, error, store, sender, () => new DateTime(2026, 12, 1));
        return (code, output.ToString(), error.ToString());
    }

    private static (int Code, string Output, string Error) RunWithInput(IStateStore store,
        string answer, INotificationSender sender, params string[] args)
    {
        using var directory = args.Contains("notify") && !args.Contains("--data-dir") ? new SyntheticDirectory() : null;
        if (directory != null)
            args = [.. args, "--data-dir", directory.Path];
        using var input = new StringReader(answer == null ? "" : answer + Environment.NewLine);
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CliApplication.Run(args, output, error, store, sender,
            () => new DateTime(2026, 12, 1), input);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class MemoryStore : IStateStore
    {
        public StateSnapshot State { get; set; } = new();
        public int Loads { get; private set; }
        public int Saves { get; private set; }
        public int FailOnSave { get; set; }
        public List<string> SavedStatuses { get; } = [];
        public StateSnapshot Load() { Loads++; return State; }
        public void Save(StateSnapshot state)
        {
            Saves++;
            if (Saves == FailOnSave) throw new IOException("synthetic-persistence-error");
            State = state;
            if (state.Assignments.Count > 0)
                SavedStatuses.Add(state.Assignments.Last().NotificationStatus);
        }
    }

    private sealed class FakeSender : INotificationSender
    {
        public int Prepares { get; private set; }
        public int Calls { get; private set; }
        public Action<IReadOnlyList<AssignmentNotification>> OnPrepare { get; init; }
        public Action<IReadOnlyList<AssignmentNotification>> OnSend { get; init; }
        public void Prepare(IReadOnlyList<AssignmentNotification> notifications)
        {
            Prepares++;
            OnPrepare?.Invoke(notifications);
        }
        public void Send(IReadOnlyList<AssignmentNotification> notifications)
        {
            Calls++;
            OnSend?.Invoke(notifications);
        }
    }

    private sealed class SyntheticDirectory : IDisposable
    {
        public string Path { get; } =
            System.IO.Path.Combine(Environment.CurrentDirectory, $"synthetic-cli-{Guid.NewGuid():N}");
        public SyntheticDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }

    private sealed class SyntheticFile : IDisposable
    {
        private readonly string directory;
        public string Path { get; }
        public SyntheticFile(string content)
        {
            directory = System.IO.Path.Combine(Environment.CurrentDirectory, $"synthetic-cli-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            Path = System.IO.Path.Combine(directory, "import.json");
            File.WriteAllText(Path, content);
        }
        public void Dispose() => Directory.Delete(directory, true);
    }
}

using System.Text.Json;
using ChristmasRandomizerV2.Core;
using ChristmasRandomizerV2.Core.Persistence;

namespace ChristmasRandomizerV2.ConsoleApp;

public static class CliApplication
{
    private static readonly JsonSerializerOptions ImportOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private static readonly JsonSerializerOptions HistoryOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static int Run(string[] args, TextWriter output, TextWriter error,
        IStateStore store = null, INotificationSender sender = null, Func<DateTime> clock = null,
        TextReader input = null)
    {
        try
        {
            var options = CliArguments.Parse(args);
            if (options.Command == "help")
            {
                output.WriteLine("""
                    christmas-randomizer [--data-dir PATH] COMMAND [OPTIONS]
                      help
                      init
                      import-config --file PATH
                      import --year YEAR --file PATH
                      generate [--year YEAR] [--exclude-years 1|2]
                               [--allow-missing-history] [--dry-run] [--force]
                      show --year YEAR
                      list
                      path
                      notify --year YEAR --send [--file PATH]
                    --data-dir is accepted before or after any command.
                    With --data-dir, load config.json and years\YYYY.json directly.
                    Notify defaults to that directory's config.json; --file overrides it.
                    Generate defaults to the current local year and excludes Y-1.
                    First run: import history or explicitly use --allow-missing-history.
                    Assignments are printed only by show or generate --dry-run.
                    Email is never automatic. Unemailed runs can be regenerated.
                    Sent/started runs require --force and confirmation to replace.
                    Unemailed runs are discarded; sent/started runs retain an audit link.
                    --dry-run always previews without confirmation, saving or email.
                    Notify reads SMTP settings from the file's nested email object.
                    """);
                return 0;
            }
            string directory = Path.GetFullPath(options.DataDirectory ??
                (store as JsonStateStore)?.DataDirectory ?? JsonStateStore.GetDefaultDataDirectory());
            if (options.Command == "path")
            {
                output.WriteLine(directory);
                return 0;
            }
            store ??= new JsonStateStore(directory);
            using var operationLock = (store is JsonStateStore || options.DataDirectory != null) &&
                ((options.Command == "generate" && !options.Has("--dry-run")) || options.Command == "notify")
                ? LockDirectory(directory) : null;
            StateSnapshot state = LoadState(store);
            if (options.DataDirectory != null &&
                options.Command is "generate" or "show" or "list" or "notify")
                LoadDirectory(directory, state);
            switch (options.Command)
            {
                case "init":
                    if (state.Configuration != null)
                        throw new CliException("Configuration already exists; it will not be overwritten.");
                    state.Configuration = new StateConfiguration
                    {
                        Names = [
                            new Participant { Name = "Alex", Email = "alex@example.invalid" },
                            new Participant { Name = "Blair", Email = "blair@example.invalid" },
                            new Participant { Name = "Casey", Email = "casey@example.invalid" }
                        ]
                    };
                    SaveState(store, state);
                    output.WriteLine("Synthetic template initialized. Replace it with import-config before use.");
                    break;
                case "import-config":
                    state.Configuration = ReadImport<StateConfiguration>(options.Required("--file"),
                        config => ValidateConfiguration(config));
                    SaveState(store, state);
                    output.WriteLine("Credential-free participant configuration imported.");
                    break;
                case "import":
                    int importYear = options.Year();
                    RefuseExisting(state, importYear);
                    var legacy = ReadImport<LegacyMapping>(options.Required("--file"),
                        history => ValidateHistory(history, importYear));
                    state.Assignments.Add(legacy.ForYear(importYear));
                    SaveState(store, state);
                    output.WriteLine($"Imported history for {importYear}; no notifications sent.");
                    break;
                case "generate":
                    Generate(options, state, store, output, input ?? System.Console.In,
                        directory, (clock ?? (() => DateTime.Now))().Year);
                    break;
                case "show":
                    Print(Find(state, options.Year()), output);
                    break;
                case "list":
                    foreach (var annual in state.Assignments.Where(a => !a.OverriddenByRunId.HasValue).OrderBy(a => a.Year))
                        output.WriteLine($"{annual.Year}: {annual.Mapping.Count} assignments; {annual.NotificationStatus}; run {annual.RunId}");
                    break;
                case "notify":
                    if (!options.Has("--send"))
                        throw new CliException("Email requires explicit --send.");
                    string notificationFile = options.Get("--file") ??
                        (options.DataDirectory != null
                            ? Path.Combine(directory, "config.json")
                            : options.Required("--file"));
                    Notify(Find(state, options.Year()), state, store,
                        sender ?? new SmtpNotificationSender(notificationFile), output, directory);
                    break;
            }
            return 0;
        }
        catch (CliException ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
        catch (Exception)
        {
            error.WriteLine("Operation failed. Check input, state access and configuration. No diagnostic contents are disclosed.");
            return 1;
        }
    }

    private static void LoadDirectory(string directory, StateSnapshot state)
    {
        string configurationPath = Path.Combine(directory, "config.json");
        StateConfiguration configuration = ReadImport<StateConfiguration>(configurationPath,
            config => ValidateConfiguration(config), allowMissing: true);
        if (configuration == null)
            configuration = state.Configuration;
        string yearsPath = Path.Combine(directory, "years");
        var imported = new List<AnnualAssignment>();
        var years = new HashSet<int>();
        string[] files;
        try { files = Directory.GetFiles(yearsPath, "*.json"); }
        catch (DirectoryNotFoundException) { files = []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(FileDiagnostics.Format(yearsPath, FileDiagnostics.Describe(ex)));
        }
        foreach (string file in files.OrderBy(p => p, StringComparer.Ordinal))
        {
            string text = Path.GetFileNameWithoutExtension(file);
            if (text.Length != 4 || text.Any(c => c < '0' || c > '9') ||
                !int.TryParse(text, out int year) || year < 1 || !years.Add(year))
                throw new CliException(FileDiagnostics.Format(file,
                    "History filenames must be unique years in YYYY.json format (0001 through 9999)."));
            var history = ReadImport<LegacyMapping>(file, history => ValidateHistory(history, year));
            var saved = FindCurrent(state, year);
            if (saved != null)
            {
                var pairs = saved.Mapping.ToDictionary(p => p.Person, p => p.Has,
                    StringComparer.OrdinalIgnoreCase);
                if ((history.RunId.HasValue && history.RunId != saved.RunId) ||
                    (history.NotificationStatus == "sent" && saved.NotificationStatus != "sent") ||
                    (history.NotificationStatus == "started" && saved.NotificationStatus == "not-sent") ||
                    pairs.Count != history.Mapping.Count || history.Mapping.Any(p =>
                    !pairs.TryGetValue(p.Person, out string recipient) ||
                    !string.Equals(recipient, p.Has, StringComparison.OrdinalIgnoreCase)))
                    throw new CliException(FileDiagnostics.Format(file,
                        $"History for {year} conflicts with saved assignments; overwrites are refused."));
                continue;
            }
            imported.Add(history.ForYear(year));
        }
        state.Configuration = configuration;
        state.Assignments.AddRange(imported);
    }

    private static T ReadImport<T>(string path, Action<T> validate, bool allowMissing = false) where T : class
    {
        try
        {
            var imported = JsonSerializer.Deserialize<T>(File.ReadAllText(path), ImportOptions)
                ?? throw new CliException("Expected a JSON object, not null.");
            validate(imported);
            return imported;
        }
        catch (FileNotFoundException) when (allowMissing) { return null; }
        catch (DirectoryNotFoundException) when (allowMissing) { return null; }
        catch (CliException ex) { throw new CliException(FileDiagnostics.Format(path, ex.Message)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            throw new CliException(FileDiagnostics.Format(path, FileDiagnostics.Describe(ex)));
        }
    }

    private static StateSnapshot LoadState(IStateStore store)
    {
        try { return store.Load(); }
        catch (InvalidDataException ex) when (store is JsonStateStore)
        {
            throw new CliException(ex.Message);
        }
        catch (Exception ex) when (store is JsonStateStore jsonStore &&
            (ex is IOException or UnauthorizedAccessException))
        {
            throw new CliException(FileDiagnostics.Format(
                Path.Combine(jsonStore.DataDirectory, "state.json"), FileDiagnostics.Describe(ex)));
        }
    }

    private static void SaveState(IStateStore store, StateSnapshot state)
    {
        try { store.Save(state); }
        catch (InvalidDataException ex) when (store is JsonStateStore)
        {
            throw new CliException(ex.Message);
        }
        catch (InvalidOperationException) when (store is JsonStateStore jsonStore)
        {
            throw new CliException(FileDiagnostics.Format(
                Path.Combine(jsonStore.DataDirectory, "state.json"),
                "State changed since it was loaded; reload before saving."));
        }
        catch (Exception ex) when (store is JsonStateStore jsonStore &&
            (ex is IOException or UnauthorizedAccessException))
        {
            throw new CliException(FileDiagnostics.Format(
                Path.Combine(jsonStore.DataDirectory, "state.json"),
                "Unable to save state; check directory permissions, state.lock, file locks and disk space. " +
                FileDiagnostics.Describe(ex)));
        }
    }

    private static Dictionary<string, Participant> ValidateConfiguration(StateConfiguration config)
    {
        if (config?.Names == null || config.Names.Count < 2)
            throw new CliException("Configuration 'names' must be a list of at least two participants.");
        if (config.Restrictions == null)
            throw new CliException("Configuration 'restrictions' must be a list, not null.");
        var names = new Dictionary<string, Participant>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < config.Names.Count; i++)
        {
            var participant = config.Names[i];
            if (participant == null || !ValidName(participant.Name))
                throw new CliException($"names[{i}].name must be nonempty, with no surrounding whitespace or control characters.");
            if (!names.TryAdd(participant.Name, participant))
                throw new CliException($"names[{i}].name duplicates an earlier participant (case-insensitive).");
        }
        for (int i = 0; i < config.Restrictions.Count; i++)
        {
            var pair = config.Restrictions[i];
            if (pair == null || !ValidName(pair.Person) || !ValidName(pair.CannotHave) ||
                !names.ContainsKey(pair.Person) || !names.ContainsKey(pair.CannotHave))
                throw new CliException($"restrictions[{i}].person and cannotHave must reference configured participants.");
        }
        return names;
    }

    private static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && !name.Any(char.IsControl);

    private static void ValidateMapping(List<AssignmentPair> mapping)
    {
        if (mapping == null || mapping.Count < 2)
            throw new CliException("History must contain a complete mapping of at least two participants.");
        var givers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recipients = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < mapping.Count; i++)
        {
            var pair = mapping[i];
            if (pair == null || !ValidName(pair.Person) || !ValidName(pair.Has))
                throw new CliException($"mapping[{i}].person and has must be nonempty, with no surrounding whitespace or control characters.");
            if (string.Equals(pair.Person, pair.Has, StringComparison.OrdinalIgnoreCase))
                throw new CliException($"mapping[{i}] contains a self assignment.");
            if (!givers.Add(pair.Person))
                throw new CliException($"mapping[{i}].person duplicates an earlier giver (case-insensitive).");
            if (!recipients.Add(pair.Has))
                throw new CliException($"mapping[{i}].has duplicates an earlier recipient (case-insensitive).");
        }
        if (!givers.SetEquals(recipients))
            throw new CliException("History must include each participant exactly once as giver and recipient.");
    }

    private static void Generate(CliArguments options, StateSnapshot state, IStateStore store,
        TextWriter output, TextReader input, string directory, int currentYear)
    {
        int year = options.Year(currentYear);
        var existing = FindCurrent(state, year);
        bool dryRun = options.Has("--dry-run");
        if (!dryRun && existing != null && existing.NotificationStatus != "not-sent" && !options.Has("--force"))
            throw new CliException("Notifications for this year's current run were sent or started. " +
                $"Use generate --year {year} --force to regenerate with confirmation, or --dry-run to preview without saving.");
        string exclusionText = options.Get("--exclude-years") ?? "1";
        if (exclusionText != "1" && exclusionText != "2")
            throw new CliException("--exclude-years must be 1 or 2.");
        int exclusionCount = int.Parse(exclusionText);
        var canonical = ValidateConfiguration(state.Configuration);
        if (canonical.Count > 20)
            throw new CliException("Unsupported group size: exact uniform generation supports at most 20 residual participants.");
        var people = canonical.Values.ToDictionary(p => p.Name,
            p => new Person(p.Name, p.Email), StringComparer.OrdinalIgnoreCase);
        var participants = new HashSet<Person>(people.Values);
        var restrictions = new Restrictions(participants);
        foreach (var pair in state.Configuration.Restrictions)
            restrictions.Restrict(people[pair.Person], people[pair.CannotHave]);
        for (int offset = 1; offset <= exclusionCount; offset++)
        {
            var history = FindCurrent(state, year - offset);
            if (history == null)
            {
                if (!options.Has("--allow-missing-history"))
                    throw new CliException($"Missing history for calendar year {year - offset}. Import it, or explicitly use --allow-missing-history for an initial run.");
                continue;
            }
            ValidateMapping(history.Mapping);
            foreach (var pair in history.Mapping)
                if (people.TryGetValue(pair.Person, out Person giver) &&
                    people.TryGetValue(pair.Has, out Person recipient))
                    restrictions.Restrict(giver, recipient);
        }
        if (!dryRun && options.Has("--force"))
        {
            output.Write($"Regenerate {year} and replace any existing assignments and year file? " +
                (existing != null && existing.NotificationStatus != "not-sent"
                    ? "The old run and its notification status will be retained. "
                    : "Any old unemailed run will be discarded. ") +
                "The new run starts as not-sent; previously sent email cannot be recalled. Are you sure? [y/N] ");
            output.Flush();
            string answer = input.ReadLine()?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
                throw new CliException("Regeneration cancelled. No assignments were replaced.");
        }
        Mapping result;
        try
        {
            result = new MappingManager(new Logger(false)).Generate(participants, restrictions,
                total => output.WriteLine($"Possible valid assignments: {total}"));
        }
        catch (ArgumentException) { throw new CliException("Generation rejected the group or constraints. Exact uniform generation supports at most 20 residual participants."); }
        catch (InvalidOperationException) { throw new CliException("No valid assignment exists, or the group exceeds the exact uniform limit of 20 residual participants."); }
        if (result.NumMappings != participants.Count)
            throw new CliException("No valid assignment exists for the selected constraints.");
        var annual = new AnnualAssignment
        {
            Year = year,
            RunId = Guid.NewGuid(),
            Mapping = result.Select(p => new AssignmentPair { Person = p.Key.Name, Has = p.Value.Name }).ToList()
        };
        ValidateMapping(annual.Mapping);
        if (dryRun)
        {
            output.WriteLine("Dry run: nothing saved; no email sent.");
            Print(annual, output);
            return;
        }
        bool discardExisting = existing?.NotificationStatus == "not-sent";
        var replacement = new StateSnapshot
        {
            SchemaVersion = state.SchemaVersion,
            Revision = state.Revision,
            EmailStatusBackfilledThroughYear = state.EmailStatusBackfilledThroughYear,
            Configuration = state.Configuration,
            Assignments = state.Assignments.Where(a => !discardExisting || a != existing)
                .Select(a => a == existing ||
                    (discardExisting && a.OverriddenByRunId == existing.RunId) ? new AnnualAssignment
            {
                Year = a.Year,
                RunId = a.RunId,
                Mapping = a.Mapping,
                NotificationStatus = a.NotificationStatus,
                OverriddenByRunId = annual.RunId
            } : a).Append(annual).ToList()
        };
        string historyPath = existing != null && (options.DataDirectory != null || store is JsonStateStore)
            ? Path.Combine(directory, "years", $"{year:D4}.json") : null;
        if (historyPath != null && File.Exists(historyPath))
            SaveReplacementWithHistory(store, replacement, annual, historyPath, directory);
        else
            SaveState(store, replacement);
        output.WriteLine($"Saved {year}: {annual.Mapping.Count} assignments; run {annual.RunId}. No email sent.");
    }

    private static void SaveReplacementWithHistory(IStateStore store, StateSnapshot state,
        AnnualAssignment annual, string historyPath, string directory)
    {
        string temporaryPath = Path.Combine(directory, $".history.{Guid.NewGuid():N}.tmp");
        string backupPath = Path.Combine(directory, $".history.{Guid.NewGuid():N}.bak");
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(annual, HistoryOptions));
            File.Replace(temporaryPath, historyPath, backupPath);
            try { SaveState(store, state); }
            catch
            {
                try { File.Move(backupPath, historyPath, overwrite: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new CliException(FileDiagnostics.Format(historyPath,
                        $"State save and history rollback failed. Stop and restore the original history from '{backupPath}' before retrying."));
                }
                throw;
            }
            try { File.Delete(backupPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new CliException(FileDiagnostics.Format(backupPath,
                    "Assignments and history were replaced, but the original-history backup could not be removed. " +
                    "No email sent. Remove the backup after verifying the replacement."));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(FileDiagnostics.Format(historyPath,
                "Unable to complete history replacement; check directory permissions and file locks. " +
                FileDiagnostics.Describe(ex)));
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static FileStream LockDirectory(string directory)
    {
        string path = Path.Combine(directory, "regeneration.lock");
        try
        {
            Directory.CreateDirectory(directory);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(FileDiagnostics.Format(path,
                "Unable to lock generation and notification updates. " + FileDiagnostics.Describe(ex)));
        }
    }

    private static void RefuseExisting(StateSnapshot state, int year)
    {
        if (FindCurrent(state, year) != null)
            throw new CliException("This year already exists; importing over a saved year is refused. " +
                $"Use generate --year {year} --force to regenerate with confirmation.");
    }

    private static AnnualAssignment FindCurrent(StateSnapshot state, int year) =>
        state.Assignments.SingleOrDefault(a => a.Year == year && !a.OverriddenByRunId.HasValue);

    private static AnnualAssignment Find(StateSnapshot state, int year) =>
        FindCurrent(state, year)
        ?? throw new CliException("No saved assignments for the requested year.");

    private static void Print(AnnualAssignment annual, TextWriter output)
    {
        foreach (var pair in annual.Mapping)
            output.WriteLine($"{pair.Person} -> {pair.Has}");
    }

    private static void Notify(AnnualAssignment annual, StateSnapshot state, IStateStore store,
        INotificationSender sender, TextWriter output, string directory)
    {
        if (annual.NotificationStatus != "not-sent")
            throw new CliException("Notifications are sent or started. Retry refused; manual resolution is required because SMTP cannot guarantee exactly-once delivery.");
        ValidateMapping(annual.Mapping);
        var names = ValidateConfiguration(state.Configuration);
        var messages = new List<AssignmentNotification>();
        foreach (var pair in annual.Mapping)
        {
            if (!names.TryGetValue(pair.Person, out var participant) || !names.ContainsKey(pair.Has) ||
                !SmtpNotificationSender.IsValidAddress(participant.Email))
                throw new CliException("Every saved giver and gift recipient must exist in current configuration, and every giver must have a valid email before any send.");
            messages.Add(new AssignmentNotification(annual.Year, annual.RunId,
                participant.Name, participant.Email, pair.Has));
        }
        try { sender.Prepare(messages); }
        catch (InvalidOperationException ex) when (sender is SmtpNotificationSender)
        {
            throw new CliException($"Notification preflight failed. Nothing sent; status remains not-sent. {ex.Message}");
        }
        catch (Exception)
        {
            throw new CliException("Notification preflight failed. Nothing sent; status remains not-sent. Check SMTP configuration.");
        }
        annual.NotificationStatus = "started";
        SaveState(store, state);
        try
        {
            sender.Send(messages);
            annual.NotificationStatus = "sent";
            SaveState(store, state);
        }
        catch (CliException ex)
        {
            annual.NotificationStatus = "started";
            throw new CliException("Notification delivery or final persistence failed. Status remains started; " +
                $"manual resolution is required. SMTP cannot guarantee exactly-once delivery. {ex.Message}");
        }
        catch (Exception)
        {
            annual.NotificationStatus = "started";
            throw new CliException("Notification delivery or final persistence failed. Status remains started; manual resolution is required. SMTP cannot guarantee exactly-once delivery.");
        }
        SaveSentHistory(directory, annual);
        output.WriteLine($"Notifications sent for {annual.Year}; run {annual.RunId}.");
    }

    private static void SaveSentHistory(string directory, AnnualAssignment annual)
    {
        string yearsPath = Path.Combine(directory, "years");
        string historyPath = Path.Combine(yearsPath, $"{annual.Year:D4}.json");
        string temporaryPath = Path.Combine(yearsPath, $".{annual.Year:D4}.{Guid.NewGuid():N}.tmp");
        try
        {
            try
            {
                Directory.CreateDirectory(yearsPath);
                File.WriteAllText(temporaryPath, JsonSerializer.Serialize(annual, HistoryOptions));
                File.Move(temporaryPath, historyPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException(FileDiagnostics.Format(historyPath,
                "Email was sent and state records sent, but the standalone year file could not be saved. " +
                "Do not resend; restore the year file from state. " + FileDiagnostics.Describe(ex)));
        }
    }

    private static void ValidateHistory(LegacyMapping history, int year)
    {
        ValidateMapping(history.Mapping);
        if (history.Year.HasValue && history.Year != year)
            throw new CliException("History year must match the requested year or filename.");
        if (history.RunId == Guid.Empty)
            throw new CliException("History runId must not be empty.");
        if (history.NotificationStatus != null &&
            history.NotificationStatus is not ("not-sent" or "started" or "sent"))
            throw new CliException("History notificationStatus must be not-sent, started or sent.");
        if (history.OverriddenByRunId.HasValue)
            throw new CliException("Standalone history must contain the current run, not an overridden run.");
    }

    private sealed class LegacyMapping
    {
        public int? Year { get; set; }
        public Guid? RunId { get; set; }
        public List<AssignmentPair> Mapping { get; set; }
        public string NotificationStatus { get; set; }
        public Guid? OverriddenByRunId { get; set; }

        public AnnualAssignment ForYear(int year) => new()
        {
            Year = year,
            RunId = RunId ?? Guid.NewGuid(),
            Mapping = Mapping,
            NotificationStatus = NotificationStatus ??
                (year <= StateSnapshot.LegacyEmailStatusCutoffYear ? "sent" : "not-sent")
        };
    }
}

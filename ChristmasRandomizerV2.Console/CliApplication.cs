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

    public static int Run(string[] args, TextWriter output, TextWriter error,
        IStateStore store = null, INotificationSender sender = null, Func<DateTime> clock = null)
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
                               [--allow-missing-history] [--dry-run]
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
                    Email is never automatic. Existing years cannot be overwritten.
                    Notify reads SMTP settings from the file's nested email object.
                    """);
                return 0;
            }
            string directory = Path.GetFullPath(options.DataDirectory ?? JsonStateStore.GetDefaultDataDirectory());
            if (options.Command == "path")
            {
                output.WriteLine(directory);
                return 0;
            }
            store ??= new JsonStateStore(directory);
            StateSnapshot state = store.Load();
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
                    store.Save(state);
                    output.WriteLine("Synthetic template initialized. Replace it with import-config before use.");
                    break;
                case "import-config":
                    state.Configuration = ReadImport<StateConfiguration>(options.Required("--file"));
                    ValidateConfiguration(state.Configuration);
                    store.Save(state);
                    output.WriteLine("Credential-free participant configuration imported.");
                    break;
                case "import":
                    int importYear = options.Year();
                    RefuseExisting(state, importYear);
                    var legacy = ReadImport<LegacyMapping>(options.Required("--file"));
                    ValidateMapping(legacy.Mapping);
                    state.Assignments.Add(new AnnualAssignment
                    {
                        Year = importYear,
                        RunId = Guid.NewGuid(),
                        Mapping = legacy.Mapping
                    });
                    store.Save(state);
                    output.WriteLine($"Imported history for {importYear}; no notifications sent.");
                    break;
                case "generate":
                    Generate(options, state, store, output, (clock ?? (() => DateTime.Now))().Year);
                    break;
                case "show":
                    Print(Find(state, options.Year()), output);
                    break;
                case "list":
                    foreach (var annual in state.Assignments.OrderBy(a => a.Year))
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
                        sender ?? new SmtpNotificationSender(notificationFile), output);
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
        StateConfiguration configuration = ReadImport<StateConfiguration>(configurationPath, allowMissing: true);
        if (configuration != null)
            ValidateConfiguration(configuration);
        else
            configuration = state.Configuration;
        string yearsPath = Path.Combine(directory, "years");
        var imported = new List<AnnualAssignment>();
        var years = new HashSet<int>();
        string[] files;
        try { files = Directory.GetFiles(yearsPath, "*.json"); }
        catch (DirectoryNotFoundException) { files = []; }
        foreach (string file in files.OrderBy(p => p, StringComparer.Ordinal))
        {
            string text = Path.GetFileNameWithoutExtension(file);
            if (text.Length != 4 || text.Any(c => c < '0' || c > '9') ||
                !int.TryParse(text, out int year) || year < 1 || !years.Add(year))
                throw new CliException("History filenames must be unique years in YYYY.json format (0001 through 9999).");
            var history = ReadImport<LegacyMapping>(file);
            ValidateMapping(history.Mapping);
            var saved = state.Assignments.SingleOrDefault(a => a.Year == year);
            if (saved != null)
            {
                var pairs = saved.Mapping.ToDictionary(p => p.Person, p => p.Has,
                    StringComparer.OrdinalIgnoreCase);
                if (pairs.Count != history.Mapping.Count || history.Mapping.Any(p =>
                    !pairs.TryGetValue(p.Person, out string recipient) ||
                    !string.Equals(recipient, p.Has, StringComparison.OrdinalIgnoreCase)))
                    throw new CliException($"History for {year} conflicts with saved assignments; overwrites are refused.");
                continue;
            }
            imported.Add(new AnnualAssignment
            {
                Year = year,
                RunId = Guid.NewGuid(),
                Mapping = history.Mapping
            });
        }
        state.Configuration = configuration;
        state.Assignments.AddRange(imported);
    }

    private static T ReadImport<T>(string path, bool allowMissing = false) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), ImportOptions)
                ?? throw new CliException("Invalid import format.");
        }
        catch (FileNotFoundException) when (allowMissing) { return null; }
        catch (DirectoryNotFoundException) when (allowMissing) { return null; }
        catch (CliException) { throw; }
        catch (Exception) { throw new CliException("Unable to read import; check the file and expected JSON format."); }
    }

    private static Dictionary<string, Participant> ValidateConfiguration(StateConfiguration config)
    {
        if (config?.Names == null || config.Names.Count < 2 || config.Restrictions == null)
            throw new CliException("Configuration requires at least two participants and a restrictions list.");
        var names = new Dictionary<string, Participant>(StringComparer.OrdinalIgnoreCase);
        foreach (var participant in config.Names)
        {
            if (participant == null || !ValidName(participant.Name) ||
                !names.TryAdd(participant.Name, participant))
                throw new CliException("Participant names must be nonempty and unique (case-insensitive).");
        }
        foreach (var pair in config.Restrictions)
            if (pair == null || !ValidName(pair.Person) || !ValidName(pair.CannotHave) ||
                !names.ContainsKey(pair.Person) || !names.ContainsKey(pair.CannotHave))
                throw new CliException("Restrictions must reference configured participants.");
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
        foreach (var pair in mapping)
        {
            if (pair == null || !ValidName(pair.Person) || !ValidName(pair.Has) ||
                string.Equals(pair.Person, pair.Has, StringComparison.OrdinalIgnoreCase) ||
                !givers.Add(pair.Person) || !recipients.Add(pair.Has))
                throw new CliException("History requires unique givers and recipients, with no self assignments.");
        }
        if (!givers.SetEquals(recipients))
            throw new CliException("History must include each participant exactly once as giver and recipient.");
    }

    private static void Generate(CliArguments options, StateSnapshot state, IStateStore store,
        TextWriter output, int currentYear)
    {
        int year = options.Year(currentYear);
        RefuseExisting(state, year);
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
            var history = state.Assignments.SingleOrDefault(a => a.Year == year - offset);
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
        Mapping result;
        try { result = new MappingManager(new Logger(false)).Generate(participants, restrictions); }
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
        if (options.Has("--dry-run"))
        {
            output.WriteLine("Dry run: nothing saved; no email sent.");
            Print(annual, output);
            return;
        }
        state.Assignments.Add(annual);
        store.Save(state);
        output.WriteLine($"Saved {year}: {annual.Mapping.Count} assignments; run {annual.RunId}. No email sent.");
    }

    private static void RefuseExisting(StateSnapshot state, int year)
    {
        if (state.Assignments.Any(a => a.Year == year))
            throw new CliException("This year already exists; rerolls and overwrites are refused, including dry runs.");
    }

    private static AnnualAssignment Find(StateSnapshot state, int year) =>
        state.Assignments.SingleOrDefault(a => a.Year == year)
        ?? throw new CliException("No saved assignments for the requested year.");

    private static void Print(AnnualAssignment annual, TextWriter output)
    {
        foreach (var pair in annual.Mapping)
            output.WriteLine($"{pair.Person} -> {pair.Has}");
    }

    private static void Notify(AnnualAssignment annual, StateSnapshot state, IStateStore store,
        INotificationSender sender, TextWriter output)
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
        catch (Exception)
        {
            throw new CliException("Notification preflight failed. Nothing sent; status remains not-sent. Check SMTP configuration.");
        }
        annual.NotificationStatus = "started";
        store.Save(state);
        try
        {
            sender.Send(messages);
            annual.NotificationStatus = "sent";
            store.Save(state);
        }
        catch (Exception)
        {
            annual.NotificationStatus = "started";
            throw new CliException("Notification delivery or final persistence failed. Status remains started; manual resolution is required. SMTP cannot guarantee exactly-once delivery.");
        }
        output.WriteLine($"Notifications sent for {annual.Year}; run {annual.RunId}.");
    }

    private sealed class LegacyMapping
    {
        public List<AssignmentPair> Mapping { get; set; }
    }
}

namespace ChristmasRandomizerV2.ConsoleApp;

internal sealed class CliArguments
{
    private readonly Dictionary<string, string> options = new(StringComparer.Ordinal);
    public string Command { get; private set; }
    public string DataDirectory => Get("--data-dir");
    public string Get(string name) => options.GetValueOrDefault(name);
    public bool Has(string name) => options.ContainsKey(name);

    public static CliArguments Parse(string[] args)
    {
        var result = new CliArguments();
        var flags = new HashSet<string> { "--send", "--dry-run", "--allow-missing-history", "--force" };
        var values = new HashSet<string> { "--data-dir", "--year", "--exclude-years", "--file" };
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (!flags.Contains(arg) && !values.Contains(arg))
                    throw new CliException("Unknown option. Run help for supported arguments.");
                if (result.options.ContainsKey(arg))
                    throw new CliException("Duplicate option.");
                string value = "";
                if (values.Contains(arg))
                {
                    if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) ||
                        args[i].StartsWith("--", StringComparison.Ordinal))
                        throw new CliException("Missing option value.");
                    value = args[i];
                }
                result.options.Add(arg, value);
            }
            else if (result.Command == null)
                result.Command = arg;
            else
                throw new CliException("Unexpected argument.");
        }
        result.Command ??= "help";
        string[] allowed = result.Command switch
        {
            "help" or "init" or "list" or "path" => [],
            "import-config" => ["--file"],
            "import" => ["--year", "--file"],
            "generate" => ["--year", "--exclude-years", "--allow-missing-history", "--dry-run", "--force"],
            "show" => ["--year"],
            "notify" => ["--year", "--send", "--file"],
            _ => throw new CliException("Unknown command. Run help.")
        };
        if (result.options.Keys.Any(k => k != "--data-dir" && !allowed.Contains(k)))
            throw new CliException("Option is not supported by this command.");
        return result;
    }

    public string Required(string option) =>
        Get(option) ?? throw new CliException($"Required option: {option}.");

    public int Year(int? defaultYear = null)
    {
        string text = Get("--year");
        if (text == null && defaultYear.HasValue)
            return defaultYear.Value;
        if (text == null || !int.TryParse(text, out int year) || year < 1 || year > 9999)
            throw new CliException("Provide --year as an integer from 1 to 9999.");
        return year;
    }
}

internal sealed class CliException(string message) : Exception(message);

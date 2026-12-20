# Repository instructions

## Architecture and identity

- Projects target `net9.0`. Console packages as the `christmas-randomizer`
  .NET tool (`ChristmasRandomizerV2.Tool`), referencing Core.
- `Program` returns `CliApplication.Run`'s exit code. The application owns
  argument parsing, safe imports, calendar-year exclusion policy and explicit
  notifications. Inject `IStateStore`, `INotificationSender`, writers and a
  clock for pure CLI tests.
- Core owns immutable `Person`, `Mapping`, `Restrictions` and the exact uniform
  `MappingManager`. Identity is `StringComparer.OrdinalIgnoreCase`; use
  canonical current participant instances consistently in dictionaries/sets.
- Uniform generation uses exact completion counts and caps residual groups at
  20. Preserve uniformity, required mappings and impossible-input behavior.
- Core.Persistence owns schema-v1 DTOs, `IStateStore` and `JsonStateStore`.
  State uses camelCase, an optimistic revision and atomic replacement. Annual
  mappings have year, run ID and notification status.
- Legacy Core loader/email APIs are not the CLI execution path. Configuration
  imports accept legacy names/restrictions but do not persist the top-level SMTP
  email object. Explicit notify reads that object from its supplied JSON file.

## Commands and safety

- Commands: `help`, `init`, `import-config --file PATH`,
  `import --year YEAR --file PATH`, `generate`, `show --year YEAR`, `list`,
  `path`, `notify --year YEAR --send [--file PATH]`. All accept global `--data-dir PATH`
  before or after the command. Unknown/duplicate/incomplete arguments fail.
- Explicit `--data-dir` loads `config.json` and `years\YYYY.json` for generate,
  show, list and notify. Config contains participants, restrictions and SMTP;
  state remains credential-free. Conflicting history must never replace saved
  mappings or reset delivery status. Read-only commands/dry runs do not save.
  Notify defaults to this config file; explicit `--file` overrides SMTP settings.
- Default state is per-user appdata, with no absolute personal paths or
  automatic legacy migration. `init` creates a synthetic template only and
  refuses existing config; imported config may replace that template.
- Generation defaults to the local year. `--exclude-years 1|2` uses exactly
  Y-1/Y-2, unioned with directional explicit restrictions, ignoring departed
  historical participants. Missing years require explicit
  `--allow-missing-history`.
- Never overwrite a saved year, even with `--dry-run`. Dry-run prints
  assignments but does not write or send. Normal generation and `list` expose
  only metadata; assignment output requires `show` or `--dry-run`.
- Email is never automatic. Require every saved giver and gift recipient to
  exist in current configuration. Validate all addresses and call the sender's
  `Prepare` preflight before any status write, then persist
  `started`, invoke the injectable sender and persist `sent` only after
  success. Refuse `started`/`sent` retries; SMTP exactly-once is impossible.
- Resolve SMTP settings from the supplied JSON file only during explicit send;
  never use SMTP environment variables or persist SMTP credentials. Never read
  credentials, external user files/settings or existing personal JSON during
  development; use synthetic fixtures only. Never print raw file/SMTP
  exception contents, state contents, credentials or recipient details in
  errors. Do not depend on launch profiles.

## Focused validation

From the repository root:

```powershell
dotnet build .\ChristmasRandomizerV2.sln --configuration Release
dotnet test .\ChristmasRandomizerV2.sln --configuration Release
dotnet test .\ChristmasRandomizerV2.Algorithm.Tests\ChristmasRandomizerV2.Algorithm.Tests.csproj --filter FullyQualifiedName~CountsMatchBruteForceForEveryFourPersonExclusionGraph
dotnet test .\ChristmasRandomizerV2.Persistence.Tests\ChristmasRandomizerV2.Persistence.Tests.csproj --filter FullyQualifiedName~StaleWriterCannotReplaceNewerSnapshot
dotnet test .\ChristmasRandomizerV2.Tool.Tests\ChristmasRandomizerV2.Tool.Tests.csproj --filter FullyQualifiedName~CliApplicationTests
dotnet pack .\ChristmasRandomizerV2.Console\ChristmasRandomizerV2.ConsoleApp.csproj --configuration Release --output .\packages
dotnet run --project .\ChristmasRandomizerV2.Console\ChristmasRandomizerV2.ConsoleApp.csproj --no-launch-profile -- help
```

Keep tests synthetic and inject fake delivery. Most tests use in-memory
persistence; JSON-store integration tests use newly created synthetic project
directories and verify durable notification transitions. Do not
run real `notify`, inspect personal data or validate against external history.

# ChristmasRandomizerV2

A .NET 9 command-line tool for exact uniform gift assignments, local annual
history, and separately requested email. No external legacy paths are used and
no personal data is migrated automatically.

## Install locally

From the repository root, with the .NET 9 SDK installed:

```powershell
dotnet pack .\ChristmasRandomizerV2.Console\ChristmasRandomizerV2.ConsoleApp.csproj --configuration Release --output .\packages
dotnet tool install --global ChristmasRandomizerV2.Tool --version 1.0.0 --add-source .\packages
christmas-randomizer help
```

For development, run
`dotnet run --project .\ChristmasRandomizerV2.Console\ChristmasRandomizerV2.ConsoleApp.csproj --no-launch-profile -- help`.

## Pre-commit secrets scanning

Install [Gitleaks](https://github.com/gitleaks/gitleaks#installing) (v8.19.0
or newer) and enable the tracked Git hooks once per clone. On Windows:

```powershell
winget install --id Gitleaks.Gitleaks --exact --source winget
# Open a new terminal after installation so PATH includes Gitleaks.
gitleaks version
git config --local core.hooksPath .githooks
```

On macOS, install with `brew install gitleaks`; on Linux, use an official
release binary. Then run the same `git config` command. On macOS/Linux, also
run `chmod +x .githooks/pre-commit` if the hook is not executable.

The hook scans only staged changes before each commit, including partially
staged files, using Gitleaks' default detection rules. Findings are redacted.
A finding, scanner error, or missing Gitleaks executable blocks the commit.
Remove any detected credentials from the staged content and revoke or rotate
real exposed credentials before retrying. Hooks are local safeguards, not a
scan of existing history or a substitute for server-side protection; Git's
`--no-verify` bypasses them. This setup replaces any existing `core.hooksPath`.

To run the same check manually:

```powershell
gitleaks git --staged --redact --no-banner
```

## Workflow

All commands accept `--data-dir PATH` before or after the command. Otherwise
state lives in the current user's application-data directory, as reported by
`christmas-randomizer path`. There is no dependency on a launch profile.

### One backing-data directory

Put participant/restriction settings and the nested `email` object in
`config.json`, and history files in `years\YYYY.json` beneath your directory.
Use the JSON shapes below. No separate import commands are necessary:

```powershell
christmas-randomizer generate --data-dir .\gift-data --exclude-years 2
christmas-randomizer list --data-dir .\gift-data
christmas-randomizer show --data-dir .\gift-data --year 2026
christmas-randomizer notify --data-dir .\gift-data --year 2026 --send
```

With an explicit `--data-dir`, `generate`, `show`, `list`, and `notify` load
`config.json` if present and all `years\*.json` files. Filenames must be exactly
four digits from `0001.json` through `9999.json`. The current config replaces
the participant settings loaded from state; if absent, existing state settings
remain usable. Missing history follows the calendar-year rules below.
Malformed files and history that differs from an already saved year fail
without writing or sending. Matching history never resets saved delivery status.
File errors identify the affected path and a safe reason: JSON errors include
1-based line and byte positions, and validation errors identify fields or
zero-based list indexes where applicable. Diagnostics never echo participant
details, credentials, raw JSON values or underlying file/SMTP exception messages.

Generated assignments and notification status are stored atomically in
`state.json` in the same directory. Replacing a run also updates its existing
`years\YYYY.json`; successful notification creates or updates that standalone
file. Configuration files are never modified. Read-only commands and dry runs
do not persist imported history (its run IDs become
durable on the next successful write). SMTP credentials stay only in
`config.json`, not state. Email settings are validated only during explicit
notification preflight. `notify --file PATH` can override the directory's
configuration file for SMTP.

### Explicit imports (still supported)

```powershell
christmas-randomizer init
christmas-randomizer import-config --file .\participants.json
christmas-randomizer import --year 2024 --file .\history-2024.json
christmas-randomizer import --year 2025 --file .\history-2025.json
christmas-randomizer generate --year 2026 --exclude-years 2
christmas-randomizer list
christmas-randomizer show --year 2026
christmas-randomizer notify --year 2026 --send --file .\participants.json
```

`init` creates only a synthetic, safe configuration template in state and refuses
an existing configuration. Replace the template with `import-config` before
real use. Configuration imports preserve annual history, replace participant
configuration, and do not copy the top-level SMTP `email` object into state.
Provide the same configuration file to `notify --file` to load email settings
only when explicitly sending.

The configuration file shape is (replace placeholders locally, not in source control):

```json
{
  "names": [
    { "name": "Alex", "email": "alex@example.org" },
    { "name": "Blair", "email": "blair@example.org" },
    { "name": "Casey", "email": "casey@example.org" }
  ],
  "restrictions": [],
  "email": {
    "username": "sender@example.org",
    "password": "YOUR_SMTP_PASSWORD",
    "smtpServer": "smtp.gmail.com",
    "port": 587
  }
}
```

Restrictions have the shape `{"person":"Alex","cannotHave":"Blair"}` and are
directional. Names are canonicalized using case-insensitive ordinal identity;
blank names, leading/trailing whitespace and duplicate identities are rejected.

History imports use
`{"mapping":[{"person":"Alex","has":"Blair"},{"person":"Blair","has":"Casey"},{"person":"Casey","has":"Alex"}]}`.
Each participant must appear exactly once as giver and recipient; self-pairs
are invalid. Historical participants may differ from the current configuration.
An existing year cannot be imported again. A run whose notification status is
`not-sent` can be regenerated normally; its previous unsent run is discarded,
not archived. Runs marked `sent` or `started` (delivery
may have occurred) require `--force` and confirmation:

```powershell
christmas-randomizer generate --year 2026 --force
```

Confirm with `y` or `yes` at the prompt; any other response, including end of
input, cancels without replacing assignments. Every replacement gets a new
run ID and starts with notification status `not-sent`. For `sent` or `started`
runs, the old mapping, run ID and notification status are retained in state,
with `overriddenByRunId` pointing to the replacement. If an unsent replacement
is regenerated again, archived runs link to its new replacement instead.
Previously sent emails cannot be recalled;
generation itself never sends email. An existing `years\YYYY.json` in the
data directory is replaced as well as saved state.
`--dry-run`, with or without `--force`, always allows a preview of an existing
year without confirmation, regardless of email status. It only computes in
memory and prints the candidate: state and year files remain unchanged, and no
email is sent. All normal restrictions and history
requirements still apply. Regeneration samples afresh, so the new mapping may
coincidentally match the old one.

Legacy saved runs through **2026 inclusive** are backfilled to `sent`, because
those emails were delivered using the previous software. This one-time state
migration is applied in memory on load and persisted on the next successful
write, never by a read-only command or dry run. The state marker
`emailStatusBackfilledThroughYear: 2026` prevents newly generated runs for those
years from being relabeled. Mapping-only legacy year files/imports through
2026 also default to `sent`; newer years default to `not-sent`. Explicit
notification status and run IDs in standalone year files/imports are preserved.

Generation defaults to the current **local calendar year**. `--exclude-years 1`
(the default) excludes exactly Y-1; `--exclude-years 2` excludes exactly Y-1 and
Y-2, not the latest available files. These directional exclusions are unioned
with explicit restrictions. Historical pairs involving departed participants
are ignored. Missing selected calendar years fail with guidance; for a first
run or deliberately incomplete history use `--allow-missing-history`.

`generate --dry-run` prints a fresh candidate without writing state or sending
email. Normal generation saves the complete mapping first and prints only
metadata. Assignment details appear only with explicit `show --year YEAR` or
`--dry-run`. `list` prints years, counts, run IDs and notification status.
`show`, `list`, `notify` and calendar-history exclusions use only current runs;
overridden runs remain in state for audit.
Unknown, duplicate, incomplete or inappropriate arguments fail with a nonzero
exit code.

### Uniformity and limits

The Core generator samples uniformly among all feasible complete assignments
using exact completion counts, rather than shuffled retries. Before sampling,
`generate` (including `--dry-run`) prints `Possible valid assignments: N` for
the current participants, explicit restrictions and selected calendar-year
exclusions. Impossible constraints print a count of zero and fail without saving.
Counting uses memoized subsets, not enumeration of complete assignments, and
generation reuses those cached counts rather than computing them twice.
The exponential dynamic program is intentionally capped at **20 residual participants** after
required assignments are removed. This favors auditable exact uniformity for
small groups over large-group scalability. Impossible constraints fail without
saving a partial mapping.

### Explicit email only

`notify --year YEAR --send` is the only SMTP entry point. Use `--data-dir PATH`
to read its `config.json`, or supply `--file PATH` explicitly. Every saved giver and
gift recipient must still exist in the current configuration. It validates every
giver's email and preflights SMTP settings before changing status or sending
anything. Invalid settings leave `not-sent`, so they can be corrected safely.
SMTP settings are read only during this explicit delivery from the supplied
JSON file's nested `email` object shown above; environment variables are not
used. All four settings are required: `username` must be a valid sender email
address (it is also the From address), `password` must be nonblank,
`smtpServer` must be a hostname or IP address, and `port` must be an integer
from 1 to 65535. Missing, malformed, unreadable or invalid settings fail before
any status write or delivery. The email object is optional for participant
import and generation, which never send email or persist SMTP credentials.

The supplied file contains a plaintext password: restrict access to it and
keep it outside source control and shared backups. For Gmail, use an app
password if required by your account. SMTP uses TLS; subjects include
the saved year and run ID. No command prints SMTP credentials or raw diagnostic
contents. The initialized `.invalid` addresses cannot be notified.

The saved mapping always precedes email. Status is durably changed from
`not-sent` to `started` **before** SMTP delivery and to `sent` only after all sends
succeed. Any delivery failure, interruption, or uncertain final save leaves
`started`; automatic retries of `started` and `sent` runs are refused. Manual
resolution requires checking actual deliveries before any deliberate state
repair. SMTP cannot guarantee exactly-once delivery.

After successful delivery and the durable `sent` status update, notification
atomically writes `years\YYYY.json` in the data directory. This standalone file
contains the current run's `year`, `runId`, `mapping` and `notificationStatus`,
so reloading it preserves the association between assignments and delivery.
If exporting the file fails after delivery, state remains `sent`, the command
reports the export failure, and retrying will not send email again.

## State and tests

The credential-free camelCase state has schema version `1`, a revision for
optimistic concurrency, `configuration` (`names` and `restrictions`), and
`assignments` (`year`, `runId`, `mapping`, `notificationStatus`, and optional
`overriddenByRunId`). Only one run per year is current; override links preserve
the replacement chain for sent/started runs, skipping discarded unsent runs.
`emailStatusBackfilledThroughYear` records the legacy
email-status migration. Participant
emails and assignment details are still private data: protect and back up the
per-user state directory. State persistence validates data and uses atomic
replacement; do not modify state concurrently with a command.

`IStateStore.Load()` and `Save(StateSnapshot)` separate storage from assignment
and history policy. A future database implementation can replace
`JsonStateStore` without changing that policy. Implementations must reject
stale revisions and commit a complete snapshot atomically; a successful save
updates the caller's revision. The JSON implementation takes an exclusive
writer lock and flushes a sibling temporary file before replacement.

CLI tests use synthetic configuration/history, in-memory stores and fake
delivery, plus freshly created synthetic directories for JSON-store notification
integration tests; they never require credentials or a network:

```powershell
dotnet build .\ChristmasRandomizerV2.sln --configuration Release
dotnet test .\ChristmasRandomizerV2.sln --configuration Release
dotnet test .\ChristmasRandomizerV2.Algorithm.Tests\ChristmasRandomizerV2.Algorithm.Tests.csproj --filter FullyQualifiedName~CountsMatchBruteForceForEveryFourPersonExclusionGraph
dotnet test .\ChristmasRandomizerV2.Persistence.Tests\ChristmasRandomizerV2.Persistence.Tests.csproj --filter FullyQualifiedName~StaleWriterCannotReplaceNewerSnapshot
dotnet test .\ChristmasRandomizerV2.Tool.Tests\ChristmasRandomizerV2.Tool.Tests.csproj --filter FullyQualifiedName~CliApplicationTests
```
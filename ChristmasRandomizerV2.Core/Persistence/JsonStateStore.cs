using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ChristmasRandomizerV2.Core.Persistence
{
    public sealed class JsonStateStore : IStateStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        public JsonStateStore(string dataDirectory)
        {
            if (string.IsNullOrWhiteSpace(dataDirectory))
                throw new ArgumentException("A data directory is required.", nameof(dataDirectory));

            DataDirectory = Path.GetFullPath(dataDirectory);
        }

        public string DataDirectory { get; }

        public static string GetDefaultDataDirectory()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
                throw new InvalidOperationException(
                    "Local application data is unavailable. Specify a directory with --data-dir.");

            return Path.Combine(root, "ChristmasRandomizerV2");
        }

        public StateSnapshot Load()
        {
            try
            {
                // Delete sharing permits an atomic replacement while a reader holds the old snapshot.
                using var stream = new FileStream(
                    StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                StateSnapshot state = JsonSerializer.Deserialize<StateSnapshot>(stream, JsonOptions);
                Validate(state);
                return state;
            }
            catch (FileNotFoundException)
            {
                return new StateSnapshot();
            }
            catch (DirectoryNotFoundException)
            {
                return new StateSnapshot();
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The state file contains malformed JSON.", exception);
            }
        }

        public void Save(StateSnapshot state)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            Validate(state);
            Directory.CreateDirectory(DataDirectory);
            using var stateLock = new FileStream(
                Path.Combine(DataDirectory, "state.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);

            StateSnapshot current = Load();
            if (!string.Equals(current.Revision, state.Revision, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "The state has changed since it was loaded. Reload it before saving.");

            // Serialize a separate snapshot so every failure leaves the caller's revision intact.
            StateSnapshot replacement = JsonSerializer.Deserialize<StateSnapshot>(
                JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions), JsonOptions);
            replacement.Revision = Guid.NewGuid().ToString("D");
            Validate(replacement);
            string temporaryPath = Path.Combine(DataDirectory, $".state.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(
                    temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, replacement, JsonOptions);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporaryPath, StatePath, overwrite: true);
                state.Revision = replacement.Revision;
            }
            finally
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
        }

        private string StatePath => Path.Combine(DataDirectory, "state.json");

        private static void Validate(StateSnapshot state)
        {
            if (state == null)
                throw new InvalidDataException("The state snapshot must not be null.");
            if (state.SchemaVersion != 1)
                throw new InvalidDataException($"Unsupported state schema version: {state.SchemaVersion}.");
            if (state.Assignments == null)
                throw new InvalidDataException("The assignments list must not be null.");

            if (state.Configuration != null)
            {
                if (state.Configuration.Names == null || state.Configuration.Restrictions == null)
                    throw new InvalidDataException("Configuration lists must not be null.");
                foreach (Participant participant in state.Configuration.Names)
                {
                    if (participant == null || participant.Name == null)
                        throw new InvalidDataException("Participants and their names must not be null.");
                }
                foreach (ExcludedPair pair in state.Configuration.Restrictions)
                {
                    if (pair == null || pair.Person == null || pair.CannotHave == null)
                        throw new InvalidDataException("Restrictions and their names must not be null.");
                }
            }

            var years = new HashSet<int>();
            foreach (AnnualAssignment assignment in state.Assignments)
            {
                if (assignment == null)
                    throw new InvalidDataException("Annual assignments must not be null.");
                if (assignment.Year < 1 || assignment.Year > 9999 || !years.Add(assignment.Year))
                    throw new InvalidDataException("Assignment years must be unique and between 1 and 9999.");
                if (assignment.NotificationStatus != "not-sent" &&
                    assignment.NotificationStatus != "sent" &&
                    assignment.NotificationStatus != "started")
                    throw new InvalidDataException("Invalid assignment notification status.");
                if (assignment.Mapping == null)
                    throw new InvalidDataException("Assignment mappings must not be null.");
                foreach (AssignmentPair pair in assignment.Mapping)
                {
                    if (pair == null || pair.Person == null || pair.Has == null)
                        throw new InvalidDataException("Assignment pairs and their names must not be null.");
                }
            }
        }
    }
}

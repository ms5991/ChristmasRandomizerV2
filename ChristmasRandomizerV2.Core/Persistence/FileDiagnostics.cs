using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ChristmasRandomizerV2.Core.Persistence
{
    public static class FileDiagnostics
    {
        public static string Format(string path, string problem) =>
            $"File '{new string(path.Select(c => char.IsControl(c) ? '?' : c).ToArray())}': {problem}";

        public static string Describe(Exception exception) => exception switch
        {
            JsonException json => "Malformed JSON or an incorrect JSON value type." +
                (json.LineNumber.HasValue && json.BytePositionInLine.HasValue
                    ? $" Line {json.LineNumber.Value + 1}, byte {json.BytePositionInLine.Value + 1} (1-based)."
                    : ""),
            FileNotFoundException => "File not found.",
            DirectoryNotFoundException => "Containing directory not found.",
            UnauthorizedAccessException => "Access denied; check permissions and whether the path is a directory.",
            IOException => "Unable to access the file; check locks, disk space and filesystem availability.",
            ArgumentException or NotSupportedException => "Invalid or unsupported file path.",
            _ => "Unable to process the file."
        };
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed class ReportPrivacy(string profile, string temp, string user, string machine)
{
    public static ReportPrivacy Current() => new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Path.GetTempPath(), Environment.UserName, Environment.MachineName);

    // Remove the entire remaining path, including spaces, up to the end of the quoted message.
    private static readonly Regex PathPattern = new(
        """(?:[A-Za-z]:[\\/]|[\\/]{2})[^'"\r\n]*""", RegexOptions.CultureInvariant);

    public string Clean(string text)
    {
        text = PathPattern.Replace(text, match =>
        {
            string path = match.Value.Replace('/', '\\');
            if (Under(path, temp)) return "%TEMP%";
            if (Under(path, profile)) return "%USERPROFILE%";
            return "%PATH%";
        });
        foreach (string name in new[] { user, machine })
            if (!string.IsNullOrWhiteSpace(name))
                text = Regex.Replace(text, $@"(?<![\p{{L}}\d]){Regex.Escape(name)}(?![\p{{L}}\d])",
                    "%PRIVATE%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return text;
    }

    private static bool Under(string path, string root)
    {
        root = root.Replace('/', '\\').TrimEnd('\\');
        return root.Length > 0 && (path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase));
    }

    public DiagnosticReport Protect(DiagnosticReport report)
    {
        var type = ReportJsonContext.Default.DiagnosticReport;
        var tree = JsonSerializer.SerializeToNode(report, type)!;
        Visit(tree);
        return tree.Deserialize(type)!;
    }

    private void Visit(JsonNode? node)
    {
        if (node is JsonArray array)
            foreach (var item in array) Visit(item);
        if (node is not JsonObject obj) return;
        foreach (var (key, child) in obj.ToArray())
        {
            // Only free text. Never rewrite a version, enum, timestamp, GUID or number.
            if (key is "errorMessage" or "rawValue" or "value" or "planName" or "model" or "source" or "volume"
                && child is JsonValue scalar && scalar.TryGetValue<string>(out var text))
            {
                // Storage counters also use decimal strings on the wire.
                if (key == "value" && text.All(char.IsAsciiDigit)) continue;
                obj[key] = Clean(text);
            }
            else Visit(child);
        }
    }
}

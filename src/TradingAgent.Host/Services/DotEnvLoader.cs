namespace TradingAgent.Host.Services;

/// <summary>
/// Lightweight, zero-dependency .env loader for local Development (VS / Rider / VS Code F5).
/// Existing process environment variables always take precedence over .env values.
/// </summary>
public static class DotEnvLoader
{
    public static string? FindEnvFileUpward(string startDirectory)
    {
        var dir = new DirectoryInfo(startDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, ".env");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        return null;
    }

    public static IReadOnlyDictionary<string, string> ParseLines(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.OrdinalIgnoreCase))
            {
                line = line[7..].TrimStart();
            }

            var eqIndex = line.IndexOf('=');
            if (eqIndex <= 0)
            {
                continue;
            }

            var key = line[..eqIndex].Trim();
            var value = StripQuotesAndInlineComment(line[(eqIndex + 1)..].Trim());
            if (!string.IsNullOrWhiteSpace(key))
            {
                result[key] = value;
            }
        }
        return result;
    }

    public static string? LoadFromRepositoryRoot(string startDirectory, bool skipDockerOnlyHosts = true)
    {
        var envPath = FindEnvFileUpward(startDirectory);
        if (envPath is null) return null;

        var entries = ParseLines(File.ReadAllLines(envPath));
        foreach (var (key, value) in entries)
        {
            // Never override an environment variable that was already set explicitly.
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                continue;
            }

            // Leave Docker-compose hostnames out so appsettings.Development.json's localhost endpoints win.
            if (skipDockerOnlyHosts && IsDockerOnlyEndpoint(key, value))
            {
                continue;
            }

            Environment.SetEnvironmentVariable(key, value);
        }

        return envPath;
    }

    public static bool IsDockerOnlyEndpoint(string key, string value)
    {
        if (key.Equals("POSTGRES_CONNECTION_STRING", StringComparison.OrdinalIgnoreCase))
        {
            return value.Contains("Host=postgres;", StringComparison.OrdinalIgnoreCase)
                   || value.EndsWith("Host=postgres", StringComparison.OrdinalIgnoreCase);
        }

        if (key.Equals("REDIS_CONNECTION_STRING", StringComparison.OrdinalIgnoreCase))
        {
            return value.Equals("redis:6379", StringComparison.OrdinalIgnoreCase)
                   || value.Equals("redis", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string StripQuotesAndInlineComment(string raw)
    {
        if (raw.Length >= 2 && ((raw[0] == '"' && raw[^1] == '"') || (raw[0] == '\'' && raw[^1] == '\'')))
        {
            return raw[1..^1];
        }

        // Remove unquoted inline comments preceded by whitespace (e.g. "PAPER   # default").
        for (var i = 1; i < raw.Length; i++)
        {
            if (raw[i] == '#' && char.IsWhiteSpace(raw[i - 1]))
            {
                return raw[..i].TrimEnd();
            }
        }

        return raw;
    }
}

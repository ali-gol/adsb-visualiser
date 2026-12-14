using Microsoft.Data.Sqlite;

namespace ModernRadar.Infrastructure.ExternalServices;

/// <summary>
/// Helpers for resolving relative SQLite database paths independent of process CWD
/// and sanitizing VRS BaseStation.sqb fields that contain embedded quotes/backticks.
/// </summary>
public static class SqliteConnectionHelper
{
    public static string ResolveConnectionString(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        var builder = new SqliteConnectionStringBuilder(connectionString);
        string dataSource = builder.DataSource;

        if (string.IsNullOrWhiteSpace(dataSource)
            || dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
            || Path.IsPathRooted(dataSource))
        {
            return builder.ConnectionString;
        }

        // 1. Existing file relative to current working directory
        if (File.Exists(dataSource))
        {
            builder.DataSource = Path.GetFullPath(dataSource);
            return builder.ConnectionString;
        }

        // 2. Next to the compiled binary / single-file host executable
        string baseDirCandidate = Path.Combine(AppContext.BaseDirectory, dataSource);
        if (File.Exists(baseDirCandidate))
        {
            builder.DataSource = baseDirCandidate;
            return builder.ConnectionString;
        }

        // 3. Running `dotnet run --project ModernRadar.Host` from repository root
        string hostDirCandidate = Path.Combine(Directory.GetCurrentDirectory(), "ModernRadar.Host", dataSource);
        if (File.Exists(hostDirCandidate))
        {
            builder.DataSource = hostDirCandidate;
            return builder.ConnectionString;
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// Strips surrounding single quotes, backticks, double quotes, and whitespace from VRS SQLite fields.
    /// Converts placeholder values like "''" or "``" into null.
    /// </summary>
    public static string? SanitizeDbField(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        string cleaned = value.Trim().Trim('\'', '`', '"').Trim();
        if (string.IsNullOrWhiteSpace(cleaned)) return null;

        return cleaned;
    }
}

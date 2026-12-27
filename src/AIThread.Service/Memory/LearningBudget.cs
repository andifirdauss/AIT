using AIThread.Common.IO;
using Microsoft.Data.Sqlite;

namespace AIThread.Service.Memory;

// Reserve before each model call. An interrupted call leaves its entire estimate charged, even after a restart.
public sealed class LearningBudget(Guid projectId, int dailyTokens, TimeProvider clock, string? directory = null)
{
    private readonly string _directory = directory ?? Path.Combine(AppStorage.Root, "learning");
    private readonly Dictionary<int, (int Day, int Count)> _reservations = new();

    public bool TryReserve(int tokens)
    {
        if (tokens <= 0 || tokens > dailyTokens) return false;
        lock (_reservations)
        {
            var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).DayNumber;
            if (!Change(day, tokens, reserve: true)) return false;
            // Equal amounts can settle in either order. Across midnight there is no reliable way to
            // attribute a refund, so keep both estimates until those overlapping calls drain.
            var pending = _reservations.GetValueOrDefault(tokens);
            if (pending.Count != 0 && pending.Day != day) day = -1;
            _reservations[tokens] = (day, pending.Count + 1);
            return true;
        }
    }

    // Only the reserving instance may return unused tokens. Unknown usage and failed writes never grant credit.
    public void Settle(int reserved, int used)
    {
        lock (_reservations)
        {
            if (!_reservations.TryGetValue(reserved, out var pending)) return;
            if (pending.Count == 1) _reservations.Remove(reserved);
            else _reservations[reserved] = (pending.Day, pending.Count - 1);
            if (used <= 0 || used == reserved) return;
            if (pending.Day < 0 && used < reserved) return;
            var day = pending.Day < 0 ? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).DayNumber : pending.Day;
            Change(day, used - reserved, reserve: false);
        }
    }

    private bool Change(int day, int delta, bool reserve)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(_directory, "budget.db"), Pooling = false, DefaultTimeout = 5
            }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            if (reserve)
            {
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS Usage (
                        Project TEXT PRIMARY KEY, Day INTEGER NOT NULL, Tokens INTEGER NOT NULL CHECK(Tokens >= 0))
                    """;
                command.ExecuteNonQuery();
                // One conditional write arbitrates concurrent scans, including those in another process.
                command.CommandText = """
                    INSERT INTO Usage(Project, Day, Tokens) VALUES($project, $day, $delta)
                    ON CONFLICT(Project) DO UPDATE SET
                        Day = $day, Tokens = CASE WHEN Day < $day THEN $delta ELSE Tokens + $delta END
                    WHERE Day < $day OR (Day = $day AND Tokens + $delta <= $limit)
                    """;
                command.Parameters.AddWithValue("$limit", dailyTokens);
            }
            else
            {
                command.CommandText = "UPDATE Usage SET Tokens = Tokens + $delta WHERE Project = $project AND Day = $day";
            }
            command.Parameters.AddWithValue("$project", projectId.ToString("N"));
            command.Parameters.AddWithValue("$day", day);
            command.Parameters.AddWithValue("$delta", delta);
            return command.ExecuteNonQuery() == 1;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            // Quota storage unavailable: allow static learning only. Never recreate a damaged ledger.
            return false;
        }
    }
}

using System.Globalization;
using System.Text.Json.Nodes;
using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis
{
    private MyTaskSuggestions ReadSuggestions(JsonObject json, IReadOnlyList<Candidate> candidates, MyTaskClassification? current)
    {
        string? title = null;
        if (json["title"] is JsonValue titleValue && titleValue.TryGetValue<string>(out var rawTitle) && !string.IsNullOrWhiteSpace(rawTitle))
        {
            var line = rawTitle.Trim().Split(['\r', '\n'], 2)[0];
            if (line.Length <= 160 && line.All(c => !char.IsControl(c))) title = secrets.Redact(line);
        }
        DateOnly? date = json["dueDate"] is JsonValue dateValue && dateValue.TryGetValue<string>(out var rawDate)
            && DateOnly.TryParseExact(rawDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : null;
        MyTaskClassification? classification = null;
        if (json["candidate"] is JsonValue candidate && candidate.TryGetValue<int>(out var index) && index > 0 && index <= candidates.Count)
        {
            var item = candidates[index - 1];
            if (item.Classification != current && candidates.Count(other =>
                string.Equals(other.Repository, item.Repository, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(other.Project, item.Project, StringComparison.OrdinalIgnoreCase)) == 1)
                classification = item.Classification;
        }
        return new(Title: title, Classification: classification, DueDate: date);
    }
}

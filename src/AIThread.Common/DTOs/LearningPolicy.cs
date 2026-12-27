namespace AIThread.Common.DTOs;

public sealed record LearningPolicy(string Mode = "manual", bool Background = false, bool UseReviewer = false,
    bool Share = false, bool UseShared = false, int DailyTokens = 30000, int IntervalMinutes = 60);

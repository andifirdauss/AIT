using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

internal static class CliOutputPreferences
{
    public static void Validate(CliOutputDetail? detail, CliOutputStyle? style)
    {
        if (detail.HasValue && !Enum.IsDefined(detail.Value))
            throw new AppValidationException(Lang.T("Tingkat detail CLI tidak valid.", "Invalid CLI detail level."));
        if (style.HasValue && !Enum.IsDefined(style.Value))
            throw new AppValidationException(Lang.T("Gaya output CLI tidak valid.", "Invalid CLI output style."));
    }

    public static string Label(CliOutputDetail detail) => detail switch
    {
        CliOutputDetail.Compact => Lang.T("Ringkas", "Compact"),
        CliOutputDetail.Standard => Lang.T("Standar", "Standard"),
        CliOutputDetail.Detailed => Lang.T("Terperinci", "Detailed"),
        _ => throw new ArgumentOutOfRangeException(nameof(detail))
    };

    public static string Label(CliOutputStyle style) => style switch
    {
        CliOutputStyle.Plain => Lang.T("Teks biasa", "Plain"),
        CliOutputStyle.Visual => Lang.T("Visual", "Visual"),
        CliOutputStyle.Dashboard => Lang.T("Dasbor", "Dashboard"),
        _ => throw new ArgumentOutOfRangeException(nameof(style))
    };
}

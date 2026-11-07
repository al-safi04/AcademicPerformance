using System.Globalization;

namespace AcademicPerformance.Web.Services;

/// <summary>The UI languages the app supports. Arabic is the default; the user's choice is kept in the culture cookie.</summary>
public static class AppCultures
{
    public const string Arabic = "ar-JO";
    public const string English = "en";

    /// <summary>UI cultures (texts and direction), Arabic first as the default.</summary>
    public static readonly CultureInfo[] Supported = [new(Arabic), new(English)];

    /// <summary>
    /// Numbers and dates are formatted the same way in both languages, as before localization: Gregorian calendar,
    /// Latin digits, '.' decimals. Formatting with ar-JO would print 75.5 as "75٫5" and add RTL marks inside dates.
    /// </summary>
    public static readonly CultureInfo Formatting = new("en-US");

    public static bool IsSupported(string? name) =>
        Supported.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}

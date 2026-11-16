using System.Globalization;

namespace AcademicPerformance.Application.Services;

/// <summary>
/// Unicode bidi isolates for text that mixes Arabic and English. Without them an Arabic course title that ends in a
/// digit flips inside an English sentence ("1 بحوث ومشروع تخرج"), a list of Arabic names reverses in English, and a
/// negative number inside Arabic text shows its minus on the wrong side ("2.4-"). The marks are plain characters,
/// so they work in toasts, report text, localized format strings and title attributes alike.
/// </summary>
public static class Bidi
{
    private const char Lri = '⁦', Fsi = '⁨', Pdi = '⁩';

    /// <summary>User content (names, titles): direction from its first strong character, isolated from the sentence.</summary>
    public static string Isolate(string? text) => string.IsNullOrEmpty(text) || IsIsolated(text) ? text ?? "" : $"{Fsi}{text}{Pdi}";

    /// <summary>Always left-to-right, isolated: signed numbers, dates, codes.</summary>
    public static string Ltr(string? text) => string.IsNullOrEmpty(text) || IsIsolated(text) ? text ?? "" : $"{Lri}{text}{Pdi}";

    /// <summary>
    /// Prepares format arguments: text is isolated, signed numbers are forced LTR, unsigned numbers stay as they are
    /// (so "75%" keeps its percent sign next to the number in both directions).
    /// </summary>
    public static object[] Args(object[] args, IFormatProvider culture)
    {
        var result = new object[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            result[i] = args[i] switch
            {
                string s when IsNumber(s) => s.StartsWith('-') || s.StartsWith('+') ? Ltr(s) : s,
                string s => Isolate(s),
                double d when d < 0 => Ltr(d.ToString(culture)),
                int n when n < 0 => Ltr(n.ToString(culture)),
                var other => other
            };
        }
        return result;
    }

    private static bool IsIsolated(string text) => text[0] is >= '⁦' and <= '⁨';

    private static bool IsNumber(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}

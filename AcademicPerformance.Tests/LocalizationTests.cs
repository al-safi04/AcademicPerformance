using System.Collections;
using System.Globalization;
using System.Resources;
using AcademicPerformance.Web.Components.Pages;
using AcademicPerformance.Web.Services;
using FluentAssertions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AcademicPerformance.Tests;

public class LocalizationTests
{
    private static readonly System.Reflection.Assembly Web = typeof(AppCultures).Assembly;
    private static readonly System.Reflection.Assembly Application = typeof(AcademicPerformance.Application.Services.AppState).Assembly;

    /// <summary>Base names of the compiled Resources/*.resx files (the Arabic, culture-neutral ones) in Web and Application.</summary>
    private static List<string> BaseNames() => new[] { Web, Application }
        .SelectMany(a => a.GetManifestResourceNames())
        .Where(n => n.Contains(".Resources.") && n.EndsWith(".resources"))
        .Select(n => n[..^".resources".Length]).ToList();

    public static TheoryData<string> ResourceBaseNames() => new(BaseNames());

    private static Dictionary<string, string> Read(string baseName, CultureInfo culture) =>
        new ResourceManager(baseName, baseName.StartsWith("AcademicPerformance.Application.") ? Application : Web)
            .GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);

    [Fact]
    public void ResxFiles_AreCompiledIntoTheWebAssembly()
    {
        BaseNames().Should().Contain(new[]
        {
            "AcademicPerformance.Web.Resources.Components.Layout.NavMenu",
            "AcademicPerformance.Web.Resources.Components.Layout.MainLayout",
            "AcademicPerformance.Web.Resources.Components.Pages.Login",
            "AcademicPerformance.Web.Resources.Components.Pages.Home",
            "AcademicPerformance.Web.Resources.Components.Pages.StudentDashboard",
            "AcademicPerformance.Web.Resources.Components.Pages.TakeQuiz",
            "AcademicPerformance.Web.Resources.Components.Pages.Announcements",
            "AcademicPerformance.Web.Resources.Components.Pages.Course",
            "AcademicPerformance.Web.Resources.Components.Pages.TeacherCourse",
            "AcademicPerformance.Web.Resources.Components.Pages.AdminPanel",
            "AcademicPerformance.Web.Resources.Components.Pages.AIAnalytics",
            "AcademicPerformance.Application.Resources.AppStateMessages",
            "AcademicPerformance.Application.Resources.AnalyticsReport"
        });
    }

    [Theory]
    [MemberData(nameof(ResourceBaseNames))]
    public void EveryArabicKey_HasAnEnglishTranslation(string baseName)
    {
        var arabic = Read(baseName, CultureInfo.InvariantCulture);
        var english = Read(baseName, new CultureInfo("en"));

        arabic.Should().NotBeEmpty();
        english.Keys.Should().BeEquivalentTo(arabic.Keys);
        foreach (var (key, value) in english)
        {
            value.Should().NotBeNullOrWhiteSpace($"{key} needs an English text");
            value.Count(c => c == '{').Should().Be(arabic[key].Count(c => c == '{'), $"{key} must keep the same placeholders");
        }
    }

    [Fact]
    public void Localizer_ResolvesTheComponentResourcesForBothLanguages()
    {
        var factory = new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions { ResourcesPath = "Resources" }), NullLoggerFactory.Instance);
        var login = factory.Create(typeof(Login));
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = AppCultures.Supported[0];
            login["PageTitle"].ResourceNotFound.Should().BeFalse();
            login["PageTitle"].Value.Should().Be("تسجيل الدخول");

            CultureInfo.CurrentUICulture = AppCultures.Supported[1];
            login["PageTitle"].Value.Should().Be("Sign in");
            login["LockedOut", 15].Value.Should().Contain("15 min");
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void Arabic_IsTheDefault_AndFormattingIsGregorianWithLatinDigitsInBothLanguages()
    {
        AppCultures.Supported[0].Name.Should().Be(AppCultures.Arabic);
        AppCultures.Supported[0].TextInfo.IsRightToLeft.Should().BeTrue();
        AppCultures.Supported[1].TextInfo.IsRightToLeft.Should().BeFalse();

        // One formatting culture for both UI languages, so dates and numbers never change with the language.
        var f = AppCultures.Formatting;
        f.DateTimeFormat.Calendar.Should().BeOfType<GregorianCalendar>();
        new DateTime(2026, 11, 20, 9, 30, 0).ToString("yyyy/MM/dd HH:mm", f).Should().Be("2026/11/20 09:30");
        75.25.ToString(f).Should().Be("75.25");
    }

    [Theory]
    [InlineData("ar-JO", true)]
    [InlineData("EN", true)]
    [InlineData("fr", false)]
    [InlineData(null, false)]
    public void OnlySupportedCulturesAreAccepted(string? name, bool expected) =>
        AppCultures.IsSupported(name).Should().Be(expected);
}

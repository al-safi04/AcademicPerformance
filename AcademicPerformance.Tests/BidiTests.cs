using System.Globalization;
using AcademicPerformance.Application.Services;
using FluentAssertions;

namespace AcademicPerformance.Tests;

public class BidiTests
{
    private const string Fsi = "\u2068", Lri = "\u2066", Pdi = "\u2069";

    [Fact]
    public void Args_IsolatesText_AndForcesSignedNumbersLtr()
    {
        var args = Bidi.Args(["بحوث 1", "-2.4", "+1.5", "75.5", 3, -4.5, ""], CultureInfo.InvariantCulture);

        args.Should().Equal(
            Fsi + "بحوث 1" + Pdi,   // user content: own direction
            Lri + "-2.4" + Pdi,     // minus stays in front of the number in Arabic text
            Lri + "+1.5" + Pdi,
            "75.5",                 // unsigned numbers untouched, so "75.5%" keeps the percent next to it
            3,
            Lri + "-4.5" + Pdi,
            "");
    }

    [Fact]
    public void Isolate_DoesNotWrapTwice()
    {
        var once = Bidi.Isolate("مدير");

        Bidi.Isolate(once).Should().Be(once);
        Bidi.Args([once], CultureInfo.InvariantCulture).Should().Equal(once);
    }

    [Fact]
    public void Ltr_WrapsInLeftToRightIsolate()
    {
        Bidi.Ltr("2026/11/16 10:30").Should().Be(Lri + "2026/11/16 10:30" + Pdi);
        Bidi.Ltr(null).Should().BeEmpty();
    }
}

using AcademicPerformance.Web.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace AcademicPerformance.Tests;

public class DemoModeTests
{
    private static IConfiguration Config(string? demoMode) => new ConfigurationBuilder()
        .AddInMemoryCollection(demoMode == null ? [] : [new("DemoMode", demoMode)])
        .Build();

    [Theory]
    [InlineData(null, true, true)]      // unset: on in Development
    [InlineData(null, false, false)]    // unset: off elsewhere
    [InlineData("true", false, true)]   // explicit setting wins
    [InlineData("false", true, false)]
    public void IsEnabled_FollowsTheSettingOrTheEnvironment(string? setting, bool isDevelopment, bool expected) =>
        DemoMode.IsEnabled(Config(setting), isDevelopment).Should().Be(expected);
}

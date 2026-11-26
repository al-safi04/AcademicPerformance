namespace AcademicPerformance.Web.Services;

/// <summary>
/// "DemoMode" setting: shows the demo accounts (with their known passwords) on the login page.
/// Defaults to on in Development and off elsewhere, so a deployed site doesn't advertise the admin login.
/// </summary>
public static class DemoMode
{
    public static bool IsEnabled(IConfiguration config, bool isDevelopment) => config.GetValue("DemoMode", isDevelopment);
}

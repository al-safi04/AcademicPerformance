using MudBlazor;

namespace AcademicPerformance.Web.Components.Layout;

/// <summary>
/// MudBlazor side of design system v2. The same colors are CSS variables in wwwroot/app.css
/// (used by our own markup); keep both in sync when a color changes.
/// </summary>
public static class AppTheme
{
    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#0f766e",
            PrimaryDarken = "#115e59",
            PrimaryContrastText = "#ffffff",
            Secondary = "#475569",
            Background = "#f8fafc",
            Surface = "#ffffff",
            AppbarBackground = "#ffffff",
            AppbarText = "#0f172a",
            DrawerBackground = "#ffffff",
            DrawerText = "#334155",
            TextPrimary = "#0f172a",
            TextSecondary = "#64748b",
            LinesDefault = "#e2e8f0",
            Divider = "#e2e8f0",
            Success = "#15803d",
            Warning = "#b45309",
            Error = "#b91c1c",
            Info = "#0f766e",
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#2dd4bf",
            PrimaryDarken = "#5eead4",
            PrimaryContrastText = "#042f2e",
            Secondary = "#94a3b8",
            Background = "#0b1120",
            Surface = "#131c2e",
            AppbarBackground = "#131c2e",
            AppbarText = "#f1f5f9",
            DrawerBackground = "#131c2e",
            DrawerText = "#cbd5e1",
            TextPrimary = "#f1f5f9",
            TextSecondary = "#94a3b8",
            LinesDefault = "#263449",
            Divider = "#263449",
            Success = "#4ade80",
            Warning = "#fbbf24",
            Error = "#f87171",
            Info = "#2dd4bf",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = ["Cairo", "Segoe UI", "Tahoma", "Arial", "sans-serif"] }
        },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "8px" }
    };
}

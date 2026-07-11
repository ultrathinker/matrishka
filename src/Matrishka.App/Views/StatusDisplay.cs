using Avalonia.Controls;
using Avalonia.Media;

namespace Matrishka.App.Views;

/// <summary>
/// Common colour palette + helpers for the per-view StatusText TextBlock. Keeps every wizard
/// reporting in the same green/red/blue triad and avoids ad-hoc colour literals scattered
/// around the codebase.
/// </summary>
internal static class StatusDisplay
{
    public static readonly SolidColorBrush Success = new(Color.FromRgb(80, 170, 80));
    public static readonly SolidColorBrush Error   = new(Color.FromRgb(220, 70, 70));
    public static readonly SolidColorBrush Info    = new(Color.FromRgb(80, 130, 220));
    public static readonly SolidColorBrush Muted   = new(Color.FromArgb(180, 180, 180, 180));

    public static void Ok(TextBlock t, string text)    { t.Foreground = Success; t.Text = "✓  " + text; }
    public static void Err(TextBlock t, string text)   { t.Foreground = Error;   t.Text = "❌  " + text; }
    public static void Info_(TextBlock t, string text) { t.Foreground = Info;    t.Text = text; }
    public static void Clear(TextBlock t)              { t.Foreground = Muted;   t.Text = ""; }
}

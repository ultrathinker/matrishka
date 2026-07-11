using Avalonia.Controls;
using Avalonia.Interactivity;
using Matrishka.Core.V3;

namespace Matrishka.App.Views;

/// <summary>
/// Modal picker shown when a master password unlocks more than one secret.
///
/// Returns one of:
/// <list type="bullet">
/// <item><c>SelectedIndex</c> = 0..N-1 — user picked a specific secret;</item>
/// <item><c>SelectedIndex</c> = <see cref="ExtractAllSentinel"/> (-2) — user chose "Extract ALL"
///   (only available when <see cref="Populate"/> was called with <paramref name="allowAll"/> = true);</item>
/// <item><c>SelectedIndex</c> = -1 — cancelled.</item>
/// </list>
/// </summary>
public partial class SecretPickerDialog : Window
{
    /// <summary>Sentinel value returned via <see cref="SelectedIndex"/> when the user clicks "Extract ALL".</summary>
    public const int ExtractAllSentinel = SecretSelection.All;

    public int SelectedIndex { get; private set; } = -1;

    public SecretPickerDialog()
    {
        InitializeComponent();
        SecretsList.SelectionChanged += (_, _) => OkButton.IsEnabled = SecretsList.SelectedIndex >= 0;
        SecretsList.DoubleTapped += (_, _) => { if (SecretsList.SelectedIndex >= 0) OnOk(this, new RoutedEventArgs()); };
    }

    /// <summary>
    /// Fill the list. When <paramref name="allowAll"/> is true (Extract flow), an "Extract ALL"
    /// button is shown alongside OK/Cancel. Play flow passes false because you can only stream
    /// one secret at a time.
    /// </summary>
    public void Populate(IReadOnlyList<OpenedSecretV3> secrets, bool allowAll = false)
    {
        foreach (var s in secrets)
        {
            string label = string.IsNullOrEmpty(s.Label) ? "(unlabeled)" : s.Label;
            SecretsList.Items.Add($"{s.Index + 1}.  {label}    —  {FormatSize(s.SecretSize)}    [slot {s.SlotIndex}]");
        }
        if (secrets.Count > 0) SecretsList.SelectedIndex = 0;

        if (allowAll && secrets.Count > 1)
        {
            AllButton.IsVisible = true;
            HeaderText.Text = $"Master password ✓ — pick one OR extract all {secrets.Count}:";
        }
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        SelectedIndex = SecretsList.SelectedIndex;
        Close();
    }

    private void OnAll(object? sender, RoutedEventArgs e)
    {
        SelectedIndex = SecretSelection.All;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private static string FormatSize(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{b / (double)(1L << 10):F2} KB",
        _ => $"{b} B",
    };
}

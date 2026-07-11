using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Matrishka.Commands.V3;

namespace Matrishka.App.Views;

public partial class ScanView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }
    public string? PrefilledFolder { get; init; }

    private readonly ObservableCollection<string> _found = new();
    private CancellationTokenSource? _cts;

    private const string IdleLabel = "Start scan";
    private const string CancelLabel = "Cancel";

    public ScanView()
    {
        InitializeComponent();
        Header.BackClicked += (_, _) => Host?.Navigate(new LandingView());
        FoundList.ItemsSource = _found;

        Loaded += (_, _) =>
        {
            if (PrefilledFolder is not null) FolderText.Text = PrefilledFolder;
        };
    }

    private void OnToggleShow(object? sender, RoutedEventArgs e) =>
        PasswordBox.PasswordChar = ShowPassToggle.IsChecked == true ? '\0' : '●';

    private async void OnPickFolder(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a folder to scan",
            AllowMultiple = false,
        });
        if (dirs.Count == 0) return;
        string? local = dirs[0].TryGetLocalPath();
        if (local is null)
        {
            StatusDisplay.Err(StatusText, "This folder isn't on a local filesystem.");
            return;
        }
        FolderText.Text = local;
    }

    private async void OnScanClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            ActionButton.Content = "Cancelling…";
            ActionButton.IsEnabled = false;
            return;
        }

        if (string.IsNullOrEmpty(FolderText.Text) || !Directory.Exists(FolderText.Text))
        { StatusDisplay.Err(StatusText, "Please choose a valid folder."); return; }
        if (string.IsNullOrEmpty(PasswordBox.Text))
        { StatusDisplay.Err(StatusText, "Please enter the password."); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        ActionButton.Content = CancelLabel;
        ScanProgress.IsVisible = true;
        ScanProgress.Value = 0;
        StatusDisplay.Info_(StatusText, "Scanning…");
        _found.Clear();

        var progress = new Progress<ScanV3Progress>(p => Dispatcher.UIThread.Post(() =>
        {
            ScanProgress.Value = p.Total > 0 ? (double)p.Processed / p.Total : 0;
            StatusDisplay.Info_(StatusText, $"Scanning {p.Processed} / {p.Total} — found: {p.FoundCount}");
            if (p.JustFoundPath is not null)
                _found.Add(p.JustFoundMaster
                    ? $"✓  {p.JustFoundPath}    [master ✓ — {p.JustFoundSecretCount} secret(s)]"
                    : $"✓  {p.JustFoundPath}    [individual ✓]");
        }));

        try
        {
            await ScanV3Command.ExecuteAsync(new DirectoryInfo(FolderText.Text), PasswordBox.Text, progress, ct);
            if (_found.Count == 0) StatusDisplay.Ok(StatusText, "Done. No matrishka files found.");
            else StatusDisplay.Ok(StatusText, $"Done. Found {_found.Count} matrishka file(s).");
        }
        catch (OperationCanceledException) { StatusDisplay.Err(StatusText, $"Cancelled after {_found.Count} match(es)."); }
        catch (Exception ex) { StatusDisplay.Err(StatusText, ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            ScanProgress.IsVisible = false;
            ActionButton.IsEnabled = true;
            ActionButton.Content = IdleLabel;
        }
    }
}

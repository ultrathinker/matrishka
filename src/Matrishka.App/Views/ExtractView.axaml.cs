using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Matrishka.Commands.V3;
using Matrishka.Logging;
using Matrishka.Core.V3;

namespace Matrishka.App.Views;

public partial class ExtractView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }
    public string? PrefilledFile { get; init; }

    private string? _filePath;
    private string? _outputPath;
    private CancellationTokenSource? _cts;

    private const string IdleLabel = "Decrypt & save";
    private const string CancelLabel = "Cancel";

    public ExtractView()
    {
        InitializeComponent();
        Header.BackClicked += (_, _) => Host?.Navigate(new LandingView());

        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
        });
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var files = e.Data.GetFiles();
            if (files is null) return;
            foreach (var f in files)
            {
                var path = f.TryGetLocalPath();
                if (path is not null && File.Exists(path)) { SetFile(path); return; }
            }
        });

        Loaded += (_, _) =>
        {
            if (PrefilledFile is not null) SetFile(PrefilledFile);
        };
    }

    private void OnToggleShow(object? sender, RoutedEventArgs e) =>
        PasswordBox.PasswordChar = ShowPassToggle.IsChecked == true ? '\0' : '●';

    private void SetFile(string path)
    {
        _filePath = path;
        var info = new FileInfo(path);
        FileText.Text = $"🪆  {info.Name}    {FormatSize(info.Length)}";
        FileText.Opacity = 1.0;

        if (string.IsNullOrEmpty(OutputText.Text))
        {
            // Default suggestion uses the recovered_XXX_ pattern. ExtractV3Command will
            // regenerate the XXX token at write-time so a stale suggestion still picks a
            // fresh, collision-free name.
            var defaultOut = Matrishka.Core.FileNaming.UniqueRecoveredPath(
                info.DirectoryName ?? ".",
                Path.GetFileNameWithoutExtension(info.Name),
                info.Extension);
            OutputText.Text = defaultOut;
            _outputPath = defaultOut;
        }
    }

    private async void OnPickFile(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a matrishka file",
            AllowMultiple = false,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) SetFile(p);
    }

    private async void OnPickOutput(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the recovered video as…",
            SuggestedFileName = Path.GetFileName(OutputText.Text ?? "recovered.bin"),
        });
        if (file is not null && file.TryGetLocalPath() is { } p)
        {
            _outputPath = p;
            OutputText.Text = _outputPath;
        }
    }

    private async void OnExtractClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            ActionButton.Content = "Cancelling…";
            ActionButton.IsEnabled = false;
            return;
        }

        if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath))
        { StatusDisplay.Err(StatusText, "Please choose a matrishka file."); return; }
        if (string.IsNullOrEmpty(PasswordBox.Text))
        { StatusDisplay.Err(StatusText, "Please enter the password."); return; }
        var outPath = string.IsNullOrEmpty(OutputText.Text) ? _outputPath : OutputText.Text;
        if (string.IsNullOrEmpty(outPath))
        { StatusDisplay.Err(StatusText, "Please choose where to save the recovered video."); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        ActionButton.Content = CancelLabel;
        ExtractProgress.IsVisible = true;
        ExtractProgress.Value = 0;
        ResultPanel.IsVisible = false;
        ResultPanel.Children.Clear();
        StatusDisplay.Info_(StatusText, "Decrypting…");

        var progress = new Progress<double>(v => Dispatcher.UIThread.Post(() => ExtractProgress.Value = v));
        var written = new List<string>();

        try
        {
            var settings = Matrishka.Logging.AppSettings.Load();
            int exit = await ExtractV3Command.ExecuteAsync(
                new FileInfo(_filePath),
                outPath,
                PasswordBox.Text,
                onlyIndex: null,
                all: false,
                progress,
                ct,
                indexSelector: PickSecretAsync,
                recoveredPattern: settings.RecoveredPattern,
                // Synchronous add — ExtractV3Command calls this once per output file, serially;
                // wrapping in Dispatcher.UIThread.Post used to defer the add past the point
                // where the UI reads `written.Count`.
                onOutputWritten: p => written.Add(p));

            if (exit == 0)
            {
                StatusDisplay.Ok(StatusText, $"Done — {written.Count} file(s) extracted.");
                string destDir = Directory.Exists(outPath) ? outPath : (Path.GetDirectoryName(outPath) ?? ".");
                PopulateResultPanel(destDir, written);
            }
            else if (exit == 130) StatusDisplay.Err(StatusText, "Cancelled.");
            else StatusDisplay.Err(StatusText, $"Extract failed (exit {exit}).");
        }
        catch (OperationCanceledException)
        {
            StatusDisplay.Err(StatusText, "Cancelled.");
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
        }
        catch (Exception ex) { StatusDisplay.Err(StatusText, ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            ActionButton.Content = IdleLabel;
            ActionButton.IsEnabled = true;
            ExtractProgress.IsVisible = false;
        }
    }

    private async void OnRecoverCoverClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null) return;   // ignore while extract is running

        if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath))
        { StatusDisplay.Err(StatusText, "Please choose a matrishka file."); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        RecoverCoverButton.IsEnabled = false;
        ActionButton.IsEnabled = false;
        ExtractProgress.IsVisible = true;
        ExtractProgress.Value = 0;
        ResultPanel.IsVisible = false;
        ResultPanel.Children.Clear();
        StatusDisplay.Info_(StatusText, "Recovering original cover video…");

        var progress = new Progress<double>(v => Dispatcher.UIThread.Post(() => ExtractProgress.Value = v));
        string? outPath = null;

        try
        {
            var settings = Matrishka.Logging.AppSettings.Load();
            // Always write next to the matrishka, pattern-named — keeps the recovered cover out
            // of the way of any "Save as…" path the user typed for a real secret extract.
            string outDir = new FileInfo(_filePath).DirectoryName ?? ".";
            int exit = await RecoverCoverCommand.ExecuteAsync(
                new FileInfo(_filePath), outDir, progress, ct,
                recoveredPattern: settings.RecoveredPattern,
                onOutputWritten: p => outPath = p);

            if (exit == 0 && outPath is not null)
            {
                StatusDisplay.Ok(StatusText, "Cover recovered.");
                PopulateResultPanel(outDir, new List<string> { outPath });
            }
            else StatusDisplay.Err(StatusText, $"Recover-cover failed (exit {exit}).");
        }
        catch (Exception ex) { StatusDisplay.Err(StatusText, ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            ExtractProgress.IsVisible = false;
            RecoverCoverButton.IsEnabled = true;
            ActionButton.IsEnabled = true;
        }
    }

    private void PopulateResultPanel(string outFolder, List<string> filePaths)
    {
        ResultPanel.IsVisible = true;
        ResultPanel.Children.Clear();

        ResultPanel.Children.Add(MakeLink(
            $"📁  {outFolder}", "Open the output folder in your file manager",
            () => FileOpener.OpenInDefault(outFolder)));

        foreach (var p in filePaths)
            ResultPanel.Children.Add(MakeLink(
                $"   ↳ {Path.GetFileName(p)}", p,
                () => FileOpener.OpenInDefault(p)));
    }

    private static Avalonia.Controls.TextBlock MakeLink(string text, string tooltip, Action onClick)
    {
        var tb = new Avalonia.Controls.TextBlock
        {
            Text = text,
            Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(80, 150, 220)),
            TextDecorations = Avalonia.Media.TextDecorations.Underline,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            FontSize = 12,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            [ToolTip.TipProperty] = tooltip,
        };
        tb.Tapped += (_, _) => onClick();
        return tb;
    }

    private async Task<int> PickSecretAsync(IReadOnlyList<OpenedSecretV3> secrets)
    {
        var window = TopLevel.GetTopLevel(this) as Window;
        if (window is null) return SecretSelection.Cancelled;
        var dialog = new SecretPickerDialog();
        dialog.Populate(secrets, allowAll: true);   // Extract supports "Extract ALL"
        await dialog.ShowDialog(window);
        return dialog.SelectedIndex;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F2} KB",
        _ => $"{bytes} B",
    };
}

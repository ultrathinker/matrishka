using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Matrishka.Commands.V3;
using Matrishka.Logging;

namespace Matrishka.App.Views;

public partial class FilesRecoverView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }
    public string? PrefilledFile { get; init; }

    private string? _filePath;
    private CancellationTokenSource? _cts;

    private const string IdleLabel = "Recover files";
    private const string CancelLabel = "Cancel";

    public FilesRecoverView()
    {
        InitializeComponent();
        Header.BackClicked += (_, _) => Host?.Navigate(new LandingView());

        AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            var files = e.Data.GetFiles(); if (files is null) return;
            foreach (var f in files)
                if (f.TryGetLocalPath() is { } p && File.Exists(p)) { SetFile(p); return; }
        });

        Loaded += (_, _) =>
        {
            if (PrefilledFile is not null) SetFile(PrefilledFile);
        };
    }

    private void OnToggleShow(object? sender, RoutedEventArgs e) =>
        MasterBox.PasswordChar = ShowPassToggle.IsChecked == true ? '\0' : '●';

    private void SetFile(string path)
    {
        _filePath = path;
        var info = new FileInfo(path);
        FileText.Text = $"🪆  {info.Name}    {FormatSize(info.Length)}";
        FileText.Opacity = 1.0;
        if (string.IsNullOrEmpty(OutputFolderText.Text))
            OutputFolderText.Text = Path.Combine(info.DirectoryName ?? ".",
                Path.GetFileNameWithoutExtension(info.Name) + "_files");
    }

    private async void OnPickFile(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a matrishka file", AllowMultiple = false,
        });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } p) SetFile(p);
    }

    private async void OnPickOutputFolder(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Where to put the recovered files", AllowMultiple = false,
        });
        if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { } p) OutputFolderText.Text = p;
    }

    private async void OnRecoverClicked(object? sender, RoutedEventArgs e)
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
        if (string.IsNullOrEmpty(MasterBox.Text))
        { StatusDisplay.Err(StatusText, "Please enter the master password."); return; }
        if (string.IsNullOrWhiteSpace(OutputFolderText.Text))
        { StatusDisplay.Err(StatusText, "Please choose an output folder."); return; }

        string outDir = OutputFolderText.Text!;
        try { Directory.CreateDirectory(outDir); }
        catch (Exception ex) { StatusDisplay.Err(StatusText, $"Cannot create output folder: {ex.Message}"); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        ActionButton.Content = CancelLabel;
        RecoverProgress.IsVisible = true;
        RecoverProgress.Value = 0;
        ResultPanel.IsVisible = false;
        ResultPanel.Children.Clear();
        StatusDisplay.Info_(StatusText, "Recovering files…");

        var progress = new Progress<double>(v => Dispatcher.UIThread.Post(() => RecoverProgress.Value = v));
        var written = new List<string>();

        try
        {
            var settings = AppSettings.Load();
            int exit = await RecoverFilesCommand.ExecuteAsync(
                new FileInfo(_filePath!), MasterBox.Text!, new DirectoryInfo(outDir),
                progress, ct,
                recoveredPattern: settings.RecoveredPattern,
                onOutputWritten: p => written.Add(p));

            if (exit == 0)
            {
                StatusDisplay.Ok(StatusText, $"Done — {written.Count} file(s) recovered.");
                PopulateResultPanel(outDir, written);
            }
            else StatusDisplay.Err(StatusText, $"Recover failed (exit {exit}).");
        }
        catch (OperationCanceledException) { StatusDisplay.Err(StatusText, "Cancelled."); }
        catch (Exception ex) { StatusDisplay.Err(StatusText, ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            ActionButton.Content = IdleLabel;
            ActionButton.IsEnabled = true;
            RecoverProgress.IsVisible = false;
        }
    }

    private void PopulateResultPanel(string outFolder, List<string> filePaths)
    {
        ResultPanel.IsVisible = true;
        ResultPanel.Children.Clear();
        ResultPanel.Children.Add(MakeLink(
            $"📁  {outFolder}", "Open the output folder",
            () => FileOpener.OpenInDefault(outFolder)));
        foreach (var p in filePaths)
            ResultPanel.Children.Add(MakeLink(
                $"   ↳ {Path.GetFileName(p)}", p,
                () => FileOpener.OpenInDefault(p)));
    }

    private static TextBlock MakeLink(string text, string tooltip, Action onClick)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(80, 150, 220)),
            TextDecorations = TextDecorations.Underline,
            Cursor = new Cursor(StandardCursorType.Hand),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            [ToolTip.TipProperty] = tooltip,
        };
        tb.Tapped += (_, _) => onClick();
        return tb;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F2} KB",
        _ => $"{bytes} B",
    };
}

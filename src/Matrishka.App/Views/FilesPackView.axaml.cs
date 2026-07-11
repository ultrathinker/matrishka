using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Matrishka.Commands.V3;
using Matrishka.Core;
using Matrishka.Core.V3;
using Matrishka.Logging;

namespace Matrishka.App.Views;

public partial class FilesPackView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }

    /// <summary>Pre-fill the file list from a drop on the landing tile.</summary>
    public IReadOnlyList<string>? PrefilledFiles { get; init; }

    private readonly List<string> _files = new();
    private string? _coverPath;
    private CancellationTokenSource? _cts;
    private AppSettings _settings = new();

    private const string IdleLabel = "Hide files";
    private const string CancelLabel = "Cancel";

    public FilesPackView()
    {
        InitializeComponent();
        Header.BackClicked += (_, _) => Host?.Navigate(new LandingView());

        FilesDropHost.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        FilesDropHost.AddHandler(DragDrop.DropEvent, OnDropFiles);
        CoverDropHost.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        CoverDropHost.AddHandler(DragDrop.DropEvent, OnDropCover);

        Loaded += (_, _) =>
        {
            _settings = AppSettings.Load();
            PatternHint.Text = "Output name follows the pattern in Settings → Output filename patterns. " +
                $"Currently: {_settings.EncodedPattern}";
            if (PrefilledFiles is { Count: > 0 } pre) AddFiles(pre);
        };
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDropFiles(object? sender, DragEventArgs e)
    {
        var dropped = e.Data.GetFiles();
        if (dropped is null) return;
        var paths = dropped.Select(f => f.TryGetLocalPath())
            .Where(p => p is not null && File.Exists(p)).Select(p => p!).ToList();
        AddFiles(paths);
    }

    private void OnDropCover(object? sender, DragEventArgs e)
    {
        var dropped = e.Data.GetFiles();
        if (dropped is null) return;
        var first = dropped.FirstOrDefault(f => f.TryGetLocalPath() is { } p && File.Exists(p));
        if (first is null) return;
        SetCover(first.TryGetLocalPath()!);
    }

    private void OnToggleShow(object? sender, RoutedEventArgs e) =>
        MasterBox.PasswordChar = ShowPassToggle.IsChecked == true ? '\0' : '●';

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Pick files to hide",
            AllowMultiple = true,
        });
        AddFiles(picked.Select(f => f.TryGetLocalPath())
            .Where(p => p is not null && File.Exists(p)).Select(p => p!).ToList());
    }

    private async void OnPickCover(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Pick a cover video",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Video files")
            {
                Patterns = ["*.mp4", "*.mov", "*.m4v", "*.3gp", "*.3g2", "*.mkv", "*.webm", "*.avi"]
            }],
        });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } p) SetCover(p);
    }

    private async void OnPickOutputFolder(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Pick output folder",
            AllowMultiple = false,
        });
        if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { } p) OutputFolderText.Text = p;
    }

    private void AddFiles(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            if (_files.Contains(p, StringComparer.OrdinalIgnoreCase)) continue;
            if (_files.Count >= MatrishkaFormatV3.MaxSlotsPadded - 1)   // leave room: master uses TOC, but slots store payloads
            {
                StatusDisplay.Err(StatusText, $"Max {MatrishkaFormatV3.MaxSlotsPadded - 1} files per matrishka. Drop fewer or split into multiple packs.");
                return;
            }
            _files.Add(p);
        }
        RefreshFilesList();
        StatusDisplay.Clear(StatusText);
    }

    private void RemoveFile(string path)
    {
        _files.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        RefreshFilesList();
    }

    private void RefreshFilesList()
    {
        FilesHost.Children.Clear();
        foreach (var path in _files)
        {
            var info = new FileInfo(path);
            // v0.3 TOC labels are effectively unlimited (the on-disk format uses a 4-byte length
            // field per TLV); we don't validate or warn here. Display in default theme colour.
            var label = new TextBlock
            {
                Text = $"   {info.Name}    {FormatSize(info.Length)}",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var remove = new Button
            {
                Content = "✕",
                Width = 24, Height = 24, Padding = new Thickness(0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromRgb(180, 60, 60)),
                [ToolTip.TipProperty] = "Remove this file",
            };
            string capturePath = path;
            remove.Click += (_, _) => RemoveFile(capturePath);

            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(label);
            FilesHost.Children.Add(row);
        }
    }

    private void SetCover(string path)
    {
        _coverPath = path;
        var info = new FileInfo(path);
        CoverText.Text = $"🎬  {info.Name}    {FormatSize(info.Length)}";
        CoverText.Opacity = 1.0;
        CoverFullText.Text = info.FullName;
    }

    private async void OnHideClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            ActionButton.Content = "Cancelling…";
            ActionButton.IsEnabled = false;
            return;
        }

        if (_files.Count == 0) { StatusDisplay.Err(StatusText, "Please add at least one file."); return; }
        if (string.IsNullOrEmpty(_coverPath) || !File.Exists(_coverPath))
        { StatusDisplay.Err(StatusText, "Please pick a cover video."); return; }
        if (string.IsNullOrEmpty(MasterBox.Text))
        { StatusDisplay.Err(StatusText, "Please enter a master password."); return; }

        // v0.3 has no practical limit on TOC label length (4-byte length field per TLV record).
        string outFolder = string.IsNullOrWhiteSpace(OutputFolderText.Text)
            ? (Path.GetDirectoryName(_coverPath) ?? ".")
            : OutputFolderText.Text!;
        try { Directory.CreateDirectory(outFolder); }
        catch (Exception ex) { StatusDisplay.Err(StatusText, $"Cannot create output folder: {ex.Message}"); return; }

        if (!KdfParams.TryParseStrength(_settings.KdfStrength ?? "normal", out var kdf))
            kdf = KdfParams.Normal;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        ActionButton.Content = CancelLabel;
        PackProgress.IsVisible = true;
        PackProgress.Value = 0;
        ResultPanel.IsVisible = false;
        ResultPanel.Children.Clear();
        StatusDisplay.Info_(StatusText, $"Hiding {_files.Count} file(s) into cover…");

        var progress = new Progress<double>(v => Dispatcher.UIThread.Post(() => PackProgress.Value = v));

        // Each file gets a random per-slot password (discarded — only master matters here).
        // Label = original filename, which RecoverFilesCommand reads to restore the name.
        var specs = new List<SecretSpec>(_files.Count);
        SecureBuffer? masterBuf = null;
        string? writtenPath = null;
        try
        {
            foreach (var f in _files)
            {
                var slotPw = new SecureBuffer(RandomNumberGenerator.GetBytes(32));
                specs.Add(new SecretSpec(new FileInfo(f), slotPw, Path.GetFileName(f)));
            }
            masterBuf = new SecureBuffer(Encoding.UTF8.GetBytes(MasterBox.Text!));

            string outputPath = FileNaming.UniquePathFromPattern(
                outFolder, _settings.EncodedPattern,
                Path.GetFileNameWithoutExtension(_coverPath!), Path.GetExtension(_coverPath!));

            int exit = await PackV3Command.ExecuteAsync(
                new FileInfo(_coverPath!), specs, masterBuf,
                new FileInfo(outputPath), kdf, progress, ct,
                onOutputWritten: p => writtenPath = p);

            if (exit == 0 && writtenPath is not null)
            {
                StatusDisplay.Ok(StatusText, $"Done — {_files.Count} file(s) packed into one matrishka.");
                ResultPanel.IsVisible = true;
                ResultPanel.Children.Clear();
                ResultPanel.Children.Add(MakeLink(
                    $"📁  {outFolder}", "Open the output folder",
                    () => FileOpener.OpenInDefault(outFolder)));
                ResultPanel.Children.Add(MakeLink(
                    $"   ↳ {Path.GetFileName(writtenPath)}", writtenPath,
                    () => FileOpener.OpenInDefault(writtenPath)));
            }
            else StatusDisplay.Err(StatusText, $"Pack failed (exit {exit}).");
        }
        catch (OperationCanceledException) { StatusDisplay.Err(StatusText, "Cancelled."); }
        catch (Exception ex) { StatusDisplay.Err(StatusText, ex.Message); }
        finally
        {
            foreach (var s in specs) s.Dispose();
            masterBuf?.Dispose();
            _cts.Dispose();
            _cts = null;
            ActionButton.Content = IdleLabel;
            ActionButton.IsEnabled = true;
            PackProgress.IsVisible = false;
        }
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

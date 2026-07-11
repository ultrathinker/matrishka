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

public partial class PackView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }

    /// <summary>
    /// Pre-fill the Secrets column with one or more files (used when the user drops files onto
    /// the Hide card on the landing screen). The first path fills the initial empty row that the
    /// view always starts with; any remaining paths are inserted as new rows at the top.
    /// </summary>
    public IReadOnlyList<string>? PrefilledSecrets { get; init; }

    private string? _outputFolder;
    private CancellationTokenSource? _cts;
    private AppSettings _settings = new();
    private int _nextSecretLabelNumber = 1;   // monotonic — never collides even after reorder/remove

    private readonly List<CoverRow> _coverRows = new();
    private readonly List<SecretRow> _secretRows = new();
    private readonly List<Border> _coverFakes = new();   // visual-only "→ last cover ↑" placeholders

    private const string IdleLabel = "Hide secrets";
    private const string CancelLabel = "Cancel";

    public PackView()
    {
        InitializeComponent();
        Header.BackClicked += (_, _) => Host?.Navigate(new LandingView());

        // Per-list drag-drop: the side under the cursor decides which list a dropped file joins.
        SecretsDropHost.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        CoversDropHost.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        SecretsDropHost.AddHandler(DragDrop.DropEvent, (_, e) => HandleDrop(e, intoSecrets: true));
        CoversDropHost.AddHandler(DragDrop.DropEvent, (_, e) => HandleDrop(e, intoSecrets: false));

        Loaded += (_, _) =>
        {
            _settings = AppSettings.Load();
            PatternHint.Text = "Output names follow the pattern in Settings → Output filename patterns. " +
                $"Currently: {_settings.EncodedPattern}";

            if (_coverRows.Count == 0) AddCoverRow();
            if (_secretRows.Count == 0) AddSecretRow();
            if (PrefilledSecrets is { Count: > 0 } pre)
                IngestSecretFiles(pre, fillFirstRow: _secretRows[0]);
            RefreshArrowsAndFakes();
        };
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;

    private void HandleDrop(DragEventArgs e, bool intoSecrets)
    {
        var files = e.Data.GetFiles();
        if (files is null) return;

        var paths = files.Select(f => f.TryGetLocalPath())
            .Where(p => p is not null && File.Exists(p))
            .Select(p => p!)
            .ToList();

        if (intoSecrets) IngestSecretFiles(paths, fillFirstRow: null);
        else IngestCoverFiles(paths, fillFirstRow: null);
    }

    /// <summary>
    /// Place a list of paths into the Secrets list. The first file goes into
    /// <paramref name="fillFirstRow"/> if given (replacing whatever's there), or into the topmost
    /// empty row if it exists. Remaining paths create fresh rows inserted at the TOP of the list.
    /// </summary>
    internal void IngestSecretFiles(IReadOnlyList<string> paths, SecretRow? fillFirstRow)
    {
        if (paths.Count == 0) return;

        int idx = 0;
        if (fillFirstRow is not null)
        {
            fillFirstRow.SetFile(paths[idx++]);
        }
        else
        {
            var firstEmpty = _secretRows.FirstOrDefault(s => s.SecretPath is null);
            if (firstEmpty is not null) firstEmpty.SetFile(paths[idx++]);
        }

        for (; idx < paths.Count; idx++) AddSecretRowAtTop(paths[idx]);
    }

    /// <summary>Cover equivalent of <see cref="IngestSecretFiles"/>.</summary>
    internal void IngestCoverFiles(IReadOnlyList<string> paths, CoverRow? fillFirstRow)
    {
        if (paths.Count == 0) return;

        int idx = 0;
        if (fillFirstRow is not null)
        {
            fillFirstRow.SetFile(paths[idx++]);
        }
        else
        {
            var firstEmpty = _coverRows.FirstOrDefault(c => c.CoverPath is null);
            if (firstEmpty is not null) firstEmpty.SetFile(paths[idx++]);
        }

        for (; idx < paths.Count; idx++) AddCoverRowAtTop(paths[idx]);
    }

    // ─── Cover list ──────────────────────────────────────────────────────────

    private void OnAddCoverRow(object? sender, RoutedEventArgs e) => AddCoverRowAtTop(null);

    private CoverRow AddCoverRowAtTop(string? prefillPath)
    {
        var row = new CoverRow(this);
        if (prefillPath is not null) row.SetFile(prefillPath);
        _coverRows.Insert(0, row);
        CoversHost.Children.Insert(0, row.Container);
        RefreshReorderButtons();
        ValidateDuplicates();
        RefreshArrowsAndFakes();
        return row;
    }

    /// <summary>Bootstrap call: legacy entry that adds a single empty row (used at load time).</summary>
    private CoverRow AddCoverRow() => AddCoverRowAtTop(null);

    internal void RemoveOrClearCoverRow(CoverRow row)
    {
        if (_coverRows.Count <= 1) { row.ClearFile(); ValidateDuplicates(); return; }
        CoversHost.Children.Remove(row.Container);
        _coverRows.Remove(row);
        RefreshReorderButtons();
        ValidateDuplicates();
        RefreshArrowsAndFakes();
    }

    internal void MoveCoverRow(CoverRow row, int delta) => Move(row.Container, _coverRows, row, delta, CoversHost);

    // ─── Secret list ─────────────────────────────────────────────────────────

    private void OnAddSecretRow(object? sender, RoutedEventArgs e) => AddSecretRowAtTop(null);

    private SecretRow? AddSecretRowAtTop(string? prefillPath)
    {
        if (_secretRows.Count >= MatrishkaFormatV3.MaxSlotsPadded)
        {
            StatusDisplay.Err(StatusText, $"Max {MatrishkaFormatV3.MaxSlotsPadded} secrets per file.");
            return null;
        }
        var row = new SecretRow(this);
        // Use a monotonic counter so labels never collide even after the user removes / reorders
        // rows; the displayed default ("video-7") is what the user can edit if they want.
        row.SetDefaultLabel($"video-{_nextSecretLabelNumber++}");
        if (prefillPath is not null) row.SetFile(prefillPath);
        _secretRows.Insert(0, row);
        SecretsHost.Children.Insert(0, row.Container);
        RefreshReorderButtons();
        ValidateDuplicates();
        RefreshArrowsAndFakes();
        return row;
    }

    /// <summary>Bootstrap call: legacy entry that adds a single empty row (used at load time).</summary>
    private SecretRow? AddSecretRow() => AddSecretRowAtTop(null);

    internal void RemoveOrClearSecretRow(SecretRow row)
    {
        if (_secretRows.Count <= 1) { row.ClearFile(); ValidateDuplicates(); return; }
        SecretsHost.Children.Remove(row.Container);
        _secretRows.Remove(row);
        RefreshReorderButtons();
        ValidateDuplicates();
        RefreshArrowsAndFakes();
    }

    internal void MoveSecretRow(SecretRow row, int delta) => Move(row.Container, _secretRows, row, delta, SecretsHost);

    private void Move<T>(Control container, List<T> list, T row, int delta, StackPanel host) where T : class
    {
        int idx = list.IndexOf(row);
        int newIdx = idx + delta;
        if (newIdx < 0 || newIdx >= list.Count) return;
        list.RemoveAt(idx);
        list.Insert(newIdx, row);
        host.Children.RemoveAt(idx);
        host.Children.Insert(newIdx, container);
        RefreshReorderButtons();
    }

    private void RefreshReorderButtons()
    {
        for (int i = 0; i < _coverRows.Count; i++) _coverRows[i].UpdateReorderButtons(i, _coverRows.Count);
        for (int i = 0; i < _secretRows.Count; i++) _secretRows[i].UpdateReorderButtons(i, _secretRows.Count);
    }

    /// <summary>
    /// Sync two visual-only structures against the current secret/cover counts:
    ///
    /// 1. ArrowsHost — one "→" cell per secret row (aligned vertically with cards thanks to
    ///    matching MinHeight + Spacing). Tells the user "this secret flows into the cover on
    ///    the right at the same vertical position".
    ///
    /// 2. CoverFakes — placeholder cards appended to the bottom of CoversHost when there are
    ///    MORE secrets than covers. Each fake reads "↑ Will go into the last cover" and is
    ///    aligned with the trailing secrets (which all collapse into the last real cover, per
    ///    BatchPackCommand.Plan).
    /// </summary>
    private void RefreshArrowsAndFakes()
    {
        // ── Arrows: one per secret row, matching height ──────────────────────
        int wantArrows = _secretRows.Count;
        while (ArrowsHost.Children.Count < wantArrows) ArrowsHost.Children.Add(MakeArrowCell());
        while (ArrowsHost.Children.Count > wantArrows) ArrowsHost.Children.RemoveAt(ArrowsHost.Children.Count - 1);

        // ── Fakes: only when secrets > covers ────────────────────────────────
        foreach (var f in _coverFakes) CoversHost.Children.Remove(f);
        _coverFakes.Clear();

        int needFakes = Math.Max(0, _secretRows.Count - _coverRows.Count);
        for (int i = 0; i < needFakes; i++)
        {
            var fake = MakeFakeCoverCard();
            _coverFakes.Add(fake);
            CoversHost.Children.Add(fake);
        }
    }

    private static Border MakeArrowCell() => new()
    {
        MinHeight = 150,
        Child = new TextBlock
        {
            Text = "→",
            FontSize = 22,
            Opacity = 0.45,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static Border MakeFakeCoverCard() => new()
    {
        Padding = new Thickness(10),
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        MinHeight = 150,
        Background = new SolidColorBrush(Color.FromArgb(10, 128, 128, 128)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128)),
        Child = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = "↑",
                    FontSize = 26,
                    Opacity = 0.55,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                new TextBlock
                {
                    Text = "Will be hidden inside the last cover above",
                    FontSize = 11,
                    Opacity = 0.55,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 0),
                    MaxWidth = 220,
                },
            },
        },
    };

    /// <summary>
    /// A given file path may appear at most once across both lists (covers and secrets combined).
    /// Highlights every duplicate row in red and writes a brief message to <see cref="StatusText"/>.
    /// </summary>
    internal void ValidateDuplicates()
    {
        var seen = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase);
        void Track(string? path, object row)
        {
            if (string.IsNullOrEmpty(path)) return;
            string key = Path.GetFullPath(path);
            if (!seen.TryGetValue(key, out var rows)) { rows = new(); seen[key] = rows; }
            rows.Add(row);
        }
        foreach (var r in _coverRows) Track(r.CoverPath, r);
        foreach (var r in _secretRows) Track(r.SecretPath, r);

        bool anyDupe = false;
        foreach (var r in _coverRows) r.SetDuplicate(false);
        foreach (var r in _secretRows) r.SetDuplicate(false);
        foreach (var (path, rows) in seen)
        {
            if (rows.Count <= 1) continue;
            anyDupe = true;
            foreach (var o in rows)
            {
                if (o is CoverRow c) c.SetDuplicate(true);
                else if (o is SecretRow s) s.SetDuplicate(true);
            }
        }

        if (anyDupe) StatusDisplay.Err(StatusText, "Duplicate file detected — remove the highlighted row(s). Each file may appear at most once across both lists.");
        else StatusDisplay.Clear(StatusText);
    }

    // ─── Misc UI handlers ────────────────────────────────────────────────────

    private async void OnPickOutputFolder(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var dirs = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Pick output folder for all packed files",
            AllowMultiple = false,
        });
        if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { } p)
        {
            _outputFolder = p;
            OutputFolderText.Text = p;
        }
    }

    private void OnMasterToggled(object? sender, RoutedEventArgs e)
    {
        bool on = UseMasterCheck.IsChecked == true;
        MasterRow.IsEnabled = on;
        if (!on) MasterBox.Text = "";
    }

    private void OnToggleShowMaster(object? sender, RoutedEventArgs e) =>
        MasterBox.PasswordChar = ShowMasterToggle.IsChecked == true ? '\0' : '●';

    // ─── Pack ────────────────────────────────────────────────────────────────

    private async void OnPackClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            ActionButton.Content = "Cancelling…";
            ActionButton.IsEnabled = false;
            return;
        }

        ValidateDuplicates();
        if (_coverRows.Any(r => r.IsDuplicate) || _secretRows.Any(r => r.IsDuplicate))
        { StatusDisplay.Err(StatusText, "Resolve duplicate files before packing."); return; }

        var readyCovers = _coverRows.Where(r => r.CoverPath is not null && File.Exists(r.CoverPath)).ToList();
        if (readyCovers.Count == 0) { StatusDisplay.Err(StatusText, "Please add at least one cover video."); return; }

        var readySecrets = _secretRows.Where(r => r.SecretPath is not null && File.Exists(r.SecretPath)).ToList();
        if (readySecrets.Count == 0) { StatusDisplay.Err(StatusText, "Please add at least one secret."); return; }

        foreach (var r in readySecrets)
            if (string.IsNullOrEmpty(r.Password))
            { StatusDisplay.Err(StatusText, $"Password missing for: {Path.GetFileName(r.SecretPath)}"); return; }

        bool useMaster = UseMasterCheck.IsChecked == true;
        if (useMaster && string.IsNullOrEmpty(MasterBox.Text))
        { StatusDisplay.Err(StatusText, "Please enter the master password (or uncheck)."); return; }

        string outFolder = string.IsNullOrWhiteSpace(OutputFolderText.Text)
            ? (_outputFolder ?? Path.GetDirectoryName(readyCovers[0].CoverPath!) ?? ".")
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

        int outputCount = Math.Min(readyCovers.Count, readySecrets.Count);
        StatusDisplay.Info_(StatusText, readyCovers.Count > readySecrets.Count
            ? $"Hiding {readySecrets.Count} secret(s) into {outputCount} cover(s); {readyCovers.Count - outputCount} unused…"
            : $"Hiding {readySecrets.Count} secret(s) into {outputCount} cover(s)…");

        var progress = new Progress<double>(v => Dispatcher.UIThread.Post(() => PackProgress.Value = v));

        var specs = new List<SecretSpec>(readySecrets.Count);
        SecureBuffer? masterBuf = null;
        var writtenPaths = new List<string>();
        try
        {
            foreach (var r in readySecrets)
            {
                var pw = new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(r.Password!));
                specs.Add(new SecretSpec(new FileInfo(r.SecretPath!), pw, r.Label ?? ""));
            }
            if (useMaster) masterBuf = new SecureBuffer(System.Text.Encoding.UTF8.GetBytes(MasterBox.Text!));

            var covers = readyCovers.Select(r => new FileInfo(r.CoverPath!)).ToList();
            int exit = await BatchPackCommand.ExecuteAsync(
                covers, specs, masterBuf,
                new DirectoryInfo(outFolder), kdf, progress, ct,
                encodedPattern: _settings.EncodedPattern,
                // Synchronous add — BatchPackCommand calls this serially from one PackV3Command
                // at a time, no concurrency. Routing through Dispatcher.UIThread.Post used to
                // queue the adds AFTER OnPackClicked already read the empty list, so only the
                // first (Console-write-flushed?) callback ever landed in time.
                onOutputWritten: p => writtenPaths.Add(p));

            if (exit == 0)
            {
                StatusDisplay.Ok(StatusText, $"Done — {writtenPaths.Count} packed file(s).");
                PopulateResultPanel(outFolder, writtenPaths);
            }
            else
            {
                StatusDisplay.Err(StatusText, $"Batch pack failed (exit {exit}).");
            }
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

    /// <summary>
    /// Fills <see cref="ResultPanel"/> with one clickable line for the output folder + one
    /// clickable line per packed file. Clicking the folder opens it in the OS file manager;
    /// clicking a file opens it in the default app.
    /// </summary>
    private void PopulateResultPanel(string outFolder, List<string> filePaths)
    {
        ResultPanel.IsVisible = true;
        ResultPanel.Children.Clear();

        ResultPanel.Children.Add(MakeLink(
            $"📁  {outFolder}",
            "Open the output folder in your file manager",
            () => FileOpener.OpenInDefault(outFolder)));

        foreach (var p in filePaths)
        {
            ResultPanel.Children.Add(MakeLink(
                $"   ↳ {Path.GetFileName(p)}",
                p,
                () => FileOpener.OpenInDefault(p)));
        }
    }

    private static TextBlock MakeLink(string text, string tooltip, Action onClick)
    {
        var tb = new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(80, 150, 220)),
            TextDecorations = Avalonia.Media.TextDecorations.Underline,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            FontSize = 12,
            TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
            TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            [ToolTip.TipProperty] = tooltip,
        };
        tb.Tapped += (_, _) => onClick();
        return tb;
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F2} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):F2} KB",
        _ => $"{bytes} B",
    };

    /// <summary>
    /// Shared card chrome for both Cover and Secret rows. The MinHeight matches the natural
    /// height of a fully-laid-out Secret row (file row + full path + password + label) so cover
    /// rows on the right line up horizontally with their paired secret rows on the left —
    /// makes the 1:1 mapping visually obvious.
    /// </summary>
    internal static Border BuildCardContainer(Control inner) => new()
    {
        Padding = new Thickness(10),
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        MinHeight = 150,
        Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
        BorderBrush = new SolidColorBrush(Color.FromArgb(80, 128, 128, 128)),
        Child = inner,
    };

    /// <summary>▲ ▼ ✕ icon buttons, square 24×24 with centred content.</summary>
    internal static (Button up, Button down, Button remove, Border host) BuildReorderCluster()
    {
        var up = MakeIconButton("▲", "Move up");
        var down = MakeIconButton("▼", "Move down");
        var remove = MakeIconButton("✕", "Remove (or clear file if this is the last row)");
        remove.Foreground = new SolidColorBrush(Color.FromRgb(180, 60, 60));

        var inner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        inner.Children.Add(up);
        inner.Children.Add(down);
        inner.Children.Add(remove);

        var host = new Border
        {
            Child = inner,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromArgb(15, 128, 128, 128)),
        };
        return (up, down, remove, host);
    }

    /// <summary>Square 24×24 icon button — used for ▲ ▼ ✕ AND the "…" Browse buttons.</summary>
    internal static Button MakeIconButton(string content, string tooltip) => new()
    {
        Content = content,
        FontSize = 11,
        Width = 24,
        Height = 24,
        Padding = new Thickness(0),
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        [ToolTip.TipProperty] = tooltip,
    };
}

// ─── CoverRow ───────────────────────────────────────────────────────────────

internal sealed class CoverRow
{
    public Border Container { get; }
    private readonly PackView _parent;
    private readonly TextBlock _fileLabelInline;
    private readonly TextBlock _fileLabelFull;
    private readonly Button _upBtn, _downBtn;
    private readonly SolidColorBrush _normalBorder = new(Color.FromArgb(80, 128, 128, 128));
    private readonly SolidColorBrush _dupeBorder = new(Color.FromRgb(220, 70, 70));

    public string? CoverPath { get; private set; }
    public bool IsDuplicate { get; private set; }

    public CoverRow(PackView parent)
    {
        _parent = parent;

        _fileLabelInline = new TextBlock
        {
            Text = "—", Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var browse = PackView.MakeIconButton("…", "Pick a cover video");
        browse.Click += async (_, _) => await PickFile();

        var (up, down, remove, btnHost) = PackView.BuildReorderCluster();
        _upBtn = up; _downBtn = down;
        up.Click += (_, _) => _parent.MoveCoverRow(this, -1);
        down.Click += (_, _) => _parent.MoveCoverRow(this, +1);
        remove.Click += (_, _) => _parent.RemoveOrClearCoverRow(this);

        var topRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(btnHost, Dock.Right);
        DockPanel.SetDock(browse, Dock.Right);
        topRow.Children.Add(btnHost);
        topRow.Children.Add(browse);
        topRow.Children.Add(_fileLabelInline);

        _fileLabelFull = new TextBlock
        {
            FontSize = 10, Opacity = 0.55, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };

        var stack = new StackPanel();
        stack.Children.Add(topRow);
        stack.Children.Add(_fileLabelFull);

        Container = PackView.BuildCardContainer(stack);
    }

    public void SetFile(string path)
    {
        CoverPath = path;
        var info = new FileInfo(path);
        _fileLabelInline.Text = $"🎬  {info.Name}    {PackView.FormatSize(info.Length)}";
        _fileLabelInline.Opacity = 1.0;
        _fileLabelFull.Text = info.FullName;
        _parent.ValidateDuplicates();
    }

    public void ClearFile()
    {
        CoverPath = null;
        _fileLabelInline.Text = "—";
        _fileLabelInline.Opacity = 0.6;
        _fileLabelFull.Text = "";
    }

    public void SetDuplicate(bool isDupe)
    {
        IsDuplicate = isDupe;
        Container.BorderBrush = isDupe ? _dupeBorder : _normalBorder;
        Container.BorderThickness = isDupe ? new Thickness(2) : new Thickness(1);
    }

    public void UpdateReorderButtons(int idx, int total)
    {
        _upBtn.IsEnabled = idx > 0;
        _downBtn.IsEnabled = idx < total - 1;
    }

    private async Task PickFile()
    {
        var top = TopLevel.GetTopLevel(Container);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose cover video(s)",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Video files")
            {
                Patterns = ["*.mp4", "*.mov", "*.m4v", "*.3gp", "*.3g2", "*.mkv", "*.webm", "*.avi"]
            }],
        });
        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => p is not null && File.Exists(p))
            .Select(p => p!)
            .ToList();
        _parent.IngestCoverFiles(paths, fillFirstRow: this);
    }
}

// ─── SecretRow ───────────────────────────────────────────────────────────────

internal sealed class SecretRow
{
    public Border Container { get; }
    private readonly PackView _parent;
    private readonly TextBlock _fileLabelInline;
    private readonly TextBlock _fileLabelFull;
    private readonly TextBox _passwordBox;
    private readonly TextBox _labelBox;
    private readonly ToggleButton _showPass;
    private readonly Button _upBtn, _downBtn;
    private readonly SolidColorBrush _normalBorder = new(Color.FromArgb(80, 128, 128, 128));
    private readonly SolidColorBrush _dupeBorder = new(Color.FromRgb(220, 70, 70));
    private bool _labelEditedByUser;

    public string? SecretPath { get; private set; }
    public string? Password => _passwordBox.Text;
    public string? Label => _labelBox.Text;
    public bool IsDuplicate { get; private set; }

    public SecretRow(PackView parent)
    {
        _parent = parent;

        _fileLabelInline = new TextBlock
        {
            Text = "—", Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var browse = PackView.MakeIconButton("…", "Pick a secret file");
        browse.Click += async (_, _) => await PickFile();

        var (up, down, remove, btnHost) = PackView.BuildReorderCluster();
        _upBtn = up; _downBtn = down;
        up.Click += (_, _) => _parent.MoveSecretRow(this, -1);
        down.Click += (_, _) => _parent.MoveSecretRow(this, +1);
        remove.Click += (_, _) => _parent.RemoveOrClearSecretRow(this);

        var topRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(btnHost, Dock.Right);
        DockPanel.SetDock(browse, Dock.Right);
        topRow.Children.Add(btnHost);
        topRow.Children.Add(browse);
        topRow.Children.Add(_fileLabelInline);

        _fileLabelFull = new TextBlock
        {
            FontSize = 10, Opacity = 0.55, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };

        _passwordBox = new TextBox { PasswordChar = '●', Watermark = "Password" };
        _showPass = new ToggleButton
        {
            Content = "👁", Width = 36, Height = 32,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _showPass.IsCheckedChanged += (_, _) => _passwordBox.PasswordChar = _showPass.IsChecked == true ? '\0' : '●';

        var pwRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(_showPass, Dock.Right);
        pwRow.Children.Add(_showPass);
        pwRow.Children.Add(_passwordBox);

        _labelBox = new TextBox { Watermark = "Label", Margin = new Thickness(0, 6, 0, 0) };
        _labelBox.TextChanged += (_, _) => _labelEditedByUser = !string.IsNullOrEmpty(_labelBox.Text);

        var stack = new StackPanel();
        stack.Children.Add(topRow);
        stack.Children.Add(_fileLabelFull);
        stack.Children.Add(pwRow);
        stack.Children.Add(_labelBox);

        Container = PackView.BuildCardContainer(stack);
    }

    public void SetFile(string path)
    {
        SecretPath = path;
        var info = new FileInfo(path);
        _fileLabelInline.Text = $"🔒  {info.Name}    {PackView.FormatSize(info.Length)}";
        _fileLabelInline.Opacity = 1.0;
        _fileLabelFull.Text = info.FullName;
        _parent.ValidateDuplicates();
    }

    public void ClearFile()
    {
        SecretPath = null;
        _fileLabelInline.Text = "—";
        _fileLabelInline.Opacity = 0.6;
        _fileLabelFull.Text = "";
        _passwordBox.Text = "";
    }

    public void SetDefaultLabel(string label)
    {
        if (!_labelEditedByUser && string.IsNullOrEmpty(_labelBox.Text))
            _labelBox.Text = label;
    }

    public void SetDuplicate(bool isDupe)
    {
        IsDuplicate = isDupe;
        Container.BorderBrush = isDupe ? _dupeBorder : _normalBorder;
        Container.BorderThickness = isDupe ? new Thickness(2) : new Thickness(1);
    }

    public void UpdateReorderButtons(int idx, int total)
    {
        _upBtn.IsEnabled = idx > 0;
        _downBtn.IsEnabled = idx < total - 1;
    }

    private async Task PickFile()
    {
        var top = TopLevel.GetTopLevel(Container);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose secret file(s) to hide",
            AllowMultiple = true,
        });
        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => p is not null && File.Exists(p))
            .Select(p => p!)
            .ToList();
        _parent.IngestSecretFiles(paths, fillFirstRow: this);
    }
}

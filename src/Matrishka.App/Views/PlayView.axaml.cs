using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Matrishka.Commands.V3;
using Matrishka.Core.V3;
using Matrishka.Player;

namespace Matrishka.App.Views;

public partial class PlayView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }
    public string? PrefilledFile { get; init; }

    private string? _filePath;
    private CancellationTokenSource? _cts;

    private const string IdleLabel = "Decrypt & play";
    private const string StopLabel = "Stop playback";

    public PlayView()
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
            DetectPlayer();
        };
    }

    private void DetectPlayer()
    {
        string? mpvPath = PlayerDetector.FindMpvPath();
        if (mpvPath is not null)
        {
            PlayerBox.Text = mpvPath;
            PlayerHint.Text = $"✓ Detected mpv at {mpvPath}";
        }
        else
        {
            PlayerBox.Text = "mpv";
            PlayerHint.Text = "⚠ " + PlayerDetector.MissingMpvHint;
        }
    }

    private void OnToggleShow(object? sender, RoutedEventArgs e) =>
        PasswordBox.PasswordChar = ShowPassToggle.IsChecked == true ? '\0' : '●';

    private void SetFile(string path)
    {
        _filePath = path;
        var info = new FileInfo(path);
        FileText.Text = $"🪆  {info.Name}    {FormatSize(info.Length)}";
        FileText.Opacity = 1.0;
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

    private async void OnPickPlayer(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a player executable",
            AllowMultiple = false,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            PlayerBox.Text = path;
            PlayerHint.Text = PlayerDetector.IsKnownCompatible(path)
                ? $"✓ Using {path}"
                : $"⚠ {Path.GetFileName(path)} may not support the --http-header-fields flag we use to pass " +
                  "the auth token securely. Only mpv and mpv.net are known to work.";
        }
    }

    private async void OnPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            ActionButton.Content = "Stopping…";
            ActionButton.IsEnabled = false;
            return;
        }

        if (string.IsNullOrEmpty(_filePath) || !File.Exists(_filePath))
        { StatusDisplay.Err(StatusText, "Please choose a matrishka file."); return; }
        if (string.IsNullOrEmpty(PasswordBox.Text))
        { StatusDisplay.Err(StatusText, "Please enter the password."); return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        ActionButton.Content = StopLabel;
        StatusDisplay.Info_(StatusText, "Decrypting key, launching player… (click Stop to abort)");

        try
        {
            int exit = await PlayV3Command.ExecuteAsync(
                new FileInfo(_filePath),
                PasswordBox.Text,
                onlyIndex: null,
                string.IsNullOrEmpty(PlayerBox.Text) ? "mpv" : PlayerBox.Text,
                ct,
                indexSelector: PickSecretAsync);

            if (exit == 0) StatusDisplay.Ok(StatusText, "Playback finished.");
            else StatusDisplay.Err(StatusText, $"Player exited with code {exit}.");
        }
        catch (OperationCanceledException) { StatusDisplay.Err(StatusText, "Cancelled (player killed)."); }
        catch (Exception ex) { StatusDisplay.Err(StatusText, ex.Message); }
        finally
        {
            _cts.Dispose();
            _cts = null;
            ActionButton.Content = IdleLabel;
            ActionButton.IsEnabled = true;
        }
    }

    private async Task<int> PickSecretAsync(IReadOnlyList<OpenedSecretV3> secrets)
    {
        var window = TopLevel.GetTopLevel(this) as Window;
        if (window is null) return -1;
        var dialog = new SecretPickerDialog();
        dialog.Populate(secrets);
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

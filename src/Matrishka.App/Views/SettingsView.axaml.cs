using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Matrishka.Core;
using Matrishka.Logging;

namespace Matrishka.App.Views;

public partial class SettingsView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }

    private AppSettings _settings;
    private bool _loading = true;

    public SettingsView()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        Header.BackClicked += (_, _) => Host?.Navigate(new LandingView());

        Loaded += (_, _) => Populate();
    }

    private void Populate()
    {
        _loading = true;
        LoggingToggle.IsChecked = _settings.LoggingEnabled;
        LogDirText.Text = _settings.LogDirectory ?? MatrishkaLog.DefaultLogDir();
        SettingsPathText.Text = AppSettings.SettingsPath;
        CurrentLogText.Text = MatrishkaLog.IsEnabled && MatrishkaLog.CurrentLogFilePath is not null
            ? $"This session is logging to:\n{MatrishkaLog.CurrentLogFilePath}"
            : "Logging is off for this session. Toggle on and restart to begin a new log file.";

        KdfCombo.SelectedIndex = _settings.KdfStrength?.ToLowerInvariant() switch
        {
            "fast" => 0,
            "paranoid" => 2,
            _ => 1,
        };

        EncodedPatternBox.Text = _settings.EncodedPattern;
        RecoveredPatternBox.Text = _settings.RecoveredPattern;
        UpdatePatternPreview();
        _loading = false;
    }

    private void OnLoggingToggled(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.LoggingEnabled = LoggingToggle.IsChecked == true;
        TrySave(_settings.LoggingEnabled
            ? "✓ Logging enabled. Restart the application for the new log file to be created."
            : "✓ Logging disabled. The current session will continue writing until restart.");
    }

    private void OnKdfChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.KdfStrength = KdfCombo.SelectedIndex switch
        {
            0 => "fast",
            2 => "paranoid",
            _ => "normal",
        };
        TrySave($"✓ KDF strength = {_settings.KdfStrength}.");
    }

    private void OnPatternLostFocus(object? sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool encOk = ValidatePattern(EncodedPatternBox.Text, out string encMsg);
        bool recOk = ValidatePattern(RecoveredPatternBox.Text, out string recMsg);

        if (!encOk || !recOk)
        { StatusDisplay.Err(StatusText, encOk ? recMsg : encMsg); return; }

        _settings.EncodedPattern = EncodedPatternBox.Text!.Trim();
        _settings.RecoveredPattern = RecoveredPatternBox.Text!.Trim();
        UpdatePatternPreview();
        TrySave("✓ Filename patterns saved.");
    }

    /// <summary>A pattern is valid if non-empty, contains <c>{xyz}</c> (so collisions can be resolved), and produces no invalid path chars.</summary>
    private static bool ValidatePattern(string? pattern, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(pattern)) { error = "Pattern is empty."; return false; }
        if (!pattern.Contains("{xyz}")) { error = "Pattern must include {xyz} so the app can avoid overwriting existing files."; return false; }
        string sample = FileNaming.Expand(pattern, "example", ".mp4", "abc");
        foreach (char c in Path.GetInvalidFileNameChars())
            if (sample.Contains(c)) { error = $"Pattern produces an invalid filename character: '{c}'"; return false; }
        return true;
    }

    private void UpdatePatternPreview()
    {
        string encSample = FileNaming.Expand(_settings.EncodedPattern, "vacation", ".mp4", "Aa1");
        string recSample = FileNaming.Expand(_settings.RecoveredPattern, "vacation", ".mp4", "Bb2");
        PatternPreview.Text = $"Preview:\n  Hide → {encSample}\n  Extract → {recSample}";
    }

    private void TrySave(string okMessage)
    {
        try { _settings.Save(); StatusDisplay.Ok(StatusText, okMessage); }
        catch (Exception ex) { StatusDisplay.Err(StatusText, $"Could not save settings: {ex.Message}"); }
    }

    private void OnOpenLogsFolder(object? sender, RoutedEventArgs e)
    {
        string dir = _settings.LogDirectory ?? MatrishkaLog.DefaultLogDir();
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex) { StatusDisplay.Err(StatusText, $"Could not open folder: {ex.Message}"); }
    }
}

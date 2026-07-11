using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Matrishka.App.Views;

public partial class LandingView : UserControl, IWizardView
{
    public MainWindow? Host { get; set; }

    public LandingView()
    {
        InitializeComponent();

        // Each accepting card has its own drop handler — drop on empty space does nothing,
        // drop on the Find-in-folder card is ignored (folders, not files).
        WireDrop(HideButton, OnHideDrop);
        WireDrop(ExtractButton, OnExtractDrop);
        WireDrop(OpenButton, OnOpenDrop);
        WireDrop(FilesHideButton, OnFilesHideDrop);
        WireDrop(FilesRecoverButton, OnFilesRecoverDrop);
    }

    private static void WireDrop(Control card, EventHandler<DragEventArgs> dropHandler)
    {
        card.AddHandler(DragDrop.DragOverEvent, (s, e) =>
        {
            e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
            if (s is Control c) c.Classes.Add("Highlight");
        });
        card.AddHandler(DragDrop.DragLeaveEvent, (s, _) =>
        {
            if (s is Control c) c.Classes.Remove("Highlight");
        });
        card.AddHandler(DragDrop.DropEvent, (s, e) =>
        {
            if (s is Control c) c.Classes.Remove("Highlight");
            dropHandler(s, e);
        });
    }

    private static string? FirstDroppedFile(DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files is null) return null;
        foreach (var f in files)
        {
            var path = f.TryGetLocalPath();
            if (path is not null && File.Exists(path)) return path;
        }
        return null;
    }

    private static List<string> AllDroppedFiles(DragEventArgs e)
    {
        var result = new List<string>();
        var files = e.Data.GetFiles();
        if (files is null) return result;
        foreach (var f in files)
        {
            var path = f.TryGetLocalPath();
            if (path is not null && File.Exists(path)) result.Add(path);
        }
        return result;
    }

    private void OnHideClicked(object? sender, RoutedEventArgs e) => Host?.Navigate(new PackView());
    private void OnExtractClicked(object? sender, RoutedEventArgs e) => Host?.Navigate(new ExtractView());
    private void OnOpenClicked(object? sender, RoutedEventArgs e) => Host?.Navigate(new PlayView());
    private void OnFilesHideClicked(object? sender, RoutedEventArgs e) => Host?.Navigate(new FilesPackView());
    private void OnFilesRecoverClicked(object? sender, RoutedEventArgs e) => Host?.Navigate(new FilesRecoverView());
    private void OnScanClicked(object? sender, RoutedEventArgs e) => Host?.Navigate(new ScanView());
    private void OnSettingsClicked(object? sender, RoutedEventArgs e) => Host?.Navigate(new SettingsView());

    private void OnHideDrop(object? sender, DragEventArgs e)
    {
        var paths = AllDroppedFiles(e);
        if (paths.Count == 0) return;
        Host?.Navigate(new PackView { PrefilledSecrets = paths });
    }

    private void OnExtractDrop(object? sender, DragEventArgs e)
    {
        var path = FirstDroppedFile(e);
        if (path is null) return;
        Host?.Navigate(new ExtractView { PrefilledFile = path });
    }

    private void OnOpenDrop(object? sender, DragEventArgs e)
    {
        var path = FirstDroppedFile(e);
        if (path is null) return;
        Host?.Navigate(new PlayView { PrefilledFile = path });
    }

    private void OnFilesHideDrop(object? sender, DragEventArgs e)
    {
        var paths = AllDroppedFiles(e);
        if (paths.Count == 0) return;
        Host?.Navigate(new FilesPackView { PrefilledFiles = paths });
    }

    private void OnFilesRecoverDrop(object? sender, DragEventArgs e)
    {
        var path = FirstDroppedFile(e);
        if (path is null) return;
        Host?.Navigate(new FilesRecoverView { PrefilledFile = path });
    }
}

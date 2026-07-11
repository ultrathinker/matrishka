using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Matrishka.App.Views;

public partial class WizardHeader : UserControl
{
    public WizardHeader()
    {
        InitializeComponent();
        BackButton.Click += OnBackClicked;
    }

    public string Title
    {
        get => TitleText.Text ?? "";
        set => TitleText.Text = value;
    }

    public event EventHandler<RoutedEventArgs>? BackClicked;

    private void OnBackClicked(object? sender, RoutedEventArgs e)
    {
        BackClicked?.Invoke(this, e);
    }
}

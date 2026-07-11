using Avalonia.Controls;

namespace Matrishka.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Navigate(new LandingView());
    }

    /// <summary>Swap the main content area for a new view (used by wizards to navigate back/forward).</summary>
    public void Navigate(Control view)
    {
        HostContent.Content = view;
        if (view is IWizardView wizard)
        {
            wizard.Host = this;
        }
    }
}

/// <summary>Implemented by wizard pages so they can navigate back to the landing screen.</summary>
public interface IWizardView
{
    MainWindow? Host { get; set; }
}

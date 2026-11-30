using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Dvc.Desktop.Views;

// The app's terms and the third-party notices, opened from the status bar.
// Its data context is a LicencesViewModel.
public partial class LicencesWindow : Window
{
    public LicencesWindow()
    {
        InitializeComponent();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}

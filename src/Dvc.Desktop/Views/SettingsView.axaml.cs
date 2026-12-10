using Avalonia.Controls;

namespace Dvc.Desktop.Views;

public partial class SettingsView : UserControl
{
    // How far from an end still counts as at it, since a scroll offset can
    // land a fraction of a pixel short of the end.
    private const double EdgeTolerance = 0.5;

    public SettingsView()
    {
        InitializeComponent();

        // Raised when the settings scroll, and when the panel or what's in it
        // changes size, such as a resized window or an expander opening.
        SettingsScroll.ScrollChanged += (_, _) => UpdateShadows();
    }

    // Each edge's shadow shows while there are settings out of view past it.
    private void UpdateShadows()
    {
        var offset = SettingsScroll.Offset.Y;
        var hiddenBelow = SettingsScroll.Extent.Height - SettingsScroll.Viewport.Height - offset;
        TopShadow.Classes.Set("shown", offset > EdgeTolerance);
        BottomShadow.Classes.Set("shown", hiddenBelow > EdgeTolerance);
    }
}

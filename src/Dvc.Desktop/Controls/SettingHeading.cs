using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Dvc.Desktop.Controls;

/// <summary>
/// A setting's name (<c>Text</c>) with a small "i" beside it, marking that a
/// short explanation (<c>Tip</c>) shows as a tooltip while the pointer is
/// anywhere over the name, the "i" or the gap between them. Reached with the
/// keyboard, it shows the explanation too, so it doesn't take a mouse.
/// </summary>
public class SettingHeading : StackPanel
{
    /// <summary>The <c>Text</c> property.</summary>
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<SettingHeading, string?>(nameof(Text));

    /// <summary>The <c>Tip</c> property.</summary>
    public static readonly StyledProperty<string?> TipProperty =
        AvaloniaProperty.Register<SettingHeading, string?>(nameof(Tip));

    private readonly TextBlock _text = new();
    private readonly Border _marker = new() { Child = new TextBlock { Text = "i" }, IsVisible = false };

    public SettingHeading()
    {
        _marker.Classes.Add("infoMarker");
        Children.Add(_text);
        Children.Add(_marker);

        // Painted, though invisibly, so the gap between the name and the "i"
        // counts as over the heading too.
        Background = Brushes.Transparent;
    }

    /// <summary>The setting's name.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The explanation to show. Null or empty shows the name alone.</summary>
    public string? Tip
    {
        get => GetValue(TipProperty);
        set => SetValue(TipProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty)
        {
            var text = change.GetNewValue<string?>();
            _text.Text = text;
            AutomationProperties.SetName(this, text);
        }
        else if (change.Property == TipProperty)
        {
            var tip = change.GetNewValue<string?>();
            var hasTip = !string.IsNullOrEmpty(tip);
            ToolTip.SetTip(this, hasTip ? tip : null);
            AutomationProperties.SetHelpText(this, tip);
            _marker.IsVisible = hasTip;

            // Only a heading with something to show is a stop for Tab.
            Focusable = hasTip;
        }
    }

    // Reached with Tab or the arrow keys: shown as if hovered, below the
    // heading rather than wherever the pointer last was.
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
        {
            ToolTip.SetPlacement(this, PlacementMode.Bottom);
            ToolTip.SetIsOpen(this, true);
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        ToolTip.SetIsOpen(this, false);
        ClearValue(ToolTip.PlacementProperty);
    }

    // A panel isn't otherwise announced; this reads the name, with the
    // explanation as its help text.
    protected override AutomationPeer OnCreateAutomationPeer() => new HeadingAutomationPeer(this);

    private sealed class HeadingAutomationPeer(SettingHeading owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    }
}

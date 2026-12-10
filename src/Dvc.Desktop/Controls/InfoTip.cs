using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Dvc.Desktop.Controls;

/// <summary>
/// A small round "i" button that explains the setting it sits beside. The
/// explanation (<c>Text</c>) shows on hover, like a tooltip; on a click,
/// Enter or Space, in a flyout that stays open until dismissed; and on
/// reaching the button with the keyboard, so it doesn't take a mouse.
/// </summary>
public class InfoTip : Button
{
    /// <summary>The <c>Text</c> property.</summary>
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<InfoTip, string?>(nameof(Text));

    private readonly TextBlock _flyoutText = new() { TextWrapping = TextWrapping.Wrap };

    public InfoTip()
    {
        Classes.Add("infoTip");
        Content = "i";
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Flyout = new Flyout { Content = _flyoutText, Placement = PlacementMode.BottomEdgeAlignedLeft };
        AutomationProperties.SetName(this, "More information");
    }

    /// <summary>The explanation to show. Null or empty hides the button.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    // Drawn as a button, by the theme's button style plus the infoTip class.
    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty)
        {
            var text = change.GetNewValue<string?>();
            _flyoutText.Text = text;
            ToolTip.SetTip(this, text);
            AutomationProperties.SetHelpText(this, text);
            IsVisible = !string.IsNullOrEmpty(text);
        }
    }

    // The flyout shows the same text, so the tooltip would only cover it.
    protected override void OnClick()
    {
        ToolTip.SetIsOpen(this, false);
        base.OnClick();
    }

    // Reached with Tab or the arrow keys: shown as if hovered. A click also
    // focuses the button, but opens the flyout instead.
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);

        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
        {
            ToolTip.SetIsOpen(this, true);
        }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        ToolTip.SetIsOpen(this, false);
    }
}

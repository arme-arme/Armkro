using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Armchro.App.Infrastructure;

/// <summary>
/// Keyboard and screen-reader support shared by every window.
/// <list type="bullet">
/// <item>Icon buttons are named after their tooltip (style setter in Controls.xaml); buttons with composite
/// content are named where they are built. The accessibility test checks that no name is an icon glyph.</item>
/// <item>Toolbar buttons can be reached with Tab, but clicking one with the mouse leaves the keyboard focus
/// where it was (usually the web page), as in other browsers.</item>
/// </list>
/// </summary>
public static class A11y
{
    /// <summary>Set by the icon-button styles: the button takes keyboard focus from the keyboard only.</summary>
    public static readonly DependencyProperty FocusFromKeyboardOnlyProperty = DependencyProperty.RegisterAttached(
        "FocusFromKeyboardOnly", typeof(bool), typeof(A11y), new PropertyMetadata(false));

    public static bool GetFocusFromKeyboardOnly(DependencyObject d) => (bool)d.GetValue(FocusFromKeyboardOnlyProperty);

    public static void SetFocusFromKeyboardOnly(DependencyObject d, bool value) => d.SetValue(FocusFromKeyboardOnlyProperty, value);

    private static IInputElement? _focusBeforeClick;

    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnPreviewMouseDown), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, new RoutedEventHandler(OnClick), handledEventsToo: true);
    }

    private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ButtonBase button && GetFocusFromKeyboardOnly(button) && !button.IsKeyboardFocused)
        {
            _focusBeforeClick = Keyboard.FocusedElement;
        }
    }

    private static void OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ButtonBase button || !GetFocusFromKeyboardOnly(button) || _focusBeforeClick is not { } previous)
        {
            return;
        }

        _focusBeforeClick = null;
        button.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            // Only when the click left the focus on the button itself (a menu or field it opened keeps the focus).
            if (ReferenceEquals(Keyboard.FocusedElement, button) && previous is UIElement { IsVisible: true } target)
            {
                target.Focus();
            }
        });
    }

    /// <summary>
    /// Announces a message (security warnings, info bars) to screen readers without moving the focus. Use a TextBlock that shows the message.
    /// </summary>
    public static void Announce(FrameworkElement element, string message)
    {
        AutomationProperties.SetName(element, message);
        AutomationProperties.SetLiveSetting(element, AutomationLiveSetting.Assertive);
        element.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(element)
                       ?? System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(element);
            peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        });
    }

    /// <summary>All visual descendants (for the accessibility audit in the test build).</summary>
    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            if (node is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                for (var i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--)
                {
                    stack.Push(VisualTreeHelper.GetChild(node, i));
                }
            }
        }
    }
}

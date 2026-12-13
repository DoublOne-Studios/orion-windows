using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;

namespace Orion
{
    /// <summary>
    /// Honours Windows' "Animation effects" setting for the page's own motion:
    /// the switch knob slides and grows in SwitchCheckBoxStyle's storyboards,
    /// which XAML does not turn off by itself. With animations off, every
    /// switch's storyboards are made instantaneous.
    /// </summary>
    public sealed partial class SettingsPage
    {
        private void ApplyReducedMotion()
        {
            if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                return;
            if (Resources["SwitchCheckBoxStyle"] is not Style switchStyle)
                return;
            WalkLogicalTree(Content, node =>
            {
                if (node is CheckBox box && ReferenceEquals(box.Style, switchStyle))
                    MakeSwitchInstant(box);
            });
        }

        private static void MakeSwitchInstant(CheckBox box)
        {
            // Collapsed categories haven't applied their templates yet.
            _ = box.ApplyTemplate();
            if (VisualTreeHelper.GetChildrenCount(box) == 0)
            {
                box.Loaded += OnSwitchLoaded;
                return;
            }
            if (VisualTreeHelper.GetChild(box, 0) is not FrameworkElement root)
                return;
            foreach (VisualStateGroup group in VisualStateManager.GetVisualStateGroups(root))
            {
                foreach (VisualState state in group.States)
                {
                    if (state.Storyboard == null)
                        continue;
                    foreach (Timeline timeline in state.Storyboard.Children)
                        timeline.Duration = new Duration(TimeSpan.Zero);
                }
            }
        }

        private static void OnSwitchLoaded(object sender, RoutedEventArgs e)
        {
            var box = (CheckBox)sender;
            box.Loaded -= OnSwitchLoaded;
            if (VisualTreeHelper.GetChildrenCount(box) > 0)
                MakeSwitchInstant(box);
        }

        /// <summary>Visits the page's declared element tree (panels, borders, content and item lists).</summary>
        private static void WalkLogicalTree(object? node, Action<object> visit)
        {
            if (node == null)
                return;
            visit(node);
            switch (node)
            {
                case Panel panel:
                    foreach (UIElement child in panel.Children)
                        WalkLogicalTree(child, visit);
                    break;
                case Border border:
                    WalkLogicalTree(border.Child, visit);
                    break;
                case ContentControl control:
                    WalkLogicalTree(control.Content, visit);
                    break;
                case ItemsControl list:
                    foreach (object item in list.Items)
                        WalkLogicalTree(item, visit);
                    break;
            }
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;

namespace Orion
{
    /// <summary>
    /// Honours Windows' "Animation effects" setting for the page's own motion:
    /// the switch knob slides and grows in SwitchCheckBoxStyle's storyboards,
    /// which XAML does not turn off by itself. With animations off, every
    /// switch's storyboards are made instantaneous; turning effects back on
    /// (even while the page is open) restores their declared durations.
    /// </summary>
    public sealed partial class SettingsPage
    {
        private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

        /// <summary>Declared storyboard durations of the switches made instant, for restoring.</summary>
        private readonly Dictionary<CheckBox, List<(Timeline Timeline, Duration Declared)>> _instantSwitches = [];

        private void ApplyReducedMotion()
        {
            Loaded += (_, _) => _uiSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            Unloaded += (_, _) => _uiSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
            UpdateSwitchMotion();
        }

        // Raised on a background thread.
        private void OnAnimationsEnabledChanged(Windows.UI.ViewManagement.UISettings sender,
            Windows.UI.ViewManagement.UISettingsAnimationsEnabledChangedEventArgs args) =>
            _ = DispatcherQueue.TryEnqueue(UpdateSwitchMotion);

        private void UpdateSwitchMotion()
        {
            if (_uiSettings.AnimationsEnabled)
            {
                foreach (List<(Timeline Timeline, Duration Declared)> timelines in _instantSwitches.Values)
                {
                    foreach ((Timeline timeline, Duration declared) in timelines)
                        timeline.Duration = declared;
                }
                _instantSwitches.Clear();
                return;
            }

            if (Resources["SwitchCheckBoxStyle"] is not Style switchStyle)
                return;
            WalkLogicalTree(Content, node =>
            {
                if (node is CheckBox box && ReferenceEquals(box.Style, switchStyle))
                    MakeSwitchInstant(box);
            });
        }

        private void MakeSwitchInstant(CheckBox box)
        {
            if (_instantSwitches.ContainsKey(box))
                return;
            // Collapsed categories haven't applied their templates yet.
            _ = box.ApplyTemplate();
            if (VisualTreeHelper.GetChildrenCount(box) == 0)
            {
                box.Loaded += OnSwitchLoaded;
                return;
            }
            if (VisualTreeHelper.GetChild(box, 0) is not FrameworkElement root)
                return;
            var declared = new List<(Timeline Timeline, Duration Declared)>();
            foreach (VisualStateGroup group in VisualStateManager.GetVisualStateGroups(root))
            {
                foreach (VisualState state in group.States)
                {
                    if (state.Storyboard == null)
                        continue;
                    foreach (Timeline timeline in state.Storyboard.Children)
                    {
                        declared.Add((timeline, timeline.Duration));
                        timeline.Duration = new Duration(TimeSpan.Zero);
                    }
                }
            }
            _instantSwitches[box] = declared;
        }

        private void OnSwitchLoaded(object sender, RoutedEventArgs e)
        {
            var box = (CheckBox)sender;
            box.Loaded -= OnSwitchLoaded;
            if (!_uiSettings.AnimationsEnabled && VisualTreeHelper.GetChildrenCount(box) > 0)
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

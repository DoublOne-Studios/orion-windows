using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Collections.Generic;

namespace Orion
{
    /// <summary>
    /// The bookmarks bar under the Top tabs toolbar: a row of the Bookmarks Bar
    /// folder's sites and folders. Off by default.
    /// </summary>
    public sealed partial class MainWindowContent
    {
        private void RefreshBookmarksBar()
        {
            BookmarksBarPanel.Children.Clear();
            if (IsSidebarLayout || !ViewModel.ShowBookmarksBar)
                return;

            List<BookmarkTreeNode> nodes;
            try
            {
                nodes = GetBookmarkBarNodes();
            }
            catch
            {
                // Core module unavailable: an empty bar.
                nodes = [];
            }
            foreach (BookmarkTreeNode node in nodes)
                BookmarksBarPanel.Children.Add(CreateBookmarksBarButton(node));
            BookmarksBarHint.Visibility = nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private Button CreateBookmarksBarButton(BookmarkTreeNode node)
        {
            string label = string.IsNullOrWhiteSpace(node.Title) ? SiteBadges.HostOf(node.Url) : node.Title;
            var icon = new FontIcon
            {
                FontFamily = PhosphorIcons.RegularFont,
                FontSize = 14,
                Glyph = node.IsFolder ? PhosphorIcons.FolderSimple : PhosphorIcons.GlobeSimple,
            };
            var iconSlot = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            iconSlot.Children.Add(icon);

            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(iconSlot);
            content.Children.Add(new TextBlock
            {
                Text = label,
                MaxWidth = 150,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var button = new Button
            {
                Style = Application.Current.Resources["OrionBookmarksBarButtonStyle"] as Style,
                Content = content,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);

            if (node.IsFolder)
            {
                var flyout = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
                PopulateBookmarkFolderMenu(flyout.Items, node);
                button.Flyout = flyout;
                return button;
            }

            ToolTipService.SetToolTip(button, label == node.Url ? label : $"{label}\n{node.Url}");
            ToolTipService.SetPlacement(button, PlacementMode.Bottom);
            button.Click += (_, _) => OpenBookmark(node.Url, node.Title);
            button.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed)
                {
                    OpenLink(node.Url, OrionBackend.OpenDisposition.NewBackgroundTab, node.Title);
                    e.Handled = true;
                }
            };
            _ = LoadBookmarksBarIconAsync(node, iconSlot);
            return button;
        }

        private static async System.Threading.Tasks.Task LoadBookmarksBarIconAsync(BookmarkTreeNode node, Grid iconSlot)
        {
            await node.LoadFaviconAsync();
            if (node.FaviconImage == null)
                return;
            iconSlot.Children.Clear();
            iconSlot.Children.Add(new Image { Source = node.FaviconImage, Stretch = Stretch.Uniform });
        }
    }
}

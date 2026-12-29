using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace Orion
{
    // Chrome extensions on Blink: their toolbar buttons, the Extensions
    // button's menu and their popup pages.
    public sealed partial class MainWindowContent
    {
        // The rest are in the Extensions button's menu.
        private const int MaxChromeExtensionButtons = 3;

        // Private windows run no extensions unless the user allows one in
        // Chromium's own page, and a popup always belongs to the regular profile.
        private List<ExtensionToolbarItem> ChromeExtensionItems() =>
            ChromeExtensions.CanManageIn(ViewModel) ? ChromeExtensions.GetEnabled() : [];

        private void RefreshChromeExtensionButtons()
        {
            foreach (ExtensionToolbarItem extension in ChromeExtensionItems().Where(e => e.PopupUri.Length > 0).Take(MaxChromeExtensionButtons))
            {
                var button = new Button
                {
                    Width = 32,
                    Height = 32,
                    Margin = new Thickness(0, 0, 2, 0),
                    Padding = new Thickness(0),
                    Content = ExtensionImage(extension) is { } image
                        ? new Image { Width = 16, Height = 16, Source = image }
                        : new TextBlock { Text = extension.Title[..1], FontSize = 14 },
                };
                ToolTipService.SetToolTip(button, extension.Title);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, extension.Title);
                button.Click += (_, _) => OpenChromeExtension(extension, button);
                ExtensionToolbarItems.Children.Add(button);
            }
        }

        private void ExtensionsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!ChromeExtensions.CanManageIn(ViewModel))
            {
                OpenSettingsTab("Extensions");
                return;
            }

            var menu = new MenuFlyout();
            foreach (ExtensionToolbarItem extension in ChromeExtensionItems())
            {
                var item = new MenuFlyoutItem { Text = extension.Title };
                if (ExtensionImage(extension) is { } image)
                    item.Icon = new ImageIcon { Source = image };
                // Once the menu has closed: it hands the focus back to the
                // window, which would close the popup again.
                item.Click += (_, _) => _ = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,
                    () => OpenChromeExtension(extension, ExtensionsButton));
                menu.Items.Add(item);
            }
            if (menu.Items.Count > 0)
                menu.Items.Add(new MenuFlyoutSeparator());

            var manage = new MenuFlyoutItem { Text = "Manage Extensions" };
            manage.Click += (_, _) => _ = ViewModel.CreateNewTab(ChromeExtensions.ManageUrl);
            menu.Items.Add(manage);
            var store = new MenuFlyoutItem { Text = "Get Extensions" };
            store.Click += (_, _) => _ = ViewModel.CreateNewTab(ChromeExtensions.WebStoreUrl);
            menu.Items.Add(store);
            menu.ShowAt(ExtensionsButton);
        }

        /// <summary>
        /// Shows the extension's popup under <paramref name="anchor"/>. One
        /// without a popup opens its options, or Chromium's page about it.
        /// </summary>
        private void OpenChromeExtension(ExtensionToolbarItem extension, FrameworkElement anchor)
        {
            if (extension.PopupUri.Length == 0 || ParentWindow == null || anchor.XamlRoot == null)
            {
                _ = ViewModel.CreateNewTab(extension.OptionsUri.Length > 0
                    ? extension.OptionsUri : ChromeExtensions.DetailsUrl(extension.Id));
                return;
            }

            Point corner = anchor.TransformToVisual(null).TransformPoint(new Point(anchor.ActualWidth, anchor.ActualHeight));
            double scale = anchor.XamlRoot.RasterizationScale;
            var position = new Win32.POINT { x = (int)(corner.X * scale), y = (int)((corner.Y + 4) * scale) };
            Win32.HWND hwnd = WinRT.Interop.WindowNative.GetWindowHandle(ParentWindow);
            _ = Win32.ClientToScreen(hwnd, ref position);
            OrionBackend.ShowExtensionPopup(hwnd, extension.PopupUri, position.x, position.y);
        }

        private static BitmapImage? ExtensionImage(ExtensionToolbarItem extension)
        {
            if (extension.IconData == null)
                return null;
            try
            {
                var bitmap = new BitmapImage();
                using var stream = new InMemoryRandomAccessStream();
                _ = stream.WriteAsync(extension.IconData.AsBuffer()).GetResults();
                stream.Seek(0);
                bitmap.SetSource(stream);
                return bitmap;
            }
            catch (Exception ex)
            {
                LogWarning($"Extension icon of {extension.Id} can't be shown: {ex.Message}");
                return null;
            }
        }
    }
}

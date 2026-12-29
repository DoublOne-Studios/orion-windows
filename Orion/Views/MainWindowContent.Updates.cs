#if !PACKAGED
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Threading.Tasks;

namespace Orion
{
    public sealed partial class MainWindowContent
    {
        private bool _isUpdateDialogOpen;

        private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
        {
            await CheckForUpdatesAsync();
            // The menu took the focus from the page.
            if (!_isUpdateDialogOpen && !IsCommandPaletteOpen)
                FocusActivePageSoon();
        }

        /// <summary>
        /// Checks for a new version and shows how it goes. Closing the dialog
        /// leaves a running download alone.
        /// </summary>
        private async Task CheckForUpdatesAsync()
        {
            if (_isUpdateDialogOpen)
                return;
            _isUpdateDialogOpen = true;

            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var dialog = new PopupDialog
            {
                Title = "Check for updates",
                DialogContent = text,
                CloseButtonText = "Close",
                TakesFocus = true,
            };
            void show(UpdateCheck status) => text.Text = status.Message;

            Task<PopupDialogResult> closed = dialog.ShowAsync(this);
            AppUpdater.StatusChanged += show;
            try
            {
                Task check = AppUpdater.CheckNowAsync();
                show(AppUpdater.Status);
                // Whichever comes first: once closed there's nothing to update,
                // and once checked there's nothing more to say.
                _ = await Task.WhenAny(closed, check);
            }
            finally
            {
                AppUpdater.StatusChanged -= show;
            }

            _ = await closed;
            _isUpdateDialogOpen = false;
            if (!IsCommandPaletteOpen)
                RestoreFocusAfterCommandPalette();
        }
    }
}
#endif

using Microsoft.UI.Windowing;
using System;
using System.Globalization;
using Windows.Graphics;

namespace Orion
{
    /// <summary>
    /// Window size and position across launches: a profile's first window
    /// opens maximized, and later ones reopen the way its last regular
    /// window was closed (maximized, or at its last normal size and place).
    /// </summary>
    public sealed partial class MainWindow
    {
        private const string PlacementKey = "settings::appearance::main_window_placement";
        private const string PlacementRealm = "settings::appearance";
        private const string PlacementKeyName = "main_window_placement";

        // Last non-minimized, non-fullscreen state, tracked live because a
        // maximized or fullscreen window no longer reports its normal bounds.
        private bool _lastMaximized = true;
        private RectInt32? _lastNormalBounds;
        private bool _maximizeOnActivation;

        private void ApplyStartupPlacement(long profileId)
        {
            AppWindow.Changed += OnAppWindowChangedForPlacement;
            if (AppWindow.Presenter is not OverlappedPresenter presenter)
                return;

            if (TryReadPlacement(profileId, out RectInt32 bounds, out bool maximized))
            {
                // Bounds that no longer land on a display (a monitor was
                // unplugged) keep their size, centred on the nearest one.
                if (DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) == null)
                {
                    RectInt32 area = DisplayArea.GetFromRect(bounds, DisplayAreaFallback.Nearest).WorkArea;
                    int width = Math.Min(bounds.Width, area.Width);
                    int height = Math.Min(bounds.Height, area.Height);
                    bounds = new RectInt32(area.X + ((area.Width - width) / 2),
                        area.Y + ((area.Height - height) / 2), width, height);
                }
                AppWindow.MoveAndResize(bounds);
                _lastNormalBounds = bounds;
                _lastMaximized = maximized;
            }

            if (_lastMaximized)
            {
                presenter.Maximize();
                _maximizeOnActivation = true;
            }
        }

        /// <summary>
        /// A window with no saved bounds comes up at its default size when
        /// first shown, dropping the Maximize from before: maximize it again.
        /// </summary>
        private void MaximizeOnFirstActivation()
        {
            if (!_maximizeOnActivation)
                return;
            _maximizeOnActivation = false;
            // Queued, so it runs after the show in progress has finished.
            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored } presenter)
                    presenter.Maximize();
            });
        }

        private void OnAppWindowChangedForPlacement(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (sender.Presenter is not OverlappedPresenter presenter)
                return; // fullscreen keeps the state from before it
            switch (presenter.State)
            {
                case OverlappedPresenterState.Maximized:
                    _lastMaximized = true;
                    break;
                case OverlappedPresenterState.Restored:
                    _lastMaximized = false;
                    _lastNormalBounds = new RectInt32(sender.Position.X, sender.Position.Y,
                        sender.Size.Width, sender.Size.Height);
                    break;
                default:
                    break; // minimized: keep what it was before
            }
        }

        private void SavePlacement(long profileId)
        {
            AppWindow.Changed -= OnAppWindowChangedForPlacement;
            if (IsPrivate || _settingsWereReset)
                return;
            string value = _lastNormalBounds is RectInt32 b
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{b.X},{b.Y},{b.Width},{b.Height},{(_lastMaximized ? 1 : 0)}")
                : _lastMaximized ? "max" : "";
            if (value.Length > 0)
                OrionBackend.SetStringSetting(profileId, PlacementKey, PlacementRealm, PlacementKeyName, value, "");
        }

        /// <summary>
        /// Reads "x,y,w,h,maximized" (or "max" when only the maximized flag
        /// was known). False when nothing usable was saved.
        /// </summary>
        private static bool TryReadPlacement(long profileId, out RectInt32 bounds, out bool maximized)
        {
            bounds = default;
            maximized = true;
            string raw = OrionBackend.GetStringSetting(profileId, PlacementKey, PlacementRealm, PlacementKeyName, "");
            if (raw == "max")
                return false;
            string[] parts = raw.Split(',');
            if (parts.Length != 5)
                return false;
            var n = new int[5];
            for (int i = 0; i < 5; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i]))
                    return false;
            }
            if (n[2] < 200 || n[3] < 150)
                return false;
            bounds = new RectInt32(n[0], n[1], n[2], n[3]);
            maximized = n[4] != 0;
            return true;
        }
    }
}

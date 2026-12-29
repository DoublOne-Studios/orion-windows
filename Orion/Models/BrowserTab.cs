using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Windows.Storage.Streams;

namespace Orion
{
    /// <summary>
    /// Represents a browser tab with observable properties for data binding.
    /// </summary>
    public partial class BrowserTab : ObservableObject
    {
        /// <summary>
        /// Canonical URL of the start page (new-tab page). WebKit never navigates
        /// here — the frontend routes it to native content — so, like the titles
        /// below, its display metadata is defined here rather than coming from the
        /// engine.
        /// </summary>
        public const string StartPageUrl = "orion://newtab";

        /// <summary>
        /// Display titles for internal orion:// pages (WebKit never navigates there,
        /// so titles must be provided here rather than from a TitleChanged callback).
        /// </summary>
        private static readonly Dictionary<string, string> InternalPageTitles = new()
        {
            [StartPageUrl] = "New tab",
            ["orion://settings"] = "Settings",
            ["orion://downloads"] = "Downloads",
        };

        /// <summary>
        /// Address-bar text for internal orion:// pages whose URL should not be shown
        /// verbatim. The start page shows an empty bar — revealing the "Search or
        /// enter address" placeholder, matching common browsers. URLs absent here
        /// show themselves.
        /// </summary>
        private static readonly Dictionary<string, string> InternalPageAddressBarText = new()
        {
            [StartPageUrl] = "",
        };

        public static bool IsStartPageUrl(string url) => url == StartPageUrl;

        /// <summary>
        /// True for URLs showing an empty tab (start page or blank tab) — content a
        /// navigation may replace rather than warranting a new tab.
        /// </summary>
        public static bool IsNewTabUrl(string url) => IsStartPageUrl(url) || url == "about:blank";

        /// <summary>
        /// The text shown in the address bar for a URL — an override from
        /// InternalPageAddressBarText if present, otherwise the URL itself.
        /// </summary>
        public static string AddressBarTextForUrl(string url) =>
            InternalPageAddressBarText.TryGetValue(url, out string? text) ? text : url;

        /// <summary>
        /// Database ID from the core module (TabId). 0 means not yet persisted.
        /// </summary>
        [ObservableProperty]
        public partial long Id { get; set; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayHeader))]
        [NotifyPropertyChangedFor(nameof(SiteBadgeBrush))]
        [NotifyPropertyChangedFor(nameof(SiteBadgeText))]
        public partial string Title { get; set; } = "Blank Tab";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SiteBadgeBrush))]
        [NotifyPropertyChangedFor(nameof(SiteBadgeText))]
        [NotifyPropertyChangedFor(nameof(SiteBadgeTextVisibility))]
        [NotifyPropertyChangedFor(nameof(NewTabBadgeIconVisibility))]
        public partial string Url { get; set; } = "about:blank";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(DisplayHeader))]
        [NotifyPropertyChangedFor(nameof(DisplayIsClosable))]
        [NotifyPropertyChangedFor(nameof(CloseButtonVisibility))]
        [NotifyPropertyChangedFor(nameof(HoverCloseButtonVisibility))]
        [NotifyPropertyChangedFor(nameof(TabMaxWidth))]
        public partial bool IsPinned { get; set; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HoverCloseButtonVisibility))]
        public partial bool IsPointerHovered { get; set; }

        public string DisplayHeader => IsPinned || !GlobalShowTitles ? "" : Title;

        public bool DisplayIsClosable => !IsPinned;

        public Visibility CloseButtonVisibility => IsPinned ? Visibility.Collapsed : Visibility.Visible;

        public Visibility HoverCloseButtonVisibility =>
            !IsPinned && IsPointerHovered ? Visibility.Visible : Visibility.Collapsed;

        public double TabMaxWidth => IsPinned || !GlobalShowTitles ? 36 : 10000;

        [ObservableProperty]
        public partial long GroupId { get; set; }

        public bool IsInternalPage => Url.StartsWith("orion://");

        [ObservableProperty]
        public partial bool IsCrashed { get; set; }

        /// <summary>
        /// True while the engine reports the main frame loading: from the start
        /// of the provisional load until it finishes, fails, or the web process
        /// dies. Pushed by NativeWebView.IsLoadingChanged.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowsLoadingIndicator))]
        [NotifyPropertyChangedFor(nameof(FaviconIconSource))]
        [NotifyPropertyChangedFor(nameof(FaviconImageVisibility))]
        [NotifyPropertyChangedFor(nameof(SiteBadgeTextVisibility))]
        [NotifyPropertyChangedFor(nameof(NewTabBadgeIconVisibility))]
        [NotifyPropertyChangedFor(nameof(SiteFaviconVisibility))]
        public partial bool IsLoading { get; set; }

        /// <summary>
        /// Whether the tab shows a loading spinner. It takes the favicon's slot,
        /// so it follows the favicon visibility setting.
        /// </summary>
        public bool ShowsLoadingIndicator => IsLoading && GlobalShowFavicons;

        /// <summary>Favicon image (or placeholder) visibility; hidden while the spinner shows.</summary>
        public Visibility FaviconImageVisibility => IsLoading ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>
        /// Latest captured page thumbnail as encoded JPEG bytes; null until
        /// the first capture. Updated when the tab stops being the active
        /// one (hidden views can't paint, so captures happen on switch-away).
        /// </summary>
        [ObservableProperty]
        public partial byte[]? ThumbnailJpeg { get; set; }

        /// <summary>
        /// ThumbnailJpeg decoded for binding (tab overview, hover preview).
        /// Kept in sync by OnThumbnailJpegChanged; null until first capture.
        /// </summary>
        [ObservableProperty]
        public partial ImageSource? ThumbnailImage { get; set; }

        partial void OnThumbnailJpegChanged(byte[]? value)
        {
            if (value == null)
            {
                ThumbnailImage = null;
                return;
            }
            _ = DecodeThumbnailAsync(value);
        }

        private async Task DecodeThumbnailAsync(byte[] jpeg)
        {
            try
            {
                // DecodePixelWidth caps decode cost/memory: CEF captures
                // arrive at native viewport width (up to 4K) while consumers
                // render tiles. The stream must stay alive until SetSourceAsync
                // completes — BitmapImage reads it during the await, so a
                // synchronous SetSource + dispose yields a blank image.
                var bitmap = new BitmapImage { DecodePixelWidth = 1024 };
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(jpeg);
                    _ = await writer.StoreAsync();
                    _ = writer.DetachStream();
                }
                stream.Seek(0);
                await bitmap.SetSourceAsync(stream);
                if (ReferenceEquals(ThumbnailJpeg, jpeg))
                    ThumbnailImage = bitmap;
            }
            catch (Exception ex)
            {
                LogError($"Thumbnail decode failed: {ex.Message}");
            }
        }

        /// <summary>
        /// True when the tab exists in the UI but has no live WebKit view.
        /// The tab retains its Title and Url but will reload on next activation.
        /// </summary>
        private static SolidColorBrush? s_transparentBrush;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(FaviconIconSource))]
        [NotifyPropertyChangedFor(nameof(SiteBadgeBrush))]
        [NotifyPropertyChangedFor(nameof(SiteBadgeTextVisibility))]
        [NotifyPropertyChangedFor(nameof(NewTabBadgeIconVisibility))]
        [NotifyPropertyChangedFor(nameof(SiteFaviconVisibility))]
        public partial ImageSource? FaviconImage { get; set; }

        public SolidColorBrush SiteBadgeBrush =>
            FaviconImage != null
                ? (s_transparentBrush ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent))
                : SiteBadges.BrushFor(Url, Title);

        public string SiteBadgeText => SiteBadges.InitialFor(Title, Url);

        public Visibility SiteBadgeTextVisibility =>
            !IsLoading && FaviconImage == null && !IsNewTabUrl(Url) ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Shows a centered Phosphor plus instead of a letter in new-tab badges.</summary>
        public Visibility NewTabBadgeIconVisibility =>
            !IsLoading && FaviconImage == null && IsNewTabUrl(Url) ? Visibility.Visible : Visibility.Collapsed;

        public Visibility SiteFaviconVisibility =>
            !IsLoading && FaviconImage != null ? Visibility.Visible : Visibility.Collapsed;

        public static bool GlobalShowFavicons { get; set; } = true;
        public static bool GlobalShowTitles { get; set; } = true;

        public IconSource? FaviconIconSource =>
            GlobalShowFavicons && !IsLoading && FaviconImage is ImageSource src ? new ImageIconSource { ImageSource = src } : null;

        public Visibility FaviconVisibility => GlobalShowFavicons ? Visibility.Visible : Visibility.Collapsed;

        public Visibility TitleVisibility => GlobalShowTitles ? Visibility.Visible : Visibility.Collapsed;

        public void NotifyFaviconVisibilityChanged()
        {
            OnPropertyChanged(nameof(FaviconIconSource));
            OnPropertyChanged(nameof(FaviconVisibility));
            OnPropertyChanged(nameof(ShowsLoadingIndicator));
        }

        public void NotifyTitleVisibilityChanged()
        {
            OnPropertyChanged(nameof(DisplayHeader));
            OnPropertyChanged(nameof(TitleVisibility));
            OnPropertyChanged(nameof(TabMaxWidth));
        }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TitleOpacity))]
        public partial bool IsHibernated { get; set; }

        /// <summary>
        /// Opacity for the tab title. Dimmed when hibernated so users can
        /// see at a glance which tabs are active vs unloaded.
        /// </summary>
        public double TitleOpacity => IsHibernated ? 0.5 : 1.0;

        partial void OnUrlChanged(string value)
        {
            if (InternalPageTitles.TryGetValue(value, out string? title))
                Title = title;
        }

        private bool _revertingPin;

        partial void OnIsPinnedChanged(bool oldValue, bool newValue)
        {
            if (_revertingPin)
                return;
            if (Id != 0 && GroupId != 0 && !OrionBackend.UpdateTabPinned(Id, GroupId, newValue))
            {
                // The saved row keeps its old pin state: undo the local change
                // so this copy matches it, and don't tell peer windows to drop
                // their copies of a pin that still exists.
                _revertingPin = true;
                try { IsPinned = oldValue; }
                finally { _revertingPin = false; }
                return;
            }
            if (oldValue && !newValue && Id != 0)
                Unpinned?.Invoke(this);
        }

        /// <summary>
        /// Raised when a saved tab is unpinned. Restored pinned tabs have one
        /// copy per group and window, all sharing the saved ID; unpinning one
        /// moves the saved row into that copy's group, so the other copies
        /// must go (MainWindowViewModel reconciles them).
        /// </summary>
        internal static event Action<BrowserTab>? Unpinned;

        /// <summary>Clears <see cref="Unpinned"/> subscribers between unit tests.</summary>
        internal static void ResetUnpinnedSubscribers() => Unpinned = null;

        public BrowserTab()
        {
            Children.CollectionChanged += (_, _) => OnPropertyChanged(nameof(VerticalTabContentMargin));
        }

        // Collection of child items. Used for nested nodes in the TreeView.
        public ObservableCollection<BrowserTab> Children { get; set; } = [];

        /// <summary>Pulls leaf tabs over WinUI TreeViewItem's empty chevron gutter so badges align with "+ New tab".</summary>
        public Thickness VerticalTabContentMargin =>
            Children.Count > 0 ? new Thickness(0) : new Thickness(-18, 0, 0, 0);

        /// <summary>
        /// True while the tabs nested under this one are folded away in the
        /// sidebar. MainWindowViewModel.SetTabCollapsed changes and saves it.
        /// </summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(FoldGlyph))]
        [NotifyPropertyChangedFor(nameof(FoldButtonName))]
        [NotifyPropertyChangedFor(nameof(FoldedCountVisibility))]
        public partial bool IsCollapsed { get; set; }

        /// <summary>How far the tab's sidebar row is indented. Set with the row list (NestedTabRows).</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(SidebarRowMargin))]
        public partial int IndentLevel { get; set; }

        /// <summary>Number of tabs nested under this one, at any depth. Set with the row list (NestedTabRows).</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(FoldButtonName))]
        [NotifyPropertyChangedFor(nameof(FoldButtonVisibility))]
        [NotifyPropertyChangedFor(nameof(NestedCountText))]
        [NotifyPropertyChangedFor(nameof(FoldedCountVisibility))]
        public partial int NestedCount { get; set; }

        /// <summary>
        /// Cancels most of the 40 px chevron gutter TreeViewItem always
        /// reserves, so site badges line up with "+ New tab", then indents.
        /// </summary>
        public Thickness SidebarRowMargin => new(-32 + (IndentLevel * NestedTabRows.IndentStep), 0, 0, 0);

        public string FoldGlyph => IsCollapsed ? PhosphorIcons.CaretRight : PhosphorIcons.CaretDown;

        public string FoldButtonName => IsCollapsed
            ? $"Show {NestedCount} {(NestedCount == 1 ? "tab" : "tabs")} opened from here"
            : "Fold away tabs opened from here";

        public string NestedCountText => NestedCount.ToString();

        public Visibility FoldButtonVisibility => NestedCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        public Visibility FoldedCountVisibility =>
            IsCollapsed && NestedCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        public static async Task<ImageSource?> CreateFaviconImageAsync(byte[] data, string? url = null)
        {
            try
            {
                using var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(data);
                    _ = await writer.StoreAsync();
                    _ = writer.DetachStream();
                }
                stream.Seek(0);

                if (url != null && url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                {
                    var svg = new SvgImageSource();
                    _ = await svg.SetSourceAsync(stream);
                    return svg;
                }

                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                return bitmap;
            }
            catch
            {
                return null;
            }
        }
    }
}

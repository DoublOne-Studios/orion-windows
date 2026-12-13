using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.ComponentModel;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace Orion
{
    /// <summary>
    /// The command bar (Ctrl+T / Ctrl+K): one input that finds open tabs,
    /// history, bookmarks and actions, or searches / opens an address.
    /// A windowed Popup (renders above the web HWND) opened on the host's
    /// XamlRoot, like PopupDialog. Pure view: state and ranking live in
    /// CommandPaletteViewModel; the host fills the sources and acts on
    /// ItemInvoked. Closes itself on Enter, Esc and scrim clicks.
    /// </summary>
    public sealed partial class CommandPalette : UserControl
    {
        private const double MaxCardWidth = 680;
        private const double MaxCardTop = 120;
        private static readonly TimeSpan QueryDebounce = TimeSpan.FromMilliseconds(80);
        private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(140);

        private readonly CollectionViewSource _groupedSource = new()
        {
            IsSourceGrouped = true,
            ItemsPath = new PropertyPath(nameof(CommandPaletteGroup.ItemsSource)),
        };

        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _debounce;
        private XamlRoot? _root;
        private bool _settingText;

        /// <summary>Raised after the bar closed because a row was chosen; alternate = Ctrl was held.</summary>
        public event Action<CommandPaletteItem, bool>? ItemInvoked;

        /// <summary>Raised after the bar closed without a choice (Esc, scrim click).</summary>
        public event Action? Dismissed;

        public CommandPaletteViewModel ViewModel { get; }

        /// <summary>Space colour used for the tinted surface and the selection.</summary>
        public Color Accent { get; set; } = Color.FromArgb(0xFF, 0x8B, 0x7C, 0xFF);

        public CommandPalette() : this(new CommandPaletteViewModel())
        {
        }

        public CommandPalette(CommandPaletteViewModel viewModel)
        {
            ViewModel = viewModel;
            InitializeComponent();
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        }

        public bool IsOpen => PalettePopup.IsOpen;

        /// <summary>
        /// Opens over the given root. The view model must already hold this
        /// session's sources (CommandPaletteViewModel.Begin).
        /// </summary>
        public void Open(XamlRoot root, string initialText = "")
        {
            _root = root;
            PalettePopup.XamlRoot = root;
            root.Changed += Root_Changed;

            // Out of the visual tree, so the window's theme is not inherited.
            ElementTheme theme = root.Content is FrameworkElement content ? content.ActualTheme : ElementTheme.Default;
            Scrim.RequestedTheme = theme;
            ApplyColors(theme == ElementTheme.Light);

            SetText(initialText);
            UpdateChrome();
            Rebind();
            UpdateLayoutForRoot();
            PalettePopup.IsOpen = true;
            PlayOpenAnimation();

            _ = DispatcherQueue.TryEnqueue(() =>
            {
                if (IsOpen)
                    FocusInput();
            });
        }

        /// <summary>Moves focus back to the query with its text selected.</summary>
        public void FocusInput()
        {
            _ = SearchBox.Focus(FocusState.Programmatic);
            SearchBox.SelectAll();
        }

        public void Close()
        {
            if (!IsOpen)
                return;
            _debounce?.Stop();
            _root?.Changed -= Root_Changed;
            PalettePopup.IsOpen = false;
        }

        private void Dismiss()
        {
            Close();
            Dismissed?.Invoke();
        }

        private void Invoke(CommandPaletteItem item, bool alternate)
        {
            Close();
            ItemInvoked?.Invoke(item, alternate);
        }

        // ── x:Bind helpers ──────────────────────────────────────────────

        public static double SelectionOpacity(bool selected) => selected ? 1 : 0;

        public static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

        public static Visibility VisibleIfNull(ImageSource? source) =>
            source == null ? Visibility.Visible : Visibility.Collapsed;

        public static Visibility VisibleIfNotNull(ImageSource? source) =>
            source != null ? Visibility.Visible : Visibility.Collapsed;

        // ── Query ───────────────────────────────────────────────────────

        private void SetText(string text)
        {
            _settingText = true;
            SearchBox.Text = text;
            _settingText = false;
            ViewModel.UpdateQuery(text);
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_settingText)
                return;
            if (_debounce == null)
            {
                _debounce = DispatcherQueue.CreateTimer();
                _debounce.Interval = QueryDebounce;
                _debounce.IsRepeating = false;
                _debounce.Tick += (_, _) => ViewModel.UpdateQuery(SearchBox.Text);
            }
            _debounce.Stop();
            _debounce.Start();
        }

        /// <summary>Applies a pending debounced query now, so Enter acts on what is typed.</summary>
        private void FlushQuery()
        {
            if (_debounce?.IsRunning == true)
            {
                _debounce.Stop();
                ViewModel.UpdateQuery(SearchBox.Text);
            }
        }

        // ── View model → view ───────────────────────────────────────────

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(CommandPaletteViewModel.Groups):
                    Rebind();
                    break;
                case nameof(CommandPaletteViewModel.SelectedItem):
                    OnSelectionChanged();
                    break;
                case nameof(CommandPaletteViewModel.OpensInNewTab):
                case nameof(CommandPaletteViewModel.Scope):
                    UpdateChrome();
                    break;
            }
        }

        private void Rebind()
        {
            _groupedSource.Source = ViewModel.Groups;
            ResultsList.ItemsSource = _groupedSource.View;
            bool any = ViewModel.Items.Count > 0;
            ResultsList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            ResultsDivider.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            OnSelectionChanged();
        }

        private void OnSelectionChanged()
        {
            CommandPaletteItem? item = ViewModel.SelectedItem;
            if (item == null || !IsOpen)
                return;
            ResultsList.ScrollIntoView(item);
            // Focus stays in the query box, so announce the row for screen readers.
            FrameworkElementAutomationPeer.FromElement(SearchBox)?.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent,
                $"{item.AutomationName}, {item.Hint}",
                "CommandPaletteSelection");
        }

        private void UpdateChrome()
        {
            ModeChipText.Text = ViewModel.ModeText;
            EnterHintRun.Text = "to " + ViewModel.EnterHintText;
            AlternateHintRun.Text = ViewModel.AlternateHintText;
            ScopeChipText.Text = ViewModel.ScopeText;
            ScopeChip.Visibility = ViewModel.Scope == null ? Visibility.Collapsed : Visibility.Visible;
        }

        // ── Keyboard ────────────────────────────────────────────────────

        private static bool IsDown(VirtualKey key) =>
            InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

        private void Card_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            bool ctrl = IsDown(VirtualKey.Control);
            bool shift = IsDown(VirtualKey.Shift);
            switch (e.Key)
            {
                case VirtualKey.Down:
                    FlushQuery();
                    ViewModel.MoveSelection(1);
                    break;
                case VirtualKey.Up:
                    FlushQuery();
                    ViewModel.MoveSelection(-1);
                    break;
                case VirtualKey.PageDown:
                    FlushQuery();
                    ViewModel.MoveSelectionClamped(5);
                    break;
                case VirtualKey.PageUp:
                    FlushQuery();
                    ViewModel.MoveSelectionClamped(-5);
                    break;
                case VirtualKey.Enter:
                    FlushQuery();
                    if (ViewModel.SelectedItem is { } item)
                        Invoke(item, alternate: ctrl);
                    break;
                case VirtualKey.Tab:
                    FlushQuery();
                    ViewModel.CycleScope(forward: !shift);
                    break;
                case VirtualKey.Escape:
                    if (ViewModel.Scope != null)
                        ViewModel.SetScope(null);
                    else
                        Dismiss();
                    break;
                case VirtualKey.Back when ViewModel.Scope != null && SearchBox.Text.Length == 0:
                    ViewModel.SetScope(null);
                    break;
                // Re-pressing the open shortcuts switches where Enter opens pages.
                case VirtualKey.T when ctrl && !shift:
                    ViewModel.OpensInNewTab = true;
                    FocusInput();
                    break;
                case VirtualKey.K when ctrl && !shift:
                    ViewModel.OpensInNewTab = false;
                    FocusInput();
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        // ── Pointer ─────────────────────────────────────────────────────

        private void ResultsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is CommandPaletteItem item)
            {
                FlushQuery();
                Invoke(item, alternate: IsDown(VirtualKey.Control));
            }
        }

        private void Scrim_Tapped(object sender, TappedRoutedEventArgs e) => Dismiss();

        // Stops taps inside the card from reaching the scrim's close handler.
        private void Card_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

        // ── Layout, colour, motion ──────────────────────────────────────

        private void Root_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateLayoutForRoot();

        private void UpdateLayoutForRoot()
        {
            if (_root == null)
                return;
            double width = _root.Size.Width;
            double height = _root.Size.Height;
            Scrim.Width = width;
            Scrim.Height = height;
            Card.Width = Math.Max(240, Math.Min(MaxCardWidth, width - 48));
            double top = Math.Min(MaxCardTop, Math.Max(16, height * 0.14));
            Card.Margin = new Thickness(0, top, 0, 0);
            // Input row 56 + divider 1 + footer 34 + a bottom gap.
            ResultsList.MaxHeight = Math.Max(120, height - top - 56 - 1 - 34 - 32);
        }

        /// <summary>Surface: 8% space colour over a neutral base; selection: the space colour, translucent.</summary>
        private void ApplyColors(bool light)
        {
            Color baseColor = light ? Color.FromArgb(0xFF, 0xFA, 0xFA, 0xFC) : Color.FromArgb(0xFF, 0x1C, 0x1D, 0x23);
            SetBrush("PaletteSurfaceBrush", Mix(baseColor, Accent, 0.08));
            SetBrush("PaletteStrokeBrush", light ? Color.FromArgb(0x1A, 0, 0, 0) : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
            SetBrush("PaletteDividerBrush", light ? Color.FromArgb(0x12, 0, 0, 0) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            SetBrush("PaletteChipBrush", light ? Color.FromArgb(0x10, 0, 0, 0) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            SetBrush("PaletteSelectionBrush", WithAlpha(Accent, light ? (byte)0x26 : (byte)0x38));
            SetBrush("PaletteSelectionStrokeBrush", WithAlpha(Accent, light ? (byte)0x40 : (byte)0x55));
            SetBrush("PaletteAccentBrush", Accent);
        }

        private void SetBrush(string key, Color color)
        {
            if (Resources.TryGetValue(key, out object value) && value is SolidColorBrush brush)
                brush.Color = color;
        }

        private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

        private static Color Mix(Color a, Color b, double t) => Color.FromArgb(0xFF,
            (byte)Math.Round((a.R * (1 - t)) + (b.R * t)),
            (byte)Math.Round((a.G * (1 - t)) + (b.G * t)),
            (byte)Math.Round((a.B * (1 - t)) + (b.B * t)));

        /// <summary>Fade + scale 0.98→1 over 140 ms; skipped when Windows animations are off.</summary>
        private void PlayOpenAnimation()
        {
            Card.Opacity = 1;
            Scrim.Opacity = 1;
            CardScale.ScaleX = CardScale.ScaleY = 1;
            if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
                return;

            var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
            var storyboard = new Storyboard();
            AddAnimation(storyboard, Card, "Opacity", 0, 1, OpenDuration, ease);
            AddAnimation(storyboard, Scrim, "Opacity", 0, 1, TimeSpan.FromMilliseconds(120), null);
            AddAnimation(storyboard, CardScale, "ScaleX", 0.98, 1, OpenDuration, ease);
            AddAnimation(storyboard, CardScale, "ScaleY", 0.98, 1, OpenDuration, ease);
            storyboard.Begin();
        }

        private static void AddAnimation(Storyboard storyboard, DependencyObject target, string property,
            double from, double to, TimeSpan duration, EasingFunctionBase? ease)
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(duration),
                EasingFunction = ease,
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
    }
}

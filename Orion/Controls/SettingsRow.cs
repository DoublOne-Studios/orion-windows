using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Orion
{
    /// <summary>
    /// One Windows 11-style settings row: an icon, a title, an optional
    /// description in secondary text, and the setting's control (the Content)
    /// on the right. Its template is the implicit SettingsRow style in
    /// SettingsPage.xaml's resources.
    /// </summary>
    public sealed class SettingsRow : ContentControl
    {
        public static readonly DependencyProperty GlyphProperty =
            DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(SettingsRow),
                new PropertyMetadata(string.Empty, OnTextPropertyChanged));

        public static readonly DependencyProperty HeaderProperty =
            DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingsRow),
                new PropertyMetadata(string.Empty, OnHeaderChanged));

        public static readonly DependencyProperty DescriptionProperty =
            DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsRow),
                new PropertyMetadata(string.Empty, OnTextPropertyChanged));

        /// <summary>Phosphor icon glyph (see PhosphorIcons) shown at the start of the row.</summary>
        public string Glyph
        {
            get => (string)GetValue(GlyphProperty);
            set => SetValue(GlyphProperty, value);
        }

        public string Header
        {
            get => (string)GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        public string Description
        {
            get => (string)GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        private FrameworkElement? _icon;
        private FrameworkElement? _description;
        private FrameworkElement? _content;

        /// <summary>Below this row width, a wide control moves under the text.</summary>
        private const double NarrowRowWidth = 440;

        /// <summary>Controls up to this width (switches) always stay on the right.</summary>
        private const double SmallControlWidth = 120;

        public SettingsRow()
        {
            SizeChanged += (_, _) => UpdateContentPosition();
        }

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _icon = GetTemplateChild("PART_Icon") as FrameworkElement;
            _description = GetTemplateChild("PART_Description") as FrameworkElement;
            _content = GetTemplateChild("PART_Content") as FrameworkElement;
            UpdatePartVisibility();
            UpdateContentPosition();
        }

        /// <summary>
        /// A text box or button group next to the text would run past the edge
        /// of a narrow row, so it gets a line of its own there.
        /// </summary>
        private void UpdateContentPosition()
        {
            if (_content == null || ActualWidth == 0)
                return;
            bool below = ActualWidth < NarrowRowWidth && _content.DesiredSize.Width > SmallControlWidth;
            if (Grid.GetRow(_content) == (below ? 1 : 0))
                return;
            Grid.SetRow(_content, below ? 1 : 0);
            Grid.SetColumn(_content, below ? 1 : 2);
            Grid.SetColumnSpan(_content, below ? 2 : 1);
            _content.Margin = below ? new Thickness(0, 10, 0, 0) : new Thickness(0);
        }

        /// <summary>
        /// The row's control (a switch, combo box, ...) has no label of its own:
        /// the visible label is Header. Give the control Header as its accessible
        /// name so screen readers announce "Show tab trails, check box, on"
        /// instead of an unnamed check box. An explicit AutomationProperties.Name
        /// set on the control in XAML is kept.
        /// </summary>
        protected override void OnContentChanged(object oldContent, object newContent)
        {
            base.OnContentChanged(oldContent, newContent);
            if (oldContent is DependencyObject old && ReferenceEquals(old, _namedContent))
            {
                old.ClearValue(AutomationProperties.NameProperty);
                _namedContent = null;
            }
            ApplyAccessibleName();
        }

        private DependencyObject? _namedContent;

        private static void OnHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
            ((SettingsRow)d).ApplyAccessibleName();

        private void ApplyAccessibleName()
        {
            if (Content is not DependencyObject content)
                return;
            bool ours = ReferenceEquals(content, _namedContent);
            if (!ours && !string.IsNullOrEmpty(AutomationProperties.GetName(content)))
                return;
            AutomationProperties.SetName(content, Header ?? string.Empty);
            _namedContent = content;
        }

        private static void OnTextPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
            ((SettingsRow)d).UpdatePartVisibility();

        private void UpdatePartVisibility()
        {
            _icon?.Visibility = string.IsNullOrEmpty(Glyph) ? Visibility.Collapsed : Visibility.Visible;
            _description?.Visibility = string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}

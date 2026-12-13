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

        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _icon = GetTemplateChild("PART_Icon") as FrameworkElement;
            _description = GetTemplateChild("PART_Description") as FrameworkElement;
            UpdatePartVisibility();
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

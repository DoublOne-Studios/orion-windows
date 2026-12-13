using Microsoft.UI.Xaml;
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
                new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty DescriptionProperty =
            DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsRow),
                new PropertyMetadata(string.Empty, OnTextPropertyChanged));

        /// <summary>Segoe Fluent Icons glyph shown at the start of the row.</summary>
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

        private static void OnTextPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
            ((SettingsRow)d).UpdatePartVisibility();

        private void UpdatePartVisibility()
        {
            _icon?.Visibility = string.IsNullOrEmpty(Glyph) ? Visibility.Collapsed : Visibility.Visible;
            _description?.Visibility = string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}

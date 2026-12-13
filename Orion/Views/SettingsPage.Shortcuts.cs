using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Collections.Generic;

namespace Orion
{
    public sealed partial class SettingsPage
    {
        private bool _shortcutsWired;

        private void LoadShortcutsSettings()
        {
            if (!_shortcutsWired)
            {
                _shortcutsWired = true;
                ShortcutOverrides.Changed += RefreshShortcutRows;
                Unloaded += (_, _) => ShortcutOverrides.Changed -= RefreshShortcutRows;
            }
            RefreshShortcutRows();
        }

        private void RefreshShortcutRows()
        {
            if (ShortcutsListPanel == null)
                return;

            ShortcutsListPanel.Children.Clear();
            ShortcutsConflictText.Visibility = Visibility.Collapsed;

            IReadOnlyList<BuiltinShortcutInfo> items = ShortcutOverrides.Registry;
            for (int i = 0; i < items.Count; i++)
            {
                BuiltinShortcutInfo info = items[i];
                KeyCombo effective = ShortcutOverrides.GetEffective(info.Id, info.DefaultCombo);
                bool customized = ShortcutOverrides.HasOverride(info.Id);

                var row = new Grid
                {
                    Padding = new Thickness(16, 10, 16, 10),
                    ColumnSpacing = 12,
                };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var labelStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
                labelStack.Children.Add(new TextBlock
                {
                    Text = info.DisplayName,
                    FontSize = 13.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                });
                if (customized)
                {
                    labelStack.Children.Add(new TextBlock
                    {
                        Text = $"Default: {info.DefaultCombo.ToDisplayString()}",
                        FontSize = 11.5,
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    });
                }
                Grid.SetColumn(labelStack, 0);
                row.Children.Add(labelStack);

                var recorder = new ShortcutRecorderBox { Width = 156, VerticalAlignment = VerticalAlignment.Center };
                recorder.ShowCombo(effective);
                string id = info.Id;
                KeyCombo defaultCombo = info.DefaultCombo;
                recorder.ChordCaptured += (box, combo) =>
                {
                    string? conflict = ShortcutOverrides.ConflictFor(id, combo);
                    if (conflict != null)
                    {
                        ShortcutsConflictText.Text = $"{combo.ToDisplayString()} is already used by \"{conflict}\".";
                        ShortcutsConflictText.Visibility = Visibility.Visible;
                        box.ShowCombo(ShortcutOverrides.GetEffective(id, defaultCombo));
                        return;
                    }
                    ShortcutsConflictText.Visibility = Visibility.Collapsed;
                    ShortcutOverrides.SetOverride(id, combo);
                };
                recorder.ClearRequested += _ =>
                {
                    ShortcutsConflictText.Visibility = Visibility.Collapsed;
                    ShortcutOverrides.SetOverride(id, null);
                };
                Grid.SetColumn(recorder, 1);
                row.Children.Add(recorder);

                var resetBtn = new Button
                {
                    Content = "Reset",
                    FontSize = 12,
                    Padding = new Thickness(10, 4, 10, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = customized ? 1.0 : 0.35,
                    IsEnabled = customized,
                };
                resetBtn.Click += (_, _) =>
                {
                    ShortcutsConflictText.Visibility = Visibility.Collapsed;
                    ShortcutOverrides.SetOverride(id, null);
                };
                Grid.SetColumn(resetBtn, 2);
                row.Children.Add(resetBtn);

                ShortcutsListPanel.Children.Add(row);

                if (i < items.Count - 1)
                {
                    ShortcutsListPanel.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(16, 0, 16, 0),
                        Background = Resources.TryGetValue("SettingsDividerBrush", out object? divBrush)
                            ? (Brush)divBrush
                            : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                    });
                }
            }
        }

        private void ResetAllShortcuts_Click(object sender, RoutedEventArgs e)
        {
            ShortcutsConflictText.Visibility = Visibility.Collapsed;
            ShortcutOverrides.ResetAll();
        }
    }
}

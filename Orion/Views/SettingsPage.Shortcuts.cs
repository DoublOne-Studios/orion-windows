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

        private string? EntityConflictLabel(KeyCombo combo)
        {
            if (MainViewModel != null)
            {
                foreach (TabGroupViewModel vm in MainViewModel.TabGroups)
                {
                    if (KeyCombo.TryParseGtkAccel(vm.Model.KeyboardShortcut, out KeyCombo c) && c == combo)
                        return $"space \"{vm.DisplayName}\"";
                }
            }
            string? profileName = EntityShortcuts.ProfileUsing(combo, -1);
            return profileName != null ? $"profile \"{profileName}\"" : null;
        }

        private string? AnyConflictFor(string excludeId, KeyCombo combo)
        {
            string? builtin = ShortcutOverrides.ConflictFor(excludeId, combo);
            if (builtin != null)
                return $"\"{builtin}\"";
            return EntityConflictLabel(combo);
        }

        private void ShowShortcutError(string message)
        {
            ShortcutsConflictText.Text = message;
            ShortcutsConflictText.Visibility = Visibility.Visible;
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

                void tryAssign(ShortcutRecorderBox box, KeyCombo targetCombo, KeyCombo? overrideValue)
                {
                    string? conflict = AnyConflictFor(id, targetCombo);
                    if (conflict != null)
                    {
                        ShowShortcutError($"{targetCombo.ToDisplayString()} is already used by {conflict}.");
                        box.ShowCombo(ShortcutOverrides.GetEffective(id, defaultCombo));
                        return;
                    }
                    if (!ShortcutOverrides.SetOverride(id, overrideValue))
                    {
                        ShowShortcutError("Could not save shortcut changes. Check disk permissions and try again.");
                        box.ShowCombo(ShortcutOverrides.GetEffective(id, defaultCombo));
                        return;
                    }
                    ShortcutsConflictText.Visibility = Visibility.Collapsed;
                }

                recorder.ChordCaptured += (box, combo) => tryAssign(box, combo, combo);
                recorder.ClearRequested += box => tryAssign(box, defaultCombo, null);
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
                resetBtn.Click += (_, _) => tryAssign(recorder, defaultCombo, null);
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
            foreach (BuiltinShortcutInfo info in ShortcutOverrides.Registry)
            {
                string? entityConflict = EntityConflictLabel(info.DefaultCombo);
                if (entityConflict != null)
                {
                    ShowShortcutError($"Cannot reset all: {info.DefaultCombo.ToDisplayString()} is used by {entityConflict}.");
                    return;
                }
            }
            if (!ShortcutOverrides.ResetAll())
            {
                ShowShortcutError("Could not save shortcut changes. Check disk permissions and try again.");
                return;
            }
            ShortcutsConflictText.Visibility = Visibility.Collapsed;
        }
    }
}

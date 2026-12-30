using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Orion
{
    /// <summary>
    /// "Find a setting": searches the text of every settings row (titles,
    /// descriptions, checkbox and radio labels) and jumps to its category.
    /// The index is built from the page's own controls, so it never drifts
    /// from what the page shows.
    /// </summary>
    public sealed partial class SettingsPage
    {
        /// <summary>A searchable setting: what the user sees, and the category it lives in.</summary>
        private sealed record SettingsFindEntry(string Text, string CategoryTag, string CategoryName)
        {
            public override string ToString() => $"{Text}  ·  {CategoryName}";
        }

        private List<SettingsFindEntry>? _findIndex;

        private List<SettingsFindEntry> BuildFindIndex()
        {
            var index = new List<SettingsFindEntry>();
            var panels = new (string Tag, UIElement Panel)[]
            {
                ("General", GeneralContent),
                ("Profiles", ProfilesContent),
                ("Appearance", AppearanceContent),
                ("Tabs", TabsContent),
                ("Browsing", BrowsingContent),
                ("Sync", SyncContent),
                ("Passwords", PasswordsContent),
                ("Privacy", PrivacyContent),
                ("Search", SearchContent),
                ("Websites", WebsitesGrid),
                ("Advanced", AdvancedContent),
                ("Extensions", ExtensionsContent),
                ("About", AboutContent),
            };

            foreach ((string tag, UIElement panel) in panels)
            {
                string name = CategoryDisplayName(tag);
                index.Add(new SettingsFindEntry(name, tag, name));
                // Without the category's own name, which is listed above.
                IEnumerable<string> texts = CollectSearchableText(panel)
                    .Where(t => !t.Equals(name, StringComparison.OrdinalIgnoreCase));
                // The engine combo boxes fill only when Search first opens;
                // index the engine names from the table instead.
                if (tag == "Search")
                    texts = texts.Concat(SearchEngines.All.Select(e => SearchEngines.Get(e).Name));
                foreach (string text in texts.Distinct(StringComparer.OrdinalIgnoreCase))
                    index.Add(new SettingsFindEntry(text, tag, name));
            }
            return index;
        }

        private string CategoryDisplayName(string tag)
        {
            foreach (object? item in SettingsNavigationView.MenuItems)
            {
                if (item is NavigationViewItem { Tag: string itemTag, Content: string content } && itemTag == tag)
                    return content;
            }
            return tag;
        }

        private static IEnumerable<string> CollectSearchableText(object? node)
        {
            switch (node)
            {
                case null:
                    yield break;
                // Settings for the other engine, hidden by the time the page
                // opens but maybe not yet.
                case FrameworkElement { Name: string name } when IsOtherEngineOnly(name):
                    yield break;
                case SettingsRow row:
                    if (!string.IsNullOrWhiteSpace(row.Header))
                        yield return row.Header.Trim();
                    if (!string.IsNullOrWhiteSpace(row.Description))
                        yield return row.Description.Trim();
                    foreach (string text in CollectSearchableText(row.Content))
                        yield return text;
                    yield break;
                case RadioButton { Tag: string radioLabel } radio:
                    // Layout thumbnails carry their visible label in Tag.
                    if (IsSearchableLabel(radioLabel))
                        yield return radioLabel.Trim();
                    foreach (string text in CollectSearchableText(radio.Content))
                        yield return text;
                    yield break;
                case ItemsControl { ItemsSource: null } list:
                    // Declared item lists, e.g. the website settings categories.
                    foreach (object item in list.Items)
                    {
                        foreach (string text in CollectSearchableText(item))
                            yield return text;
                    }
                    yield break;
                // A displayed value (the chosen download folder), not a label.
                case TextBlock { Name: "CustomDownloadPathText" }:
                    yield break;
                case TextBlock textBlock:
                    if (IsSearchableLabel(textBlock.Text))
                        yield return textBlock.Text.Trim().TrimEnd(':');
                    yield break;
                case ContentControl control:
                    if (control.Content is string label)
                    {
                        if (IsSearchableLabel(label))
                            yield return label.Trim().TrimEnd(':');
                    }
                    else
                    {
                        foreach (string text in CollectSearchableText(control.Content))
                            yield return text;
                    }
                    yield break;
                case Border border:
                    foreach (string text in CollectSearchableText(border.Child))
                        yield return text;
                    yield break;
                case Panel panel:
                    foreach (UIElement child in panel.Children)
                    {
                        foreach (string text in CollectSearchableText(child))
                            yield return text;
                    }
                    yield break;
            }
        }

        // Matches the visibility LoadExtensionsSettings and LoadAdvancedSettings set.
        private static bool IsOtherEngineOnly(string name) => OrionBackend.IsBlinkEngine
            ? name is "ExtensionCatalogCard" or "WebKitInstalledHeader" or "WebKitInstalledCard" or "AllowFirefoxExtensionsRow"
            : name is "ChromeExtensionsCard" or "ChromeExtensionsPrivateNote";

        // Skips blanks and long prose (help paragraphs) that would flood results.
        private static bool IsSearchableLabel(string? text) =>
            !string.IsNullOrWhiteSpace(text) && text.Length is > 2 and < 80;

        /// <summary>Puts the keyboard focus in the search box, emptied of an earlier search.</summary>
        internal void StartFind()
        {
            // The page can have just come up in a window that was resized
            // meanwhile: settle the category list first, or it would shrink
            // away with the box in it.
            UpdateLayout();
            if (ActualWidth > 0)
                UpdatePaneForWidth(ActualWidth);
            SettingsFindBox.Text = "";
            SettingsFindBox.ItemsSource = null;
            if (SettingsNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact
                && !SettingsNavigationView.IsPaneOpen)
            {
                // A narrow window hides the box until the category list opens,
                // and opening it moves the focus too: again once it has opened.
                SettingsNavigationView.PaneOpened -= FocusFindBoxOnPaneOpened;
                SettingsNavigationView.PaneOpened += FocusFindBoxOnPaneOpened;
                SettingsNavigationView.IsPaneOpen = true;
                SettingsNavigationView.UpdateLayout();
            }
            FocusFindBox();
        }

        private void FocusFindBoxOnPaneOpened(NavigationView sender, object args)
        {
            sender.PaneOpened -= FocusFindBoxOnPaneOpened;
            FocusFindBox();
        }

        private void FocusFindBox()
        {
            if (FocusManager.FindFirstFocusableElement(SettingsFindBox) is Control box
                && !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), box))
                _ = box.Focus(FocusState.Programmatic);
        }

        private void SettingsFind_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
                return;

            string query = sender.Text.Trim();
            if (query.Length == 0)
            {
                sender.ItemsSource = null;
                return;
            }

            _findIndex ??= BuildFindIndex();
            string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            List<SettingsFindEntry> matches = _findIndex
                .Where(e => words.All(w => e.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(e => e.Text.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(e => e.Text.Length)
                .Take(10)
                .ToList();
            if (matches.Count > 0)
                sender.ItemsSource = matches;
            else
                sender.ItemsSource = new List<string> { "No matching settings" };
        }

        // Arrowing through the list raises SuggestionChosen too, so it must
        // not navigate: QuerySubmitted handles Enter and clicked suggestions.
        private void SettingsFind_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
        }

        private void SettingsFind_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            if (args.ChosenSuggestion is SettingsFindEntry chosen)
            {
                SelectCategory(chosen.CategoryTag);
            }
            else if (sender.ItemsSource is List<SettingsFindEntry> { Count: > 0 } results)
            {
                // Enter without picking a suggestion: go to the best match.
                SelectCategory(results[0].CategoryTag);
            }
        }
    }
}

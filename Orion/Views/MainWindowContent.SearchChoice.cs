using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Threading.Tasks;

namespace Orion
{
    // Asks a brand-new profile which search engine to use, once.
    public sealed partial class MainWindowContent
    {
        private const string SearchChoicePendingKey = "settings::search::engine_choice_pending";
        private const SearchEngine SkippedChoiceEngine = SearchEngine.duckduckgo;

        /// <summary>
        /// Called on a profile's very first launch. Saved, so that quitting
        /// before answering asks again next time instead of never.
        /// </summary>
        internal static void MarkSearchChoicePending(long profileId) =>
            OrionBackend.SetBoolSetting(profileId, SearchChoicePendingKey, "settings::search",
                "engine_choice_pending", true, false);

        /// <summary>
        /// Shows the question if this profile still has to answer it. Profiles
        /// that existed before the question did never have the flag, so they
        /// keep their engine.
        /// </summary>
        internal async Task AskSearchEngineIfPendingAsync()
        {
            long profileId = ViewModel.ActiveProfileId;
            if (ViewModel.IsPrivate || !OrionBackend.GetBoolSetting(profileId, SearchChoicePendingKey,
                "settings::search", "engine_choice_pending", false))
            {
                return;
            }

            // The popup needs the content's XamlRoot.
            if (!IsLoaded)
            {
                var loaded = new TaskCompletionSource();
                void OnLoaded(object sender, RoutedEventArgs e) => loaded.TrySetResult();
                Loaded += OnLoaded;
                await loaded.Task;
                Loaded -= OnLoaded;
            }

            var choices = new RadioButtons { MaxColumns = 2 };
            foreach (SearchEngine engine in SearchEngines.All)
                choices.Items.Add(SearchEngines.Get(engine).Name);

            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock
            {
                Text = "Orion uses it when you search from the address bar. You can change it any time in Settings > Search.",
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(choices);

            var dialog = new PopupDialog
            {
                Title = "Pick your search engine",
                DialogContent = panel,
                PrimaryButtonText = "Continue",
                IsPrimaryButtonEnabled = false,
                CloseButtonText = $"Skip (use {SearchEngines.Get(SkippedChoiceEngine).Name})",
            };
            choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedIndex >= 0;

            PopupDialogResult result = await dialog.ShowAsync(this);
            SearchEngine picked = result == PopupDialogResult.Primary && choices.SelectedIndex >= 0
                ? SearchEngines.All[choices.SelectedIndex]
                : SkippedChoiceEngine;
            OrionBackend.SetIntSetting(profileId, "settings::search::search_engine", "settings::search",
                "search_engine", (int)picked, (int)SearchEngine.kagi);
            OrionBackend.SetBoolSetting(profileId, SearchChoicePendingKey, "settings::search",
                "engine_choice_pending", false, false);
        }
    }
}

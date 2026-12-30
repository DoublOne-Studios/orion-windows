using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Windows.System;

namespace Orion
{
    public sealed partial class MainWindowContent
    {
        private class ShortcutEntry
        {
            public required VirtualKey Key { get; set; }
            public required VirtualKeyModifiers Modifiers { get; set; }
            /// <summary>User-facing action name, e.g. in shortcut-conflict messages.</summary>
            public required string DisplayName { get; init; }
            public string? KeyName { get; init; }
            public Action? Action { get; init; }
            /// <summary>
            /// Evaluated per keypress; false leaves the key unhandled so it
            /// keeps routing (to a focused text box, the page, ...). Null = always on.
            /// </summary>
            public Func<bool>? IsEnabled { get; init; }
            /// <summary>
            /// Reserved shortcuts are intercepted before the engine processes them,
            /// so web pages cannot override them (e.g. Ctrl+T, Ctrl+W, Ctrl+N).
            /// </summary>
            public bool IsReserved { get; init; }
            /// <summary>
            /// Still runs while the command bar is open. Every other shortcut
            /// is declined then, so keys typed into the bar (Ctrl+W, Ctrl+D,
            /// Ctrl+Tab, ...) never act on the tabs and pages behind it.
            /// </summary>
            public bool WorksInCommandPalette { get; init; }
            public KeyboardAccelerator? Accelerator { get; set; }
        }

        // VirtualKey doesn't define named members for OEM keys;
        // add our own naming which follows Win32 headers (WinUser.h)
        private const VirtualKey VK_OEM_COMMA = (VirtualKey)0xBC;
        private const VirtualKey VK_OEM_PLUS = (VirtualKey)0xBB;
        private const VirtualKey VK_OEM_MINUS = (VirtualKey)0xBD;

        // Source of truth: name → shortcut entry (for display and rebinding).
        // Entries with Action == null are display-only (ShortcutText for menus).
        private readonly Dictionary<string, ShortcutEntry> Shortcuts = [];

        // Dispatch index: key combo → shortcut entry (for O(1) key event lookup).
        // Built from Shortcuts; rebuilt on rebind.
        private readonly Dictionary<(VirtualKey, VirtualKeyModifiers), ShortcutEntry> ShortcutsByKeyCombo = [];

        private string ShortcutText(string name)
        {
            ShortcutEntry entry = Shortcuts[name];
            if (entry.Key == VirtualKey.None)
                return "";
            // A colliding stored override is left inactive: its chord runs
            // another shortcut, so don't advertise it for this one.
            if (entry.Action != null
                && ShortcutsByKeyCombo.TryGetValue((entry.Key, entry.Modifiers), out ShortcutEntry? owner)
                && owner != entry)
                return "";
            var effective = new KeyCombo(entry.Key, entry.Modifiers);
            // KeyName spells the default key; a rebound key formats itself.
            BuiltinShortcutInfo? info = ShortcutOverrides.Registry.FirstOrDefault(i => i.Id == name);
            if (entry.KeyName != null && (info == null || info.DefaultCombo.Key == entry.Key))
            {
                var sb = new StringBuilder();
                if (entry.Modifiers.HasFlag(VirtualKeyModifiers.Control))
                    _ = sb.Append("Ctrl+");
                if (entry.Modifiers.HasFlag(VirtualKeyModifiers.Menu))
                    _ = sb.Append("Alt+");
                if (entry.Modifiers.HasFlag(VirtualKeyModifiers.Shift))
                    _ = sb.Append("Shift+");
                if (entry.Modifiers.HasFlag(VirtualKeyModifiers.Windows))
                    _ = sb.Append("Win+");
                return sb.Append(entry.KeyName).ToString();
            }
            return effective.ToDisplayString();
        }

        private void RegisterKeyboardAccelerators()
        {
            // Ctrl+T opens the command bar in new-tab mode (Enter on an empty
            // query still opens a plain new tab); Ctrl+K opens it to replace
            // the current page. The + buttons create a tab directly.
            Shortcuts["NewTab"] = new() { Key = VirtualKey.T, Modifiers = VirtualKeyModifiers.Control, DisplayName = "New Tab", IsReserved = true, WorksInCommandPalette = true, Action = () => ShowCommandPalette() };
            // Page-first: web apps commonly bind Ctrl+K to their own search.
            Shortcuts["CommandBar"] = new() { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Command Bar", WorksInCommandPalette = true, Action = () => ShowCommandPalette(replaceCurrentTab: true) };
            Shortcuts["CloseTab"] = new() { Key = VirtualKey.W, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Close Tab", IsReserved = true, Action = () => { BrowserTab? tab = ViewModel.ActiveTab; if (tab != null) CloseTab(tab); } };
            Shortcuts["MarkTabDone"] = new() { Key = VirtualKey.D, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Mark Tab as Done", IsReserved = true, Action = () => { BrowserTab? tab = ViewModel.ActiveTab; if (tab != null) MarkTabDone(tab); } };
            Shortcuts["AddBookmark"] = new() { Key = VirtualKey.D, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Add Bookmark", Action = () => _ = ShowAddBookmarkDialog() };
            Shortcuts["NewWindow"] = new() { Key = VirtualKey.N, Modifiers = VirtualKeyModifiers.Control, DisplayName = "New Window", IsReserved = true, Action = () => MainWindow.OpenForProfile(ViewModel.ActiveProfile) };
            Shortcuts["NewPrivateWindow"] = new() { Key = VirtualKey.N, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "New Private Window", IsReserved = true, IsEnabled = () => OrionBackend.IsBlinkEngine, Action = () => _ = MainWindow.OpenPrivateForProfile(ViewModel.ActiveProfile) };
            Shortcuts["ShowHistory"] = new() { Key = VirtualKey.Y, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Show History", Action = () => LibraryWindow.ShowHistory(profileId: ViewModel.ActiveProfileId) };
            Shortcuts["Settings"] = new() { Key = VK_OEM_COMMA, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Settings", KeyName = ",", Action = () => OpenSettingsTab() };
            Shortcuts["SavePage"] = new() { Key = VirtualKey.S, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Save Page", Action = () => _ = ShowSavePageDialog() };
            // ShowSidebar in Gtk: Ctrl+Super+S. Ctrl+B is more or less "standard" for sidebars on Windows
            Shortcuts["ShowSidebar"] = new() { Key = VirtualKey.B, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Toggle Sidebar", Action = () => ViewModel.ShowSidebar = !ViewModel.ShowSidebar };
            Shortcuts["FocusMode"] = new() { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Focus Mode", IsReserved = true, Action = ToggleFocusMode };
            Shortcuts["FocusAddressBar"] = new() { Key = VirtualKey.L, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Open Location", Action = () => _ = FocusAddressBar() };
            // Page-first like Chromium and Firefox (web apps may bind Ctrl+R);
            // F5, Ctrl+F5 and Shift+F5 are the Windows-native equivalents.
            void reload() => ViewModel.ActiveTabViewModel?.ReloadCommand.Execute(null);
            void reloadBypassingCache() => ViewModel.ActiveTabViewModel?.ReloadBypassingCacheCommand.Execute(null);
            Shortcuts["Reload"] = new() { Key = VirtualKey.R, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Reload This Page", Action = reload };
            Shortcuts["ReloadF5"] = new() { Key = VirtualKey.F5, Modifiers = VirtualKeyModifiers.None, DisplayName = "Reload This Page", Action = reload };
            Shortcuts["ReloadBypassingCache"] = new() { Key = VirtualKey.R, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Reload Page Without Cache", Action = reloadBypassingCache };
            Shortcuts["ReloadBypassingCacheCtrlF5"] = new() { Key = VirtualKey.F5, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Reload Page Without Cache", Action = reloadBypassingCache };
            Shortcuts["ReloadBypassingCacheShiftF5"] = new() { Key = VirtualKey.F5, Modifiers = VirtualKeyModifiers.Shift, DisplayName = "Reload Page Without Cache", Action = reloadBypassingCache };
            // Find keys are not reserved: the page gets them first (Google
            // Docs-style overrides work), matching macOS/gtk and Chromium's
            // own reserved set (tab/window management only).
            Shortcuts["Find"] = new() { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Find", Action = OpenFindBar };
            Shortcuts["FindNext"] = new() { Key = VirtualKey.G, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Find Next", Action = () => FindNext(forward: true) };
            Shortcuts["FindPrevious"] = new() { Key = VirtualKey.G, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Find Previous", Action = () => FindNext(forward: false) };
            // F3/Shift+F3: the Windows-native find keys (Chrome/Edge/Firefox parity)
            Shortcuts["FindNextF3"] = new() { Key = VirtualKey.F3, Modifiers = VirtualKeyModifiers.None, DisplayName = "Find Next", Action = () => FindNext(forward: true) };
            Shortcuts["FindPreviousF3"] = new() { Key = VirtualKey.F3, Modifiers = VirtualKeyModifiers.Shift, DisplayName = "Find Previous", Action = () => FindNext(forward: false) };
            // Zoom and print are page-first like Chromium. The numpad keys
            // are separate entries, as Ctrl+F5 is for reload.
            Shortcuts["ZoomIn"] = new() { Key = VK_OEM_PLUS, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Zoom In", KeyName = "+", Action = () => StepPageZoom(zoomIn: true) };
            Shortcuts["ZoomInNumpad"] = new() { Key = VirtualKey.Add, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Zoom In", KeyName = "Num +", Action = () => StepPageZoom(zoomIn: true) };
            Shortcuts["ZoomOut"] = new() { Key = VK_OEM_MINUS, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Zoom Out", KeyName = "-", Action = () => StepPageZoom(zoomIn: false) };
            Shortcuts["ZoomOutNumpad"] = new() { Key = VirtualKey.Subtract, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Zoom Out", KeyName = "Num -", Action = () => StepPageZoom(zoomIn: false) };
            Shortcuts["ActualSize"] = new() { Key = VirtualKey.Number0, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Actual Size", Action = ResetPageZoom };
            Shortcuts["ActualSizeNumpad"] = new() { Key = VirtualKey.NumberPad0, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Actual Size", Action = ResetPageZoom };
            Shortcuts["Print"] = new() { Key = VirtualKey.P, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Print", Action = PrintActivePage };
            // Page-first like Chromium, whose reserved set excludes the DevTools keys.
            Shortcuts["ToggleDevTools"] = new() { Key = VirtualKey.F12, Modifiers = VirtualKeyModifiers.None, DisplayName = "Show Web Inspector", Action = ToggleDevTools };
            Shortcuts["ToggleDevToolsCtrlShiftI"] = new() { Key = VirtualKey.I, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Show Web Inspector", Action = ToggleDevTools };
            Shortcuts["ShowDownloads"] = new() { Key = VirtualKey.J, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Show Downloads", Action = OpenDownloadsTab };
            Shortcuts["NextTab"] = new() { Key = VirtualKey.Tab, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Next Tab", IsReserved = true, Action = () => SwitchToAdjacentTab(forward: true) };
            Shortcuts["PreviousTab"] = new() { Key = VirtualKey.Tab, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Previous Tab", IsReserved = true, Action = () => SwitchToAdjacentTab(forward: false) };

            // Reserved like Chrome/Firefox's Ctrl+1..9 tab switching
            for (int n = 1; n <= 9; n++)
            {
                int num = n;
                Shortcuts[$"CtrlNumber{num}"] = new()
                {
                    Key = VirtualKey.Number0 + num,
                    Modifiers = VirtualKeyModifiers.Control,
                    DisplayName = $"Switch to Tab {num}",
                    IsReserved = true,
                    Action = () => HandleCtrlNumberShortcut(num),
                };
            }

            Shortcuts["UndoCloseTab"] = new() { Key = VirtualKey.T, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Reopen Last Closed Tab", IsReserved = true, Action = () => _ = ViewModel.UndoCloseTab() };

            // Safari/Orion Mac use Shift+Cmd+\, but OEM keys move across
            // keyboard layouts (e.g. Finnish has no backslash key) — use a
            // letter combo instead.
            Shortcuts["TabOverview"] = new() { Key = VirtualKey.O, Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, DisplayName = "Tab Overview", IsReserved = true, Action = ToggleTabOverview };

            // Gated by settings::tabs::use_ctrl_z_to_undo_close_tab (gtk binds
            // the same accel behind it; read per keypress like the Ctrl+1-9
            // toggle). Page-first so page text fields keep their undo, and
            // declined while a XAML text box has focus for the same reason.
            Shortcuts["UndoCloseTabCtrlZ"] = new()
            {
                Key = VirtualKey.Z,
                Modifiers = VirtualKeyModifiers.Control,
                DisplayName = "Reopen Last Closed Tab",
                IsEnabled = () => OrionBackend.GetBoolSetting(ViewModel.ActiveProfileId,
                        "settings::tabs::use_ctrl_z_to_undo_close_tab", "settings::tabs",
                        "use_ctrl_z_to_undo_close_tab", true)
                    && FocusManager.GetFocusedElement(XamlRoot) is not Microsoft.UI.Xaml.Controls.TextBox,
                Action = () => _ = ViewModel.UndoCloseTab(),
            };

            Shortcuts["Exit"] = new() { Key = VirtualKey.Q, Modifiers = VirtualKeyModifiers.Control, DisplayName = "Quit Orion", IsReserved = true, Action = () => DispatcherQueue.TryEnqueue(() => RequestExitAll(quitAllProfiles: true)) };

            Shortcuts["ToggleFullscreen"] = new() { Key = VirtualKey.F11, Modifiers = VirtualKeyModifiers.None, DisplayName = "Toggle Full Screen", IsReserved = true, Action = ToggleFullscreen };

            SidebarPage[] sidebarPages = Enum.GetValues<SidebarPage>()[1..];
            for (int i = 0; i < sidebarPages.Length; i++)
            {
                SidebarPage page = sidebarPages[i];
                Shortcuts[$"Sidebar{page}"] = new()
                {
                    Key = VirtualKey.Number1 + i,
                    Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
                    DisplayName = $"Show {page.DisplayName()} Sidebar",
                    Action = () => { ViewModel.ShowSidebar = true; SetSidebarPage(page); },
                };
            }

            // TODO: Reserved shortcuts still to implement (Chrome & Firefox reserve these):
            // Ctrl+Shift+W  — Close window (Chrome & Firefox)
            // Ctrl+Shift+N  — New private window (Chrome); Firefox uses Ctrl+Shift+P
            // Ctrl+F4       — Close tab (Chrome, alternative binding)

            // Build dispatch index and register XAML KeyboardAccelerators.
            foreach ((string id, ShortcutEntry entry) in Shortcuts)
            {
                if (entry.Action == null)
                    continue;

                ShortcutOverrides.RegisterDefault(id, entry.DisplayName, new KeyCombo(entry.Key, entry.Modifiers));

                // Key and modifiers are set from the effective bindings below.
                var accel = new KeyboardAccelerator { Key = entry.Key, Modifiers = entry.Modifiers };
                accel.Invoked += (s, e) =>
                {
                    // While a recorder captures, or when the entry's gate says
                    // off, decline (Handled stays false) so the keystroke
                    // keeps routing — to the recorder, a text box, the page.
                    if (ShortcutRecorderBox.AnyCapturing || !IsShortcutAvailable(entry))
                        return;
                    entry.Action();
                    e.Handled = true;
                };
                RootGrid.KeyboardAccelerators.Add(accel);
                entry.Accelerator = accel;
            }

            ApplyEffectiveShortcutBindings();

            ShortcutOverrides.WatchForExternalChanges();
            ShortcutOverrides.Changed += ApplyShortcutOverrides;
            EntityShortcuts.Changed += RebuildEntityAccelerators;
            ViewModel.TabGroups.CollectionChanged += OnTabGroupsChangedForShortcuts;
            RebuildEntityAccelerators();
        }

        /// <summary>
        /// A deleted group's shortcut frees its chord (e.g. Ctrl+Shift+D back
        /// to Mark as Done): refresh so every window rebuilds its bindings.
        /// </summary>
        private void OnTabGroupsChangedForShortcuts(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            // Restoring a snapshot clears the list, and a reset doesn't say what went.
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset
                || e.OldItems?.OfType<TabGroupViewModel>().Any(vm => !string.IsNullOrEmpty(vm.Model.KeyboardShortcut)) == true)
                _ = DispatcherQueue.TryEnqueue(EntityShortcuts.Refresh);
        }

        private void ApplyShortcutOverrides()
        {
            ApplyEffectiveShortcutBindings();
            RebuildEntityAccelerators();
            BuildMainMenu();
        }

        /// <summary>
        /// Rebuilds the dispatch index, the accelerators and the recorder
        /// conflict index from the effective bindings. Each chord gets one
        /// owner: shortcuts still on their default claim first, then rebound
        /// ones. A stored override that collides (written by an older build or
        /// another process) is left inactive rather than silently shadowing,
        /// or displacing, a reserved shortcut.
        /// </summary>
        private void ApplyEffectiveShortcutBindings()
        {
            ShortcutsByKeyCombo.Clear();
            EntityShortcuts.ClearBuiltins();

            var rebound = new List<(ShortcutEntry Entry, KeyCombo Combo)>();
            foreach (BuiltinShortcutInfo info in ShortcutOverrides.Registry)
            {
                if (!Shortcuts.TryGetValue(info.Id, out ShortcutEntry? entry) || entry.Action == null)
                    continue;
                KeyCombo effective = ShortcutOverrides.GetEffective(info.Id, info.DefaultCombo);
                if (effective == info.DefaultCombo)
                    ClaimShortcutCombo(entry, effective);
                else
                    rebound.Add((entry, effective));
            }
            // Reserved rebound shortcuts claim before the others (the sort is
            // stable), so two colliding overrides never leave a reserved one inactive.
            foreach ((ShortcutEntry entry, KeyCombo combo) in rebound.OrderByDescending(r => r.Entry.IsReserved))
                ClaimShortcutCombo(entry, combo);
        }

        private void ClaimShortcutCombo(ShortcutEntry entry, KeyCombo combo)
        {
            entry.Key = combo.Key;
            entry.Modifiers = combo.Modifiers;
            bool free = !ShortcutsByKeyCombo.ContainsKey((combo.Key, combo.Modifiers));
            if (free)
            {
                ShortcutsByKeyCombo[(combo.Key, combo.Modifiers)] = entry;
                // Feed the recorder conflict check; identical across windows.
                EntityShortcuts.RegisterBuiltin(combo, entry.DisplayName);
            }
            else
            {
                OrionBackend.LogWarning($"Shortcut {combo.ToDisplayString()} for \"{entry.DisplayName}\" is already taken; ignoring it");
            }
            if (entry.Accelerator != null)
            {
                entry.Accelerator.Key = combo.Key;
                entry.Accelerator.Modifiers = combo.Modifiers;
                entry.Accelerator.IsEnabled = free;
            }
        }

        // Chrome-focus accelerators for entity shortcuts (tab groups /
        // profiles); web-view focus reaches them through OnEngineUnhandledKey
        // → DispatchShortcut instead. Rebuilt whenever an entity shortcut
        // changes; combos taken by built-in shortcuts are skipped (built-ins win).
        private readonly List<KeyboardAccelerator> _entityAccelerators = [];

        private static readonly KeyCombo MarkTabDoneDefault =
            new(VirtualKey.D, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift);

        /// <summary>
        /// Mark as Done arrived after tab groups could already use its chord:
        /// a group shortcut on the same chord (default or rebound) keeps it,
        /// and Mark as Done stays unbound until that group lets go.
        /// </summary>
        private void SyncMarkTabDoneBinding()
        {
            if (!Shortcuts.TryGetValue("MarkTabDone", out ShortcutEntry? entry))
                return;

            KeyCombo combo = ShortcutOverrides.GetEffective("MarkTabDone", MarkTabDoneDefault);
            (VirtualKey, VirtualKeyModifiers) key = (combo.Key, combo.Modifiers);
            bool takenByEntity = EntityShortcuts.CandidateCombos(ViewModel).Contains(combo);
            bool wasDeferred = entry.Key == VirtualKey.None;

            if (takenByEntity)
            {
                entry.Key = VirtualKey.None;
                entry.Modifiers = VirtualKeyModifiers.None;
                if (ShortcutsByKeyCombo.TryGetValue(key, out ShortcutEntry? owner) && owner == entry)
                    _ = ShortcutsByKeyCombo.Remove(key);
                entry.Accelerator?.IsEnabled = false;
                EntityShortcuts.UnregisterBuiltin(combo, entry.DisplayName);
            }
            else
            {
                entry.Key = combo.Key;
                entry.Modifiers = combo.Modifiers;
                // Another built-in may hold the chord (a colliding override);
                // then it stays inactive, as ApplyEffectiveShortcutBindings left it.
                bool free = !ShortcutsByKeyCombo.TryGetValue(key, out ShortcutEntry? owner) || owner == entry;
                if (free)
                {
                    ShortcutsByKeyCombo[key] = entry;
                    EntityShortcuts.RegisterBuiltin(combo, entry.DisplayName);
                }
                if (entry.Accelerator != null)
                {
                    entry.Accelerator.Key = combo.Key;
                    entry.Accelerator.Modifiers = combo.Modifiers;
                    entry.Accelerator.IsEnabled = free;
                }
            }

            if (wasDeferred != takenByEntity && MenuButton.Flyout != null)
                BuildMainMenu();
        }

        internal void RebuildEntityAccelerators()
        {
            SyncMarkTabDoneBinding();

            foreach (KeyboardAccelerator accel in _entityAccelerators)
                _ = RootGrid.KeyboardAccelerators.Remove(accel);
            _entityAccelerators.Clear();

            foreach (KeyCombo combo in EntityShortcuts.CandidateCombos(ViewModel))
            {
                if (ShortcutsByKeyCombo.ContainsKey((combo.Key, combo.Modifiers)))
                    continue;
                var accel = new KeyboardAccelerator { Key = combo.Key, Modifiers = combo.Modifiers };
                accel.Invoked += (s, e) =>
                {
                    if (ShortcutRecorderBox.AnyCapturing || IsCommandPaletteOpen)
                        return;
                    e.Handled = EntityShortcuts.Dispatch(combo, ViewModel);
                };
                RootGrid.KeyboardAccelerators.Add(accel);
                _entityAccelerators.Add(accel);
            }
        }

        /// <summary>
        /// Dispatches a key combo through the shortcut table.
        /// If reservedOnly is true, only reserved shortcuts are matched.
        /// Returns true if a matching shortcut was found and executed.
        /// </summary>
        private bool DispatchShortcut(VirtualKey vk, VirtualKeyModifiers modifiers, bool reservedOnly = false)
        {
            if (ShortcutRecorderBox.AnyCapturing)
                return false;
            if (ShortcutsByKeyCombo.TryGetValue((vk, modifiers), out ShortcutEntry? entry)
                && entry.Action != null
                && (!reservedOnly || entry.IsReserved)
                && IsShortcutAvailable(entry))
            {
                entry.Action();
                return true;
            }
            // Entity shortcuts (tab groups / profiles) are page-first, never reserved.
            return !reservedOnly && !IsCommandPaletteOpen && EntityShortcuts.Dispatch(new KeyCombo(vk, modifiers), ViewModel);
        }

        private bool IsShortcutAvailable(ShortcutEntry entry) =>
            (!IsCommandPaletteOpen || entry.WorksInCommandPalette) && entry.IsEnabled?.Invoke() != false;

        /// <summary>
        /// The command bar's hook for key combos it does not use itself: runs
        /// the built-in shortcut bound to the combo if it works inside the bar
        /// (New Tab / Command Bar, at their current bindings).
        /// </summary>
        private bool DispatchCommandPaletteShortcut(VirtualKey vk, VirtualKeyModifiers modifiers)
        {
            if (ShortcutRecorderBox.AnyCapturing
                || !ShortcutsByKeyCombo.TryGetValue((vk, modifiers), out ShortcutEntry? entry)
                || entry.Action == null
                || !entry.WorksInCommandPalette
                || entry.IsEnabled?.Invoke() == false)
            {
                return false;
            }
            entry.Action();
            return true;
        }

        /// <summary>
        /// Called before a key event reaches the engine.
        /// If the key matches a reserved shortcut, executes the action and returns true
        /// so the engine never sees the event (web pages cannot override it).
        /// </summary>
        internal bool OnEngineReservedKey(VirtualKey vk, VirtualKeyModifiers modifiers)
        {
            // WebKit's own Esc-exits-fullscreen handling never fires on the
            // Windows port (the web process only reacts to KeyDown events and
            // this port delivers RawKeyDown), so exit element fullscreen from
            // the UI process — mirroring WebKitGTK's WebKitWebViewBase. Both
            // engines route here (CEF via OnPreKeyEvent → reservedKeyEvent).
            // With prevent_escape_from_exiting_fullscreen on, Esc stays with
            // the page; F11 remains the reserved exit.
            if (vk == VirtualKey.Escape && modifiers == VirtualKeyModifiers.None && _elementFullscreenWebView != null
                && !GetPreventEscapeFromExitingFullscreen())
            {
                _elementFullscreenWebView.RequestExitElementFullscreen();
                return true;
            }
            if (vk == VirtualKey.Escape && modifiers == VirtualKeyModifiers.None && FindBar.IsOpen)
            {
                CloseFindBar();
                return true;
            }
            return DispatchShortcut(vk, modifiers, reservedOnly: true);
        }

        /// <summary>
        /// Called by the engine when the page did not handle a key event.
        /// Dispatches to the shared shortcut action table.
        /// </summary>
        internal bool OnEngineUnhandledKey(VirtualKey vk, VirtualKeyModifiers modifiers) => DispatchShortcut(vk, modifiers);
    }
}

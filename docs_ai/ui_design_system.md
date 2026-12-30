# UI design system and the two layouts

The 0.6 redesign gives Orion a "sidebar layout" (design direction B): the
address bar, favourites, pinned tabs and today's tabs live in a sidebar on a
window tinted with the active space's colour, the top strip shrinks to
navigation + page title + page actions, and the page sits in a rounded frame.
Top tabs is the same design with the tabs above the page.
This note covers where that lives and the rules for extending it.

## Layout modes

- `TabLayout` (core enum, `settings::tabs::tab_layout`): `vertical` = 3 is the
  sidebar layout, `standard` = 1 is Top tabs. `compact` = 2 (tabs squeezed into
  the title bar) is gone: `MainWindowViewModel.TabLayoutFromSetting` shows
  profiles saved with it as Top tabs, so read the setting through that.
- **Windows default is `vertical`.** Every reader and writer of the key passes
  `(int)TabLayout.vertical` as the default (`MainWindowContent.xaml.cs`,
  `MainWindowViewModel.OnTabLayoutChanged`, `SettingsPage.Tabs.cs`); keep them
  in step, like `AppUpdater.DefaultEnabled`.
- **One-time migration (0.6):** profiles without
  `settings::appearance::sidebar_layout_migrated` are switched to the sidebar
  layout once at startup and the flag is written; after that the user's choice
  stands.
- **One set of controls, two sets of hosts.** `ApplyLayout`
  (`Views/MainWindowContent.SidebarLayout.cs`) moves the address pill, the
  navigation, page and action buttons and the space dots between `Border` hosts
  in the sidebar / title bar and in `TopTabsLead` / `TopToolbar`. The colours,
  window tint, page frame, favourites and flows are the same in both. Don't
  build a second copy of a control for one layout.
- **Top tabs** (`Views/MainWindowContent.TopTabs.cs`): title bar = sidebar
  toggle, space dots, favourites, tabs; toolbar row under it = navigation,
  address, actions. The sidebar starts hidden and holds bookmarks, the reading
  list and tab groups, never the tabs (`SetSidebarPage`).
- **Bookmarks bar** (`Views/MainWindowContent.BookmarksBar.cs`): an optional
  second row in `TopToolbar`, Top tabs only, off by default
  (`show_top_tabs_bookmarks_bar`). The core's `show_bookmarks_bar` is not used:
  earlier versions saved it as on for everyone. The favourite tiles next to the
  tabs have their own `show_top_tabs_favorites`.
- `TopTabStrip` is a plain ListView over `_topTabs`, a mirror of the tab tree.
  Dragging reorders the mirror, then `MainWindowViewModel.MoveTab` changes the
  tree and saves it, and `SyncTopTabs` brings the mirror back in line. Tab
  widths are set on the containers, not on `BrowserTab`: windows that show the
  same saved space share its tabs.
- **Title bar clicks:** WinUI's `TitleBar` marks its whole content as clickable,
  which would leave nowhere to drag the window. `UpdateTitleBarRegions` replaces
  that with the parts in `SidebarTitleBarParts` / `TopTabsTitleBarParts`. A new
  title bar button must sit inside one of those, or clicks on it drag the window.

## Tokens: `Orion/Theme.xaml`

- Merged after `Styles.xaml` in `App.xaml`. `Styles.xaml` holds the older
  control styles; new colours, radii and component styles go in `Theme.xaml`.
- Every brush is defined in **all three** theme dictionaries (`Default` = dark,
  `Light`, `HighContrast`). A key missing from one dictionary throws at runtime
  in that theme. HighContrast values use `SystemColor*` resources.
- Use `{ThemeResource ...}` in XAML. Elements built in code should get a
  `Style` from `Theme.xaml` (styles resolve ThemeResource per element) rather
  than looking a brush up by key; where a brush must be looked up in code, pick
  the dictionary from the element's `ActualTheme` and
  `AccessibilitySettings.HighContrast`.
- Window colour: an opaque mix of the space colour into the base
  (`SpaceColors.Mix`, 14% dark / 10% light), set on `SpaceTintLayer`.
- Selected text in Orion's own text fields: `TextControlSelectionHighlightColor`
  in `MainWindowContent.xaml`, set to the space colour by `UpdateTextHighlight`.
  WinUI draws selected text white and ignores alpha, so
  `SpaceColors.TextHighlight` darkens the lighter colours to 4.5:1. Popups
  outside the window's tree need it handed over (`CommandPalette`, `PopupDialog`).

## Icons

- New UI uses **Phosphor** icons (`Orion/Assets/Fonts/Phosphor*.ttf`, MIT;
  licence in `Phosphor-LICENSE.txt` next to them). Glyph constants live in
  `Utilities/PhosphorIcons.cs`. Older surfaces still use Segoe Fluent/MDL2.
- Site badges (letter tiles for sites without a favicon): `Utilities/SiteBadges.cs`.

## Command bar

- `Controls/CommandPalette` (Ctrl+T new-tab mode, Ctrl+K replace mode), wired in
  `Views/MainWindowContent.CommandPalette.cs`. Ranking is pure logic in
  `ViewModels/CommandPaletteSearch.cs` with tests in `UnitTest/`.
- It is a windowed `Popup` (draws above the web HWND). While it is open, window
  shortcuts must not act on the page or tabs behind it.

## Starter favourites

- `Utilities/StarterSites.cs` is the single list shown on the start page and in
  the sidebar while a profile has no bookmarks-bar sites and no history.

## Rounded page frame

- `HwndHostPanel.ContentCornerRadius` clips the hosted web view HWND with a
  window region (`SetWindowRgn`); `IsContentCornerRadiusSuppressed` squares it
  for element (video) fullscreen.

## Mark as Done

A done tab (`BrowserTab.IsDone`) stays in its list, crossed out and with its
page unloaded. The code is in `MainWindowViewModel.DoneTabs.cs`.

- **Coming back:** showing a tab clears the mark (`ReviveActiveTab`), so the
  active tab is never a done one. Anything that picks a tab for the user
  (closing, restoring, Ctrl+Tab) skips done tabs: use `NextOpenTab` or
  `FirstOpenTab`.
- **Saving:** the core has no field for it, so the tab IDs are in the setting
  `settings::tabs::done_tab_ids`. The database reuses the IDs of deleted rows:
  code that deletes or creates tab rows must call `ForgetDoneTabs`.
- **Closed instead:** built-in and empty pages, and favourites' tabs, which
  have no row.

## Nested tabs ("flows")

Users see the name "flows" (Settings, README); code says nested tabs. The
setting key is still `settings::tabs::show_nested_vertical_tabs`.

- **When a tab nests:** only with the setting on, and only when a page opened it (`CreateNewTab(..., opener:)`). Ctrl+T, bookmarks,
  favourites and history pass no opener. Pinned tabs and favourites' tabs never
  have nested tabs.
- **Rows:** `NestedTabRows.Build` turns the tree into a flat list of visible
  rows with an indent (`IndentStep`, at most `MaxIndentLevel` levels) and a
  count. `SyncSidebarTodayTabs` puts it in `VerticalTabStrip`. Top tabs uses
  the same rows side by side, with folded tabs shown (`showFolded`).
- **Lines in Top tabs:** one line runs under a whole flow, from the top-level
  tab's badge to its last nested tab. `NestedTabRows.FlowSegments` says which
  piece a tab draws and `ApplyTopTab` shapes it.
- **Lines in the sidebar:** drawn on the `NestedTabLines` canvas over the list, because
  TreeViewItem clips its content and a line inside a row can't reach the next
  one. All rows must have the same height: `DrawNestedTabLines` divides the
  list's height by the number of rows. If the row template's height or padding
  changes, check the lines.
- **Saving:** a new row is created flat, then `MoveTab` sets its parent and
  place. The core's create with a parent would put it first, not last. Folding
  is saved by `SetTabCollapsed`. Deleting a tab moves its children up in its
  place, both in `TabGroup.RemoveTab` and in the core, and the core's undo does
  not put them back: `UndoCloseTab` does.

## Motion

- Animations stay under ~250 ms, never block input, and are skipped when
  `UISettings.AnimationsEnabled` is false.

## Settings page columns

Each Settings category is a `ScrollViewer` holding a `Controls/SettingsColumn`,
which centers its children in one column of at most 780 px. Don't put an
element with `MaxWidth` and stretch alignment straight inside a `ScrollViewer`:
the `ScrollViewer` uses its desired width as the scroll width and centers it a
second time, which can push the right side out of view. In narrow windows the
category list shrinks to icons (`SettingsPage.UpdatePaneForWidth`) and wide
controls move under their text (`SettingsRow.UpdateContentPosition`).

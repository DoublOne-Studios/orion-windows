# UI design system and the sidebar layout

The 0.6 redesign gives Orion a "sidebar layout" (design direction B): the
address bar, favourites, pinned tabs and today's tabs live in a sidebar on a
window tinted with the active space's colour, the top strip shrinks to
navigation + page title + page actions, and the page sits in a rounded frame.
This note covers where that lives and the rules for extending it.

## Layout modes

- `TabLayout` (core enum, `settings::tabs::tab_layout`): `standard` = 1,
  `compact` = 2, `vertical` = 3. **`vertical` is the sidebar layout.**
- **Windows default is `vertical`.** Every reader and writer of the key passes
  `(int)TabLayout.vertical` as the default (`MainWindowContent.xaml.cs`,
  `MainWindowViewModel.OnTabLayoutChanged`, `SettingsPage.Tabs.cs`); keep them
  in step, like `AppUpdater.DefaultEnabled`.
- **One-time migration (0.6):** profiles without
  `settings::appearance::sidebar_layout_migrated` are switched to the sidebar
  layout once at startup and the flag is written; after that the user's choice
  stands.
- `Views/MainWindowContent.SidebarLayout.cs` switches the chrome between the
  classic layouts and the sidebar layout: it moves `AddressCluster` between
  `TitleAddressHost` (title bar) and `SidebarAddressHost` (sidebar), swaps
  chrome button styles, and owns favourites tiles, pinned/Today lists, space
  dots, the window tint and the page frame. Classic layouts must keep working.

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

## Nested tabs ("flows")

Users see the name "flows" (Settings, README); code says nested tabs. The
setting key is still `settings::tabs::show_nested_vertical_tabs`.

- **When a tab nests:** only in the sidebar layout with the setting on, and only
  when a page opened it (`CreateNewTab(..., opener:)`). Ctrl+T, bookmarks,
  favourites and history pass no opener. Pinned tabs and favourites' tabs never
  have nested tabs.
- **Rows:** `NestedTabRows.Build` turns the tree into a flat list of visible
  rows with an indent (`IndentStep`, at most `MaxIndentLevel` levels) and a
  count. `SyncSidebarTodayTabs` puts it in `VerticalTabStrip`, always with
  `FlatVerticalTabTemplate`; the classic layouts keep the real tree.
- **Lines:** drawn on the `NestedTabLines` canvas over the list, because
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

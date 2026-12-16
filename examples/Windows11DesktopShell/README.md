# Windows 11 Desktop Shell example

Start, the taskbar and desktop shortcuts use the same themed symbol when an application has no image. A lower-left arrow identifies shortcuts and leaves the upper-right corner free for dependency status. Files and folders retain their own icons. Changing the artwork preserves keyboard focus and the running indicators.

When Start finds no matching apps, press Enter to select the query and type to replace it.

Start shares the taskbar pin list. Right-click an application in Start to pin or unpin it. Only applications in the current catalog appear above quick actions. Pinned apps and search results share a grid that fits two columns on a 320 DIP desktop and three on wider desktops.

Drag from empty desktop space to select icons. Hold the pointer near either side to scroll across columns. Release to keep the selection or press Esc to clear it. Hold Ctrl, Meta or Shift when starting the drag to keep earlier selections. After a drag, Shift-click extends the range from the first selected icon.

Press F5 on the wallpaper or a desktop icon to refresh the desktop. Page Up and Page Down move through desktop icons by visible columns. If the final column is short, moving back with an arrow or page key restores the original row. Hold Ctrl and use the arrow keys, Page Up, Page Down, Home or End to move focus without changing the selection. Press Ctrl+Space to add or remove the focused icon. Press Shift+F10 to open the selection menu. With no selection, Shift+F10 selects the focused icon and opens its menu. Press Alt+Enter to inspect one selected item. Both shortcuts work from the wallpaper after dragging a selection. Alt+double-click an icon to view file or folder properties or application details without opening it. On a workspace desktop, select one file or folder and press F2 or choose Rename from its context menu. The shell delegates DesktopEntryAction.Rename to the host for the name prompt and validation. Use F2 and Delete without modifiers. Copy and cut apply only when every selected item is a file or folder. Hiding desktop icons clears the selection. On a workspace desktop, Ctrl+V pastes into the selected folder if it is the only selected item. Otherwise it pastes onto the desktop. Folder menus show Paste only for a single folder on a workspace desktop.

Click a desktop icon, then Shift-click another icon to select the range between them. Hold Shift and use the arrow keys, Home or End to adjust the same range. Reverse direction to shrink it. Hold Ctrl or Command with Shift to add a range. Shrinking that range keeps icons selected before you started. Release the modifiers to keep the new selection before adding another range.

With focus on the wallpaper or a desktop icon, type a name to reveal a matching icon. Pause for more than one second to start a new lookup. Typing moves focus and preserves the selection. Press Space to select the focused icon or Enter to open it.

When a title search in a grouped taskbar menu misses, the focused row shows “No matching windows”. Enter and Space leave the menu open. Use Backspace to correct the query, type a new title or use the arrow keys to select a window.

If Task View has no windows to show, press Esc, Alt+Left, the browser Back key or the mouse Back button to dismiss the message and return to the button in Start or on the taskbar. Start stays open and keeps your search.

Hover over the taskbar date to see the full date and host time zone. If the tray shortened a custom date, the tooltip also shows the original format.

Quick settings shows the host clock beside the heading and the full date below it. Below 300 DIP in height, the date shares a row with the clock and wraps as needed. The heading returns when the desktop grows taller. On desktops at least 384 DIP wide and less than 360 DIP tall, quick actions use two columns. Below 480 DIP wide, the two-column buttons use tighter spacing. As the desktop height grows from 300 to 400 DIP, the panel narrows from 500 to 340 DIP, limited by the available width. Left and Right move across a row, while Up and Down stay in the same column. If a workspace-only action disappears while focused, focus moves to the next available action. The taskbar button exposes the time, full date and available host time zone to screen readers.

On a workspace desktop, open the taskbar clock and choose **Time & language** to change date and time formats. SSH desktops omit this action.

When the taskbar fills up, use the arrows beside the applications to reveal the next or previous group without switching windows. The arrows appear when the application strip overflows and can fit at least one 46 DIP button plus both arrows. Below 354 DIP, the clock opens quick settings without a separate glyph when multiple apps are present. Wheel and keyboard controls remain available.

Press F6 or Shift+F6 to move forward or backward between the desktop, Start, taskbar applications and quick settings. The desktop prefers a selected icon. The taskbar prefers the active application and skips an empty strip. With an application button focused, type part of an app name to reveal it. Press Enter to activate the button. Moving focus does not open a panel or activate an application.

Press Esc, Alt+Left, the browser Back key or the mouse Back button in Quick settings to return focus to the tray.

Select the clock or settings icon to see the full host date, time zone and current UTC offset in Quick settings. If host time becomes unavailable, the zone disappears even while the panel remains open. Escape returns focus to the shared tray button.

Use Left and Right to move between Start, the taskbar applications and the system tray. Within the application list, Home and End move to the first and last application.

When another document needs attention, its indicator stays visible beside the active app indicator. Nested dialogs on the current document do not trigger a separate reminder.

The window hosting the active dialog carries the current-window dot. A background window with a pending dialog carries an exclamation point. Select it to return to the dialog. Its close action becomes available once the dialog is resolved.

On the taskbar, focus an application with multiple windows and press Up to open its window list. The active window receives focus when the list opens. If the group is inactive, the list prefers a window with a pending dialog, then a visible window. A dot marks the active window and a minus sign marks minimized windows in both the window list and the Close submenu. Moving focus leaves these indicators in place. Type part of a title, then press F3 or Shift+F3 to cycle through matches. Press Enter to activate the selected window.

On the taskbar, use Page Up and Page Down to move focus through applications one page at a time. The same keys page through grouped windows and the Close submenu without activating or closing a window. In either list, press Home or End to focus the first or last window.

In short windows, Start shows the number of matching apps in place of the search icon. Taller windows show the count in the results heading.

In Start, press Ctrl+F to select the current search text. From a result, type to extend the query or press Backspace to remove its last character and resume editing. If the ready-only filter hides all matches, press Down to focus Display settings, then Enter to open it or Up to resume searching. Alt+Left, the browser Back key or the mouse Back button clears any text first (including spaces), then returns from All apps to pinned apps. Esc closes Start.

This project is a self-contained external RelaxKonOS desktop shell. It intentionally references only
`RelaxKonOS.Shell`; it does not depend on the Client project or its service container.

The example demonstrates:

- a taskbar window picker that reads current titles through `IShellActions.GetTaskbarWindows` and activates the selected window by ID, including minimized windows.

- the host's active wallpaper (including synchronized custom images), wallpaper-label foreground and the shared `TextBlock.desktop-label` shadow style, live desktop entries, and a desktop context menu owned by the wallpaper surface below the icons and the window host — never by a surface that contains the window host, or a right click inside an application window would answer with the desktop menu;
- a centered taskbar, live All apps menu, clock, and quick-settings flyout;
- Start search shows exact matches first. Separate keywords with spaces to match the app name, ID and description in any order. Press Down to focus the first result, use arrow keys to move between tiles, and press Enter to launch. Home and End reach the first and last results. When the last row is short, Up and Page Up return to the column you came from. Up from the first row returns to the search box. From a result, press Ctrl+A or Command+A to replace the current query. If the ready-only filter hides every match, Up and Down move between search and Display settings. Escape closes Start and restores focus to its opener.
- shell actions for settings, display settings, desktop refresh, and Show Desktop;
- correct registration of normal-window, full-screen-window, overlay, and input-backdrop surfaces;
- work-area reporting that reserves the taskbar.
- Shell API 1.10 direct navigation from hidden search results to the readiness filter, workspace desktop folder creation (Ctrl+Shift+N), stepped wheel navigation, desktop/taskbar projections and pin actions, bulk desktop selection, marquee selection, modifier-click, shortcut badges, and stable icon controls during selection updates;
- host-provided application artwork on desktop entries, with `iconGlyph` used only as the fallback;
- detailed vector desktop icons for a computer, folder, document, and recycle bin.

Build from the repository root:

```powershell
dotnet build examples/Windows11DesktopShell/RelaxKonOS.Example.Windows11DesktopShell.csproj
```
如果已由 IDE 或 `dotnet build` 编译过同一 `Debug` 配置，可跳过重新编译，直接根据 `manifest.json` 打包已有输出：

```bash
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/Windows11DesktopShell --configuration Debug --no-build
```
The generated `.roapp` contains this layout:

```text
Windows11DesktopShell/
  manifest.json
  lib/net10.0/RelaxKonOS.Example.Windows11DesktopShell.dll
  lib/net10.0/Localization/
    en-US.json
    zh-CN.json
    ja-JP.json
```

Open the generated `.roapp` with the RelaxKonOS App Installer. After updating this sample, reinstall
the new package before selecting it from Personalization. The selection records the package ID and
version, so it remains available after restarting the client as long as the package is installed.
Personalization intentionally has no local-folder installation action. See
[`docs/desktop/RelaxKonOS.ExternalShellPackages.md`](../../docs/desktop/RelaxKonOS.ExternalShellPackages.md)
for validation, signing, and loading details.

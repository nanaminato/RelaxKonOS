# Help Center example

The opening guide shows how to use two windows side by side. Search for “Snap right” to jump to the step. A matching phrase takes priority over the same words scattered across a paragraph. Press Down or Up immediately after typing to reach the first or last result. If nothing matches, focus stays in the search field.

This development package registers the `help` URI scheme and opens offline multilingual Markdown guides in one reusable window.

In a narrow window, choose Contents to open search and select the current query. Press Ctrl+F / ⌘F to search guides in the selected language. Guides matching all terms in the title appear first. Search also covers paragraphs, headings, list items and code, ignoring formatting markers. Results that rely on body text show up to two lines of context. Open one to jump to the matching passage. Use the arrows beside the match count, or press F3 for the next matching passage and Shift+F3 for the previous one. Both wrap around. Separate keywords with spaces in any order. For example, “Docker uninstall” finds “Uninstall Docker”. In the search box, press Enter to open the highlighted first match. Press ↓ or ↑ to focus the first or last result, then press Enter to read the selected guide. With an empty search box, press ↓ to browse the contents. Press ↑ on the first item or ↓ on the last search result to return to the search box and select the query. While reading, press Escape to dismiss highlights and passage controls without losing your search or reading position. After opening a title match or dismissing highlights, press F3 or Shift+F3 to search forward or backward from the current reading position. In the search box or results, Escape clears the search. With an empty search, press Escape to resume reading at the saved position and use the paging keys immediately. Press Ctrl+F / ⌘F while reading to resume your search. Press F6 or Shift+F6 to switch between contents and the guide. Choose Copy code to copy the entire block and see the result beside the button. Select text to copy a smaller fragment. Ctrl+A selects just that block. Escape clears the selection and returns to the guide. Use Page Up and Page Down to scroll, or Home / Ctrl+Home and End / Ctrl+End to jump to the beginning and end.

Use Back and Forward, Alt+Left and Alt+Right, mouse side buttons, or the browser navigation keys to revisit guides. Your search and reading position in each guide are preserved. Changing languages clears navigation history.

In the results, type or paste to append to the query. Use Ctrl+A (⌘A on macOS) to select the query, Backspace to delete a character, or Ctrl+Backspace (Option+Backspace on macOS) to delete a word. Use the system Undo and Redo shortcuts from the results to revise the query. Choose “In this guide” to jump to a heading without adding a history entry. Use the clear button inside the search box to restore the contents. The window remembers a separate reading position for each guide in each language until you close it.

Examples:

```text
help://guide/desktop/folders?lang=en
help://guide/desktop/windows?lang=en
help://guide/docker/install?lang=en
help://guide/docker/uninstall?lang=zh-CN
```

Build and install it from the repository root:

On Linux, macOS, or another POSIX shell:

```bash
export RELAXKONOS_DEV_TOKEN="<pairing-token>"
dotnet run --project Tools/RelaxKonOS.DevCli -- --profile default pack ./examples/HelpCenter --configuration Debug --install
```

On Windows PowerShell:

```powershell
$env:RELAXKONOS_DEV_TOKEN = "<pairing-token>"
dotnet run --project Tools/RelaxKonOS.DevCli -- --profile default pack .\examples\HelpCenter --configuration Debug --install
```

If the same `Debug` configuration was already built by the IDE or `dotnet build`, package its existing output directly from `manifest.json` without recompiling:

```bash
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/HelpCenter --configuration Debug --no-build
```

In PowerShell, use `.\examples\HelpCenter` for the project path instead.

Once installed, choose **Help Center** as the default program for `help` in Settings → Default apps. With no competing `help` handler installed, the Shell selects it automatically.

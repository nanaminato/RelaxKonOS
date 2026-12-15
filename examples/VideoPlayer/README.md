# RelaxKonOS Video Player example

Below 280 DIP, the player reduces the side margins and spacing around the timeline. Volume and speed share a separate row below 480 DIP. Playback buttons keep their hit areas as the window narrows.

This is a Windows `win-x64` development package that uses `LibVLCSharp.Avalonia` 3.10.1 and the official `VideoLAN.LibVLC.Windows` 3.0.24 runtime. The native runtime makes the resulting `.roapp` large (roughly 100 MB), but allows broad codec support without requiring VLC to be installed separately.

For seekable videos, press a number on the top row or numeric keypad to jump through the timeline. **0** returns to the start, **5** goes halfway and **9** goes to 90%. A jump cancels any pending drag and keeps paused playback paused.

Choose a speed beside the volume control during playback or while paused. The menu focuses the current speed. Use the arrow keys and Enter to choose another speed, or press Escape, Alt+Left, the browser Back key or the mouse Back button over a speed to cancel and return to the speed control. Press **Ctrl+Shift+Up** or **Ctrl+Shift+Down** to move one preset at a time between 0.5× and 2×. Select 1× or press **Ctrl+0** to return to normal speed. Each window starts at 1×.

If access is denied, open App permissions, grant server file access and choose **Retry** or press **F5**. Retry requests a fresh playback lease for the same file without reopening the picker. It is also available when the lease service is unavailable.

Select the time to the right of the timeline to switch between total duration and remaining time. Remaining time accounts for playback speed and rounds up to the next second. Elapsed time, seeking and total duration use the original media timeline. Dragging previews the new time. Escape cancels the preview.

Playback is tied to the server connection that opened the video. Switching servers or signing out stops playback, hides the native surface and clears the file name and timeline. Reopen the file on the current connection to play it. A lease that cannot be revoked on its original server expires there without renewal.

Build and package it:

```bash
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/VideoPlayer --runtime win-x64 --configuration Release
```

If the project has already been built in the selected configuration (for example by the IDE), package that output without compiling again:

```bash
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/VideoPlayer --runtime win-x64 --configuration Debug --no-build
```

To install the existing Debug build immediately, enable Developer Mode, set the pairing token, and add `--install`:

```powershell
$env:RELAXKONOS_DEV_TOKEN = "<pairing-token>"
dotnet run --project Tools/RelaxKonOS.DevCli -- --profile default pack .\examples\VideoPlayer --runtime win-x64 --configuration Debug --no-build --install
```

Paused and stopped states appear beside the file name. Pausing keeps the picture at the same height. If a speed change fails, the player shows the error on a separate line.

While the player has focus, press **Ctrl+P** or the media play/pause key to pause or resume. The media stop key stops playback. Use **Ctrl+Left** or **Ctrl+Right** anywhere in the player to skip five seconds. The skip buttons and the arrow keys on the timeline use the same step. Use the volume slider or press **Ctrl+Up** or **Ctrl+Down** to change this window’s volume by five percentage points. Press **Ctrl+M** to mute and restore the last audible level. Each window keeps its volume, mute setting and time display when you open another file. New windows start with total duration.

Launch Video Player and select **Open video** or press **Ctrl+O** (**⌘O** on macOS) to choose a server file. Cancel to stay on the start screen. A selection starts playback in the same window. The playback header and the same shortcut also let you choose another video. Cancelling keeps the current player and its position. While the file picker or app permissions are pending, Retry stays visible but disabled and F5 cannot retry the previous file. On cancellation, keyboard focus returns to the initiating button if focus has not moved elsewhere. Selecting another file releases the previous playback lease. RemoteExplorer also supports **Open with → Video Player**. If access is denied, choose **App permissions** and grant server file reading. In the player, press **F5** to retry the current file. On the start screen, choose **Open video** to pick a file.

On a normal close, the player stops VLC and detaches it from the video surface before the host removes the window. Forced teardown uses the window closure notification to release the remaining playback session.

The example plays the authorized server file through a host-renewed, single-file HTTP media lease. The URL supports HTTP Range requests for seeking and expires automatically when the player closes or the host stops renewing it.

The timeline shows elapsed time and duration. Drag to preview the time, then release to seek. Press Esc or move focus away from the timeline to cancel a drag. If you use the arrow keys or Ctrl+Left and Ctrl+Right while dragging, the player discards the preview and skips five seconds from the current playback position. Seeking is disabled when VLC reports an unknown duration or a non-seekable source, and after playback stops.

On Windows x64, run `dotnet run --project Tests/Client/RelaxKonOS.VideoPlayer.Tests -c Release` from the repository root. The checks use silent PCM over a local file and a temporary loopback HTTP endpoint. They do not exercise server authorization or lease renewal.

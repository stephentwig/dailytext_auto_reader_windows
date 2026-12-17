# Daily Reader for Windows

## [📥 CLICK HERE to DOWNLOAD - WINDOWS PC](https://github.com/stephentwig/dailytext_auto_reader_windows/releases/latest/download/Daily-Reader-Windows.exe)

**Windows 10 and 11** · Runs directly from one file · Requires .NET Framework 4.8 or later

1. Click the download link above.
2. Open your **Downloads** folder and double-click **Daily-Reader-Windows.exe**.
3. Choose a voice and click **Read aloud now**.

If you plan to use the daily schedule, widget at sign-in or voice shortcut, move the file to a permanent folder before setting them up.

Read or listen to today's English scripture and commentary from [Watchtower Online Library](https://wol.jw.org/en/wol/h/r1/lp-e). Schedule a daily reading or keep the scripture on your desktop. This is a Windows companion to [Daily Reader for macOS](https://github.com/stephentwig/dailytext_auto_reader_macos).

![Daily Reader on Windows in light mode with the scripture, commentary, schedule and voice controls](docs/screenshots/reading.png)

*The screenshots use a sample reading and settings. The app fetches the current reading when you open it.*

## Reading and playback

Adjust **Reading speed** and select **Preview voice** to hear a sample. Use **Aa** to change the reading size. The half-filled circle opens **Appearance**. Choose **Light**, **Dark**, or **System** to follow Windows. Your choice applies to both the reader and the widget.

Select **Open wol.jw.org** beside the playback controls to open the displayed day's reading. Scroll below the commentary for the cited Watchtower article and its pictures. Select the article title to open the cited passage.

| Action | Control |
| --- | --- |
| Play, pause or resume | Space in the reading area |
| Stop | Ctrl+. |
| Refresh | Ctrl+R |
| Open playback controls after closing the window | Right-click the Daily Reader icon in the Windows notification area |
| Exit the app | **… → Quit Daily Reader** or the notification area menu |

![Dark mode during Windows speech playback with the progress bar, Pause and Stop controls](docs/screenshots/playback.png)

The reader keeps the last complete text in `%LOCALAPPDATA%\DailyReader\reading.json`. If it shows an earlier saved reading, you can play that copy manually. Scheduled and command-line playback require a reading for the current date. Voices run on-device. If the list is empty, install an English desktop text-to-speech voice in Windows Settings and reopen Daily Reader.

## Schedule a daily reading

Select the pencil beside the time. Enter a local time, choose AM or PM and select **Save**. Use the **Daily schedule** switch to turn playback on or off. The default time is 7:00 AM and the schedule starts off.

Windows Task Scheduler starts the reader in your signed-in session even after you quit. If Windows misses the time while asleep or signed out, the reading can play later that same day when your session is available. The task leaves the PC asleep at the scheduled time. After moving the executable, open it from its new location to update the task. Turn the schedule off before removing the executable.

## Voice shortcut

Select **Voice shortcut** to add **Read me the daily text** to Start and register `dailytextreader://read-today` for your account. You can open that address through another Windows app or automation. On Windows 11, you can set up a spoken phrase that opens the Start shortcut or the address. Recreate the shortcut from the app if you move the executable. [Microsoft's Voice Access shortcut instructions](https://support.microsoft.com/en-us/accessibility/windows/voice-access/use-voice-to-create-voice-access-shortcuts)

## Desktop widget

<p>
  <img src="docs/screenshots/widget-light.png" width="48%" alt="Windows desktop widget in light mode">
  <img src="docs/screenshots/widget-dark.png" width="48%" alt="Windows desktop widget in dark mode">
</p>

Select **Desktop widget** to show the daily scripture and playback controls on your desktop. Drag the top to move it and drag an edge to resize it. The widget stays open when you close the reader window. Select the pin to keep it above other apps. Daily Reader saves the position, size and pin setting in `%LOCALAPPDATA%\DailyReader\widget.json` and brings the widget back on-screen if a monitor is disconnected.

Use **… → Start widget at sign-in** to turn automatic startup on or off. A check mark means the shortcut is installed in your Windows Startup folder. It opens the widget in the background at sign-in, independently of the reading schedule. Closing the widget hides it for this session. You can reopen it from the reader or the notification area. Before uninstalling, turn off automatic startup and the daily schedule.

You can also open the widget or start playback from PowerShell in the folder where you saved the download.

```powershell
& '.\Daily-Reader-Windows.exe' --widget
& '.\Daily-Reader-Windows.exe' --read-today
```

## Build from source

Choose **Code → Download ZIP** on GitHub and extract the archive, or clone this repository. In the folder containing `Build.ps1`, open Windows PowerShell and run the following command. If you're rebuilding, quit Daily Reader first.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
```

The output is `build\Daily Reader.exe`. The build creates an unsigned local executable.

Daily Reader is independently developed. The readings and article pictures come from Watchtower Online Library. The app icon and reading banner come from the [macOS project](https://github.com/stephentwig/dailytext_auto_reader_macos/tree/main/App/Resources), which credits the [Android project](https://play.google.com/store/apps/details?id=com.keisha.dailyreader) for its artwork.

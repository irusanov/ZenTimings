# ZenTimings

![ZenTimings](screenshot.png "ZenTimings")

### Projects used  
[Adonis UI (github)](https://benruehl.github.io/adonis-ui/)  
[RTCSharp (github)](https://github.com/tomrus88/RTCSharp)  
[ryzen_smu (gitlab)](https://gitlab.com/leogx9r/ryzen_smu/)  
[ryzen_nb_smu (github)](https://github.com/flygoat/ryzen_nb_smu)  
[zenpower (github)](https://github.com/ocerman/zenpower)  
[Linux kernel (github)](https://github.com/torvalds/linux)  
[AMD's public documentation](https://www.amd.com/en/support/tech-docs)  
[Open Hardware Monitor](https://github.com/openhardwaremonitor/openhardwaremonitor)  

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). Only release builds made from the public source on GitHub are signed.

### Live Snapshot for one launch

Use `ZenTimings.exe --snapshot-file` (or `--snapshot-file=on`) to write the Live Snapshot using its configured
folder, name, format, sections and minimum write interval. With Advanced Mode active, this also keeps the
hardware refresh timer running when GUI Auto Refresh is off or the window is minimized. Basic Mode can
write the initial snapshot. Explicitly enabling the file at launch defers the automatic update check and release notes
until the next ordinary launch. You can still check for updates from the menu. Required driver setup remains interactive.

Use `--snapshot-file=off` to suppress the file for this launch, including when the saved exporter is on.
Omitting the switch follows the saved GUI setting. Open **File → Live snapshot** or click the status dot
to change the active settings. Clicking OK keeps an unchanged launch override temporary.

Use `--refresh-interval-ms=2000 --snapshot-interval-ms=0` to write after each completed two-second hardware
refresh. The hardware interval accepts 1000–60000 milliseconds. The file interval accepts 0 (each refresh)
or 1000–3600000 milliseconds (minimum time between writes). A skipped hardware read produces no periodic
file update. Launchers can look for the exact token `ZenTimings.SnapshotCadence/1` in the executable's
version-resource Comments field before passing these switches.

A running exporter advertises its current file-on state through the Windows mutex
`Global\ZenTimings.LiveSnapshot.File.<PID>`. This lets a reader find an active file even when the saved
checkbox is off. Readers still check the process image, the local JSON path, schema and sample freshness.

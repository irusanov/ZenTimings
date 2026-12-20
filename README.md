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
write the initial snapshot.

Use `--snapshot-file=off` to suppress the file for this launch, including when the saved exporter is on.
Omitting the switch follows the saved GUI setting. An explicit switch locks the Live Snapshot menu for
this process. Start a new instance to apply a new launch setting.

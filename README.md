# ZenTimings

![ZenTimings](screenshot.png "ZenTimings")

### Export applied timings from a script

Run the WPF executable from an elevated shell with the same drivers as the desktop application.
For example, this PowerShell command writes the timings for every detected memory channel to a UTF-8 JSON file.

```powershell
Start-Process .\ZenTimings.exe -ArgumentList '--export-timings "C:\Captures\applied timings.json"' -Wait -PassThru
```

The destination directory must already exist. Use `--export-timings -` to write one JSON document to redirected
stdout. Each invocation opens the hardware and exits. The JSON includes applied timings and, on DDR4/LPDDR4, the
optional BIOS controller fields for termination, drive strength, setup and voltage. If the table is unavailable,
the per-channel timings are still exported. Module serial numbers and raw register dumps are omitted. Exit status is 0 on success, 1 on a
hardware or output failure, and 2 for invalid arguments. Errors go to stderr. Exporting leaves GUI preferences intact.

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

# Local snapshot pipe

Start the WPF app with `ZenTimings.exe --snapshot-pipe` (or `--snapshot-pipe=on`). Use `--snapshot-pipe=off`
to leave the endpoint closed for this launch. Omission uses the saved **Local named pipe** preference, initially off.
In **File → Live snapshot**, you can change the pipe while the app is running, independently of the export file.
Saving other settings keeps a command-line pipe override temporary.

Explicitly enabling the pipe at launch skips the automatic update check and startup changelog so a client can connect
without dismissing either dialog. The next ordinary launch can show the changelog, and **About → Check for updates**
remains available. Opening the pipe from a saved setting keeps the ordinary startup behavior.

Once its live window has loaded, a client can connect to `\\.\pipe\ZenTimings.Snapshot.<PID>`. Use the PID of the
ZenTimings instance you started or selected. One automation client owns the connection at a time. Turning the pipe
off closes the current connection and releases its requested hardware refresh. Windows clients can check the
`ZenTimings.SnapshotPipe/1` token in the executable's VERSIONINFO Comments before selecting this transport.

## Requests

Both directions use a four-byte little-endian byte count followed by that many UTF-8 bytes, without a BOM or a
terminating newline. Requests are at most 256 bytes, case-sensitive ASCII. Each request receives one JSON document.
Clients should bound their connection and read timeouts. EOF releases the session. An invalid frame closes the
connection. A valid command that cannot be fulfilled returns an `error` string.

| Request | Reply |
|---|---|
| `TIMINGS` | Returns one shareable snapshot containing the cached applied timings for every enabled memory controller, before or during a live subscription. `incomplete_timings` means a controller's timing row is missing or its CAS latency is still zero. `busy` means another refresh or snapshot owns the data. Both errors allow a retry on the same connection. |
| `CONFIGURE 2000 dimm,power_table` | Replaces this client's subscription and returns `instance_id` and the effective hardware timer `interval_ms`. Request 1000â€“60000 ms and any comma-separated selection of `dimm`, `power_table`, `sensors`. Hardware and enabled devices determine the readings available in each group. Live sampling requires Advanced Mode. |
| `LATEST` | Returns `awaiting_refresh` until the first completed pass for this configuration. Subsequent reads return the latest immutable JSON with `snapshot`, `refresh` and effective `interval_ms`. The snapshot contains only the requested reading groups and their metadata. |
| `CAPABILITIES LIVE` | If the configuration reply advertises `capabilities_live: true`, returns one directory of the selected groups from a completed pass. Before configuration it returns `configure_first`, and before the first completed pass it returns `awaiting_refresh`. |
| `PREVIEW dimm,power_table,sensors` | Reads the selected groups from the last completed hardware pass, before or during a subscription. The reply uses the `LATEST` envelope with that pass's instance, sequence, UTC completion time and interval. It returns `awaiting_refresh` before the first complete pass. |
| `RELEASE` | Returns `{"ok":true}`. The connection can request fresh timings or configure another run. Disconnecting also releases the subscription. |

The GUI and live client share the hardware timer. While both request updates, the shorter interval wins. The live
request can keep the sampler active while the GUI is minimized or Auto Refresh is off. On release, the GUI again owns
its cadence. Configuration never writes the GUI settings or Live Snapshot preferences. Timings and live responses omit
serial numbers and raw dumps.

`PREVIEW` leaves the timer, subscription and saved preferences alone. For example, an idle dashboard can preview
`dimm` without starting the sampler. While the pipe is enabled, a successful hardware pass freezes the available
values for all three groups in memory. Each request selects from that pass. If Auto Refresh stops, or the next pass
is still running, the cache retains the previous pass's values and timestamp. Use the completion time to judge freshness.

On DDR4 and LPDDR4, `TIMINGS` also requests the optional `config.ddr4_bios_controller` section from the GUI's
cached BIOS/controller data. This supplies named termination, drive, setup and voltage fields where available.
An unavailable controller table leaves the applied per-channel timings usable and is reported in `unavailable`.
On DDR5 and LPDDR5 the reply contains the ordinary per-channel timings.

The timings snapshot contains one row per controller, including when two DIMMs share a controller. Only the
first cached row for each controller holds its applied timings. If any enabled controller is incomplete, the
pipe returns only the error and a later `TIMINGS` request checks the current cache again.

An example `refresh` object from a live reply is

```json
{"instance_id":"6ffa0399-1ae6-4a20-9084-dbf9e49de389","sequence":42,"completed_at_unix_ms":1797572425560}
```

The sequence advances on each completed hardware pass, including when all values stay the same. Repeated polls of
one pass return identical metadata. Compare sequences only within the same instance ID. A skipped timer tick cannot
advance the sequence. The timestamp dates the end of the hardware pass. Individual chips can convert more slowly.

### Discovering channels at startup

Issue `CAPABILITIES LIVE` once after `CONFIGURE`. Its JSON has `schema`, `schema_version`, `refresh`,
`catalog_revision` and `channels`. Each channel describes an `id`, a display `label`, a `unit` and an RFC 6901
`pointer` rooted at the nested `snapshot` in the corresponding `LATEST` reply. For example, a DIMM's
`dimm/spd-52/vdd_mv` can point to `/readings/dimm/0/vdd_mv` with unit `mV`. The SPD bus address keeps the DIMM
ID stable. The display label uses the same `slot` as the exported reading. A unique JEDEC serial in the cached SPD
and SMBIOS records links the reading to its firmware-reported device locator (e.g. `DIMMB2`). A missing, generic
or duplicate locator, or an ambiguous module identity, leaves the address as the label (e.g. `SPD 0x52`).
The join needs no fresh hardware read or serial export. The same mapping applies to the live file and static SPD.
Firmware-only SPD copies on soldered systems use the recorded APOB slot and have no bus address or live DIMM sensor.
The GUI memory picker and static memory inventory still show the controller slot (e.g. `B2`).
Board sensor IDs use the hardware group and sensor type/index; identical hardware
group names are distinguished by their occurrence within the group. IDs and catalog revisions are scoped to the provider instance.

Successful discovery adds its refresh sequence as `catalog_revision` to `LATEST`. Values and nulls remain in the
same locations as the existing protocol; ordinary polls do not repeat channel definitions. Bind array elements
by their own `id` when reading later samples because a device can disappear or move to another index. A fixed-column
recorder can check stable IDs and units across startup samples, then leave a missing channel empty for the run. An
explicit second discovery takes a new directory from the latest selected pass. A new configuration, release or
disconnect starts over. Clients that skip discovery continue to receive their original envelope.

### Locating a configured Live Snapshot file

For a portable installation, `settings_export.xml` beside `ZenTimings.exe` contains `LiveSnapshotDirectory`,
`LiveSnapshotFileName` (without extension) and `LiveSnapshotFormat`. Blank directory and name select the app
folder and `live_snapshot_device_config`. With JSON selected the default is `live_snapshot_device_config.json`.
Use the directory and name shown in the Live Snapshot dialog for a custom export. A saved location by itself does
not guarantee a current file or a running exporter. Pipe discovery works independently of the file setting.

## Local access

The pipe accepts only connections originating on the same machine and grants access to the Windows account running ZenTimings,
including a local client launched via Windows remoting. To allow a second local
session under a different identity, the launcher can also pass `--snapshot-pipe-reader=<account SID>`. Use the intended
user or group SID. The grant lasts for this process. The client needs read/write data access; connecting to a selected
provider does not require the client to expose an elevated impersonation token. For .NET Framework clients use
`NamedPipeClientStream(".", name, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None)`.
This requests specific rights, including for a secondary account. With a PID-based name, clients that need to establish
the peer's identity should verify the connected server using Windows `GetNamedPipeServerProcessId` and their selected
process handle before trusting its data.

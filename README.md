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

### Snapshot refresh time

JSON snapshots use the `zentimings.snapshot` schema. Since version 1.1, the optional `refresh` object identifies the most
recent completed hardware refresh. It is absent before the first completed pass. For example:

```json
{"instance_id":"6ffa0399-1ae6-4a20-9084-dbf9e49de389","sequence":42,"completed_at_unix_ms":1700000000456}
```

`completed_at_unix_ms` is the number of milliseconds since 1970-01-01 00:00:00 UTC. The example is
2023-11-14 22:13:20.456 UTC. `generated_at` still identifies when the snapshot was serialized. Re-exporting one
pass preserves its stamp. A skipped timer tick does not advance the sequence. Individual sensors can have their own
update intervals. Compare sequences within one instance ID and start a new comparison when ZenTimings restarts.

Consumers can ignore unknown fields within a schema major version. Compatible fields use a minor version bump.
A removed or renamed field, a change of unit, or a change of meaning requires a new major version. When saving
snapshots elsewhere, preserve the schema version and credit [ZenTimings](https://github.com/irusanov/ZenTimings).

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). Only release builds made from the public source on GitHub are signed.

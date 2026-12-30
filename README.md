# UdonMQTT-Bridge

UdonMQTT is a bidirectional MQTT bridge for VRChat worlds, enabling real-time communication between in-world UdonSharp behaviours and external MQTT brokers. UdonMQTT-Bridge is the desktop helper app that runs next to VRChat; the world side is the [UdonMQTT Unity package](https://github.com/Eurofurence-VR/UdonMQTT), whose README covers the world setup, the scripting API and the wire protocol.

![UdonMQTT-Bridge Status tab with a world online](docs/images/bridge-status.png)

---

## Overview

Because VRChat's Udon runtime is heavily sandboxed (no sockets, no HTTP), UdonMQTT uses two OS-level channels to move data in and out of the game:

- **Ingress** (External → VRChat): frames of Note On / Note Off / Control Change events over a virtual MIDI port that VRChat listens to (`--midi=<port>`). See [MIDI Ingress](#midi-ingress).
- **Egress** (VRChat → External): VRChat log file tailing (`Debug.Log` as a write-only serial port). Topics and payloads arrive as escaped text (UdonMQTT 2.6): one log byte per byte of plain text, and nothing in a line that a reader could take for a line break

UdonMQTT-Bridge adds:

- **One-click start/stop** with a live status indicator
- **Live status dashboard** showing connection states and message counters
- **Settings editor** for all configuration options (no manual JSON editing)
- **Tray icon** that shows a connected world and its traffic
- **Persistent console log** with timestamps, auto-scroll, and log rotation
- **Prometheus metrics** polling for real-time observability
- **Update check** that reports a new version on GitHub (can be turned off)

---

## Requirements

- Windows 10/11
- [.NET 8.0 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (Desktop)
- VRChat running locally (for log parsing and MIDI)
- An accessible MQTT broker
- A world with the [UdonMQTT package](https://github.com/Eurofurence-VR/UdonMQTT)
- A virtual MIDI port (e.g. [loopMIDI](https://www.tobias-erichsen.de/software/loopmidi.html) with feedback detection off, see [MIDI Ingress](#midi-ingress)) and VRChat started with `--midi=<port>`


---

## Getting Started

1. Download the latest release and install it:
   - `UdonMQTT-Bridge-<version>-Setup.exe` installs for the current user, without administrator rights, and updates an existing installation. `/S` installs silently, `/D=<folder>` (last argument, no quotes) sets the folder.
   - `UdonMQTT-Bridge-<version>-win-x64.zip` is the portable version: unpack the `UdonMQTT-Bridge` folder anywhere and run `UdonMQTT-Bridge.exe` in it.
2. Create the loopMIDI port `UdonMQTT` with feedback detection off and start VRChat with `--midi=UdonMQTT` ([MIDI Ingress](#midi-ingress)).
3. Open the **Settings** tab and configure your MQTT broker address, port, credentials, and topics.
4. Click **Save**, then switch to the **Status** tab and click **Start**.
5. The status and the counters update every 2 seconds. Console output appears in the log panel below.

Configuration is stored at `%LOCALAPPDATA%\UdonMQTT\mqtt_config.json` and is created automatically with defaults on first run. Updates keep it; the uninstaller deletes it, with the logs, only when you tick that option.

---

## Features

### Status Tab

The status tab shows the live state of UdonMQTT after it is started.

**Connection status:**

| Field | Description |
|---|---|
| MQTT Broker | Whether the MQTT client is connected to the broker |
| VRChat Log Found | Whether the log file of the running VRChat was found and is being read |
| MIDI Port Found | Whether the MIDI port from the settings exists on this computer (checked every 5 seconds) |
| Udon World | Whether the current VRChat world has loaded an Udon script |
| Active Subscriptions | Number of active MQTT topic subscriptions |

**Statistics:** Messages Published, Messages Received, Lines Sent, Log Lines Parsed, Errors, Dropped Messages, World Badlines, MIDI Resends, Queued Records, Last World PING age, Reconnects, and Uptime. The subscription table lists each world subscription with its forwarded message count, forwarded payload bytes, and pending queue depth.

The dashboard reads metric values directly in-process (the Prometheus HTTP endpoint remains for external scraping), so a metrics-port conflict cannot blank the Status tab. The **Refresh Now** button forces an immediate update.

**Console log:** Timestamped output from UdonMQTT with severity coloring (errors red, warnings yellow, debug gray), a live text filter, Copy and Open-Log-Folder buttons, capped at 500 lines. Auto-scroll can be toggled. Logs are saved to `%LOCALAPPDATA%\UdonMQTT\UdonMQTT_*.log` with rotation (max 5 files).

### Tray Icon

While a world is connected, the two computers of a dial-up connection appear in the notification area. One screen lights up for lines sent to the world, the other for messages the world publishes. Double-click opens the window; right-click offers **Open** and **Stop**.

### Settings Tab

All settings are edited in-app. Changes are not applied until **Save** is clicked. The number of unsaved changes is shown next to the buttons.

| Group | Settings |
|---|---|
| **MQTT** | Broker address, port, username, password, TLS toggle, allow untrusted certs, ignore cert errors, base topic, join-world topic, auto-start on launch, **Test Connection** button |
| **Ingress** | MIDI port (lists the system's MIDI outputs), MIDI events per frame, MIDI query after (ms), MIDI ACK timeout (sec) |
| **Rate limiting** | Min line interval (ms), max message size |
| **Timing** | Log parser interval (ms), key rotation interval (min), key grace period (min), world ping timeout (sec), min VRC process age (sec) |
| **Monitoring** | Metrics host, metrics port |
| **Debug** | Debug mode toggle |
| **Updates** | Daily update check, **Check Now** button |

![UdonMQTT-Bridge Settings tab](docs/images/bridge-settings.png)

**Test Connection** connects to the broker with the current (unsaved) values and reports the result without starting the bridge. Values are validated and clamped to the wire-protocol hard limits on save. **Save & Restart** (shown while the bridge runs) applies changes immediately. **Reset Defaults** restores all fields to built-in defaults without saving. **Reload from Disk** discards unsaved edits and reloads from disk.

### Updates

The bridge asks GitHub for its latest release when it starts and once a day after that. When there is a newer version, the top of the window shows it with a **Download...** button that opens the release page. Nothing is downloaded or installed by itself: stop the bridge, close the window and run the new installer or unpack the new ZIP.

To turn the check off, clear **Check for updates every day** in the settings and click **Save**, or start the app with `--check-for-updates false`. **Check Now** works in both cases. The request goes to `api.github.com` and carries nothing but the name and version of the app.

---

## Security

- **Connection key rotation**: the bridge generates a random key `<session>-<key>` (4 + 8 alphanumeric characters), rotated on a configurable interval with a grace period for the old key. Log commands must include the current key to be processed, preventing stale log replay. The session part stays the same across rotations and changes with every bridge session.
- **Topic restriction**: All MQTT operations are restricted to the configured `BaseTopic` prefix. Publishing or subscribing to topics outside this prefix (or under the reserved `bridge/` subtopic) is rejected.
- **Bridge client**: which player in the world runs the bridge is decided in the world (whitelist and optional security manager, see the [UdonMQTT package](https://github.com/Eurofurence-VR/UdonMQTT)); every other client writes no commands and receives nothing.

---

## Reliability

- **Reconnect backoff**: broker reconnection is single-flight with exponential backoff + jitter (1 s → 60 s cap). Subscriptions are re-established on every successful (re)connect - never in the disconnect path - and use QoS 1.
- **Bridge status topic + Last Will**: the bridge publishes retained JSON status to `<BaseTopic>/bridge/state` (`{"state":"online","session":…,"version":…}`). The broker's Last Will flips it to `{"state":"offline"}` the moment the bridge dies ungracefully, so external watchdogs see outages without the bridge's cooperation.
- **Ping timeout**: the world pings ~every 10 s; if pings stop for `PingTimeoutSeconds` the world is marked disconnected (and reconnected automatically when pings resume within the same session).
- **Bridge restart**: a restarted bridge has no subscriptions, while a world that never missed a pong still counts on its old ones. The world sees the new session part of the key in the first PONG and has its consumers subscribe again within about a second.
- **Drop notices**: inbound MQTT messages over `MaxMessageSizeBytes` trigger a JSON notice on `<BaseTopic>/bridge/dropped` so the producer can detect the misconfiguration.

## MIDI Ingress

The bridge sends each TB2 line as frames over a MIDI output that VRChat reads; the world reassembles them (the frame layout is in the [UdonMQTT package's protocol reference](https://github.com/Eurofurence-VR/UdonMQTT#protocol-reference)).

**Setup**

1. Install [loopMIDI](https://www.tobias-erichsen.de/software/loopmidi.html). On its **Setup** tab type `UdonMQTT` as the new port name (1) and click **+** (2); the port appears in the list (3).

   ![loopMIDI Setup tab: the UdonMQTT port](docs/images/loopmidi-port.png)

   While the bridge runs, **MIDI Port Found** on the Status tab shows whether it sees the port.

2. On the **Advanced** tab untick **Feedback-Detection**. Under this traffic it mutes the port, and every frame is lost until the port is unmuted.

   ![loopMIDI Advanced tab: Feedback-Detection off](docs/images/loopmidi-feedback-off.png)

3. Start VRChat with `--midi=UdonMQTT` (VRChat opens the first input whose name contains that text). The bridge checks the argument in the log and warns when it is missing or names another port.
4. `MidiDeviceName` `UdonMQTT` is the default of a new configuration.

**Flow control** - VRChat's PortMidi adapter reads at most 128 events per frame and overruns its buffer beyond that, so a frame holds at most 64 events (147 payload bytes) and only one frame is in flight. The world acknowledges in the log: `[UdonMQTT] MACK <seq>` (accepted) or `MNAK <seq>` (arrived corrupt, sent again at once). A frame without an answer for `MidiQueryAfterMs` gets a query (one Control Change outside a frame, its value a query id), which the world answers with `MRDY <seq> <id>`, its last accepted frame. Only the answer to the frame's own query counts. MIDI keeps the order of events, so the query reaches the world after the frame, also when a frame time hike delayed both: a frame the answer reports missing is lost and is sent again at once. The world writes nothing to its log while no frame is under way, and a duplicate is acknowledged again and dropped by its sequence number. A frame plus its resend stay within VRChat's 128 events. Throughput follows the frame rate: one frame per rendered frame (about 2.7 KB/s at 20 fps, 13-17 KB/s unlocked).

**When MIDI fails** - after a PortMidi overrun (another MIDI sender on the port, heavy MIDI input) VRChat logs `Index was outside the bounds of the array` from `VRCMidiHandler.Update`, loses the events of that read, and its MIDI reader can stay dead until the client restarts. The bridge recognises VRChat's MIDI errors in the log (warning + `udonmqtt_vrchat_midi_errors_total`). A line waits until MIDI works again (port unmuted, VRChat restarted with `--midi`); once VRChat logged a MIDI read error, lines that do not get through are dropped.

**Log tailing** - Windows reports no reliable change notification while VRChat holds its log open, so the log parser blocks between size checks: every `LogparserIntervalMS` while idle and every millisecond (high-resolution waitable timer) while a MIDI frame waits for its acknowledgement. Nothing spins.

## Monitoring

UdonMQTT exposes Prometheus metrics at `http://127.0.0.1:9100/metrics` (configurable via `PrometheusMetricsHost` and `PrometheusMetricsPort`).

Key metrics: `udonmqtt_mqtt_messages_published_total`, `udonmqtt_mqtt_messages_received_total`, `udonmqtt_mqtt_connected`, `udonmqtt_world_connected`, `udonmqtt_logfile_found`, `udonmqtt_midi_port_found`, `udonmqtt_ingress_lines_sent_total`, `udonmqtt_ingress_records_sent_total`, `udonmqtt_ingress_queue_depth`, `udonmqtt_world_last_ping_timestamp_seconds`, `udonmqtt_world_badlines_total`, `udonmqtt_midi_frames_total{result}` (acked / resent / nak / failed), `udonmqtt_vrchat_midi_errors_total{kind}` (read / open), `udonmqtt_commands_rejected_stale_key_total`, `udonmqtt_errors_total`, `udonmqtt_process_uptime_seconds`.

Per-topic traffic: `udonmqtt_mqtt_topic_messages_published_total{topic}` / `udonmqtt_mqtt_topic_published_bytes_total{topic}` (bridge → broker) and `udonmqtt_mqtt_topic_messages_received_total{topic}` / `udonmqtt_mqtt_topic_received_bytes_total{topic}` (broker → bridge), labelled with the concrete message topic. Per-subscription forwarding: `udonmqtt_mqtt_subscription_messages_forwarded_total{connection_id, topic}` / `udonmqtt_mqtt_subscription_forwarded_bytes_total{connection_id, topic}`, labelled with the subscribed topic *filter*, counted only for messages actually queued for the world - these back the Status tab's subscription table. Each label family (published topics, received topics, subscription filters) is independently capped at 100 distinct values; overflow folds into `(other)`.

---

## World Join Tracking

The log parser detects VRChat's `[Behaviour] Joining wrld_` log lines and publishes structured world join events to `JoinWorldTopic` as retained MQTT messages - including world ID, instance ID, group info, region, and age gate status. No Udon involvement required.

---

## Configuration Reference

Defaults written on first run:

| Setting | Default | Description |
|---|---|---|
| `BrokerAddress` | `localhost` | MQTT broker hostname |
| `Port` | `1883` | MQTT broker port |
| `Username` | `udonmqtt` | Broker username |
| `Password` | `udonmqtt` | Broker password |
| `UseTLS` | `false` | Enable TLS |
| `AllowUntrustedCert` | `false` | Accept untrusted certificates |
| `IgnoreCertErrors` | `false` | Ignore all certificate errors |
| `BaseTopic` | `udonmqtt` | Topic prefix restriction |
| `JoinWorldTopic` | `udonmqtt/bridge/joinworld` | Topic for world join events |
| `MinLineIntervalMs` | `100` | Minimum gap between two lines sent to the world (accepted as `MinNewlineIntervalMs` in pre-rename config files and CLI overrides) |
| `PerConnectionMinIntervalMs` | `700` | Minimum gap between lines serving the same connection (keeps consumer NetworkCalling relays under their caps) |
| `LogparserIntervalMS` | `50` | Interval between log size checks while idle (ms); 1 ms while a MIDI frame waits for its acknowledgement |
| `KeyUpdateIntervalMinutes` | `1` | Connection key rotation interval |
| `KeyGracePeriodMinutes` | `1` | Old key acceptance window |
| `LogSearchTimeoutSeconds` | `30` | Deprecated - no longer used (kept for config-file compatibility) |
| `MinVrcProcessSeconds` | `20` | Minimum seconds VRChat must have been running before its log is picked up |
| `PingTimeoutSeconds` | `35` | World marked disconnected when no PING arrives for this long (min 15) |
| `PrometheusMetricsHost` | `127.0.0.1` | Metrics bind address |
| `PrometheusMetricsPort` | `9100` | Metrics port |
| `MaxMessageSizeBytes` | `4096` | Maximum inbound message size (clamped to ≤ 4096 - the world parser's payload gate) |
| `MaxBatchContainerBytes` | `1200` | TB2 batch budget per line, in framed-record UTF-8 bytes (clamped to ≤ 4106) |
| `MaxRecordsPerLine` | `16` | Maximum TB2 records per line (clamped to ≤ 64, the world's armor) |
| `MaxRecordsPerConnectionPerLine` | `2` | Per-connection record cap per line (keeps consumer NetworkCalling relays under their rate caps) |
| `MidiDeviceName` | `UdonMQTT` | MIDI output the lines go to; VRChat must run with `--midi=<this name>` |
| `MidiEventsPerFrame` | `64` | Events per MIDI frame (clamped to 3..64: a frame plus its resend must stay within VRChat's 128-event read) |
| `MidiQueryAfterMs` | `1000` | A frame without an answer this long gets a query; the world answers with its last accepted frame and a lost frame is sent again (min 250) |
| `MidiAckTimeoutSeconds` | `30` | A line is dropped when the world shows no sign of life for this long (min 5) |
| `DebugMode` | `false` | Enable verbose debug output |
| `AutoStartOnLaunch` | `false` | Start bridge automatically on app launch |
| `CheckForUpdates` | `true` | Ask GitHub for a newer version when the app starts and once a day |

---

## Building from Source

```bash
git clone https://github.com/Eurofurence-VR/UdonMQTT-Bridge
cd UdonMQTT-Bridge
dotnet build
```

Requires the [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). The project targets `net8.0-windows` (WPF).

To build the two release files (portable ZIP and installer) into `out\release`:

```powershell
.\build-publish.ps1
```

The installer is an [NSIS](https://nsis.sourceforge.io) script in `installer/`; the build script downloads the NSIS version it needs. The telephone and connection icons are read at run time from the DLLs of the installed Windows. `installer/make-icon.ps1` draws the application icon.

To produce a self-contained executable:

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

---

## Project Structure

```
UdonMQTT-Bridge/
├── Core/               # UdonMQTT engine (MQTT, MIDI ingress, log parser, Prometheus)
├── Services/           # Bridge lifecycle, config I/O, metrics fetching, console capture, tray icon, update check
├── ViewModels/         # MVVM view models (MainViewModel, SettingsViewModel, DebugViewModel, UpdateViewModel)
├── Controls/           # Classic 3D borders, icons read from Windows DLLs
├── Converters/         # WPF value converters (bool → color/visibility, uptime formatting)
├── docs/               # Design backlog and README images
├── MainWindow.xaml     # Two-tab UI (Status + Settings)
└── App.xaml            # Application entry point and theme resources
```

---

## VRChat TOS Compliance

**UdonMQTT-Bridge is not a mod, not a cheat, and does not modify VRChat in any way.**

VRChat's Community Guidelines prohibit reverse engineering and modifying VRChat applications, including code injection, sideloading, exploiting, and circumventing anti-tamper software. The TOS (Section 13) further prohibits decompiling, reverse engineering, or making modifications to any portion of the Platform.

UdonMQTT-Bridge adheres to all of these rules. It follows the same approach used by other well-established, community-accepted VRChat companion tools - such as [ToNSaveManager](https://github.com/ChrisFeline/ToNSaveManager), [VRCX](https://wiki.vrchat.com/wiki/Community:VRCX), [VRCLogParser](https://github.com/Dragon092/VRCLogParser), and others - which read VRChat's output log files as their primary data source.

### What UdonMQTT Does - And Does Not Do

**No client modification.** UdonMQTT is a standalone external .NET application that runs alongside VRChat as a separate process. It does not modify, patch, inject into, or interact with VRChat's process memory. It does not use DLL injection, function hooking, or any technique that alters VRChat's executable or runtime behaviour.

**Log file reading (egress).** Like ToNSaveManager, VRCX, and other companion tools, UdonMQTT reads VRChat's `output_log_*.txt` files from `%AppData%Low\VRChat\VRChat\`. These are plain text files that Unity writes as part of its standard logging pipeline. UdonMQTT opens them read-only with `FileShare.ReadWrite`, never locking or interfering with VRChat's ability to write to them. `Debug.Log()` is a standard Unity method that VRChat's own [Udon debugging documentation](https://creators.vrchat.com/worlds/udon/debugging-udon-projects/) encourages world creators to use.

**MIDI input (ingress).** The bridge writes MIDI messages to a virtual MIDI port such as loopMIDI - the same thing a MIDI controller does. VRChat opens that port itself through its documented [`--midi=<device>` launch option](https://docs.vrchat.com/docs/launch-options) and hands the events to the world as the documented [Udon MIDI events](https://creators.vrchat.com/worlds/udon/midi/realtime-midi/) (`MidiNoteOn`, `MidiNoteOff`, `MidiControlChange` through a VRC Midi Listener). The bridge touches neither VRChat's process nor its window for this; the world's acknowledgements come back through the log like every other egress line.

**No network interception.** UdonMQTT does not inspect, intercept, modify, or decrypt any VRChat network traffic. Its MQTT communication is entirely separate - connecting to a user-configured broker with no relationship to VRChat's infrastructure.

| Concern | UdonMQTT's Approach |
|---|---|
| Client modification | No - standalone external process, VRChat binary untouched |
| Code injection | No - no DLL injection, hooking, or memory access |
| Reverse engineering | No - no decompilation or inspection of VRChat code |
| Anti-cheat circumvention | No - does not interact with EAC or any anti-tamper system |
| Log file reading | Read-only, same approach as ToNSaveManager / VRCX / other community tools |
| Input method | VRChat's [`--midi` launch option](https://docs.vrchat.com/docs/launch-options) and [Udon MIDI events](https://creators.vrchat.com/worlds/udon/midi/realtime-midi/) - officially documented |
| Output method | `Debug.Log()` - [officially documented for Udon debugging](https://creators.vrchat.com/worlds/udon/debugging-udon-projects/) |
| Network interception | No - MQTT traffic is entirely separate from VRChat's servers |

> **⚠️ Important - Do not use UdonMQTT to collect user data against users' will.** UdonMQTT is a transport layer. World creators building on top of it are responsible for what data they publish via MQTT. VRChat's SDK License prohibits content from sending data collected from users to external servers without authorization, and Section 8.10 of the TOS prohibits worlds from collecting information that provides the real identity of users. Do not use Udon APIs (such as `VRCPlayerApi`) to harvest other players' display names, positions, or other personal information and publish it to MQTT without those players' informed consent.

> **Note:** This section reflects our understanding of VRChat's Terms of Service and Community Guidelines as of March 2026. TOS interpretation is ultimately at VRChat's discretion.

---

## License

MIT, see [LICENSE](LICENSE). The libraries in the download have licenses of their own, listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

The keyboard and the plug in the application icon come from the MIDI icon of Windows 95. They are Microsoft's artwork and not covered by the MIT License.

The release build stops when a library or its version is missing from that file.

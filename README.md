# UdonMQTT-Bridge

UdonMQTT is a bidirectional MQTT bridge for VRChat worlds, enabling real-time communication between in-world UdonSharp behaviours and external MQTT brokers. This is the desktop release - the same bridge engine with a WPF interface instead of a console window.

---

## Overview

Because VRChat's Udon runtime is heavily sandboxed (no sockets, no HTTP), UdonMQTT uses two OS-level channels to move data in and out of the game:

- **Ingress** (External → VRChat): MIDI, plus keyboard in builds that include it ([Build options](#build-options)):
  - **MIDI** (the default): frames of Note On / Note Off / Control Change events over a virtual MIDI port that VRChat listens to (`--midi=<port>`) - about 4-28x the default keyboard budget (depends on the frame rate). See [MIDI Ingress](#midi-ingress).
  - **Keyboard** (only in builds with `-p:KeyboardIngress=true`; needs no MIDI port, slower): characters sent to the VRChat window as standard Win32 messages via `PostMessage(WM_CHAR)` - see [docs/keyboard-ingress.md](docs/keyboard-ingress.md) for the full character-delivery semantics (Unity `Input.inputString` frame lifetime, buffering, limits, focus behavior), or [docs/keyboard-ingress-flow.html](docs/keyboard-ingress-flow.html) for a visual end-to-end flow diagram of the whole pipeline
- **Egress** (VRChat → External): VRChat log file tailing (`Debug.Log` as a write-only serial port). Topics and payloads arrive as escaped text (UdonMQTT 2.6): one log byte per byte of plain text, and nothing in a line that a reader could take for a line break

UdonMQTT-Bridge adds:

- **One-click start/stop** with a live status indicator
- **Live status dashboard** showing connection states and message counters
- **Settings editor** for all configuration options (no manual JSON editing)
- **Persistent console log** with timestamps, auto-scroll, and log rotation
- **Prometheus metrics** polling for real-time observability

---

## Requirements

- Windows 10/11
- [.NET 8.0 Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (Desktop)
- VRChat running locally (for log parsing and keyboard events)
- An accessible MQTT broker
- A world with UdonMQTT 2.6 or newer (see [Compatibility](#compatibility))
- For MIDI ingress (the default): a virtual MIDI port (e.g. [loopMIDI](https://www.tobias-erichsen.de/software/loopmidi.html) with feedback detection off, see [MIDI Ingress](#midi-ingress)) and VRChat started with `--midi=<port>`

### Compatibility

The bridge and the world package change their log format together, so a world needs a matching bridge:

| UdonMQTT-Bridge | UdonMQTT (world) |
|---|---|
| 1.7 | 2.6 or newer. Sends over MIDI only unless built with `-p:KeyboardIngress=true`; a world on UdonMQTT 2.7 or newer reads typed lines only with its own `UDONMQTT_KEYBOARD_INGRESS` define. |
| 1.6 | 2.6 or newer. Escaped-text log arguments, MIDI loss recovery by query. |
| 1.4 - 1.5 | 2.5 for MIDI ingress; 2.0 - 2.4 with `IngressMode` `keyboard`. Recovery after a quick bridge restart needs 1.5 with 2.5.1. |
| 1.0 - 1.3 | 2.0 - 2.4, keyboard ingress. |

1.6 and newer do not read the base64 log arguments of worlds before UdonMQTT 2.6, and older bridges do not read the escaped text of 2.6 and newer.

---

## Getting Started

1. Download the latest release and run `UdonMQTT-Bridge.exe`.
2. Create the loopMIDI port `UdonMQTT` with feedback detection off and start VRChat with `--midi=UdonMQTT` ([MIDI Ingress](#midi-ingress)). A build with keyboard ingress can use `keyboard` instead (header **Ingress** selector), without a MIDI port.
3. Open the **Settings** tab and configure your MQTT broker address, port, credentials, and topics.
4. Click **Save**, then switch to the **Status** tab and click **Start**.
5. The status cards update every 2 seconds. Console output appears in the log panel below.

Configuration is stored at `%LOCALAPPDATA%\UdonMQTT\mqtt_config.json` and is created automatically with defaults on first run.

---

## Features

### Status Tab

The status tab shows the live state of UdonMQTT after it is started.

**Connection status cards:**

| Card | Description |
|---|---|
| MQTT Broker | Whether the MQTT client is connected to the broker |
| VRChat Process | Whether VRChat.exe is running |
| VRChat Window | Whether the VRChat window is in the foreground |
| Log File | Whether the VRChat log file is being actively parsed |
| Udon World | Whether the current VRChat world has loaded an Udon script |
| Active Subscriptions | Number of active MQTT topic subscriptions |

**Counter cards:** Messages Published, Messages Received, Keyboard Strings Sent, Log Lines Parsed, Errors, Dropped Messages, World Badlines, Quota Drops, Queued Records, Last World PING age, Reconnects, and Uptime. The subscription table lists each world subscription with its forwarded message count, forwarded payload bytes, and pending queue depth.

The dashboard reads metric values directly in-process (the Prometheus HTTP endpoint remains for external scraping), so a metrics-port conflict cannot blank the Status tab. The **Refresh** button forces an immediate update.

**Console log:** Timestamped output from UdonMQTT with severity coloring (errors red, warnings amber, debug muted), a live text filter, Copy and Open-Log-Folder buttons, capped at 500 lines. Auto-scroll can be toggled. Logs are saved to `%LOCALAPPDATA%\UdonMQTT\UdonMQTT_*.log` with rotation (max 5 files).

### Settings Tab

All settings are edited in-app. Changes are not applied until **Save** is clicked. Unsaved changes are indicated in the status bar.

| Group | Settings |
|---|---|
| **MQTT** | Broker address, port, username, password, TLS toggle, allow untrusted certs, ignore cert errors, base topic, join-world topic, auto-start on launch, **Test Connection** button |
| **Ingress** | Ingress mode at startup (keyboard / midi, keyboard builds only), MIDI port (lists the system's MIDI outputs), MIDI events per frame, MIDI query after (ms), MIDI ACK timeout (sec), fall back to keyboard (opt-in, keyboard builds only) |
| **Rate Limiting** | Min line interval (ms), max message size; in keyboard builds also max chars/sec, burst size and chunk size (chars), with a live warning when the values would break the world's 15 s pong timeout |
| **Timing** | Log parser interval (ms), chunk send interval (ms), key rotation interval (min), key grace period (min), world ping timeout (sec), min VRC process age (sec) |
| **Messages & Monitoring** | Prometheus host, Prometheus port |
| **Debug** | Debug mode toggle |

In a build with keyboard ingress, the **Ingress** selector in the header switches the running bridge between keyboard and MIDI at once, without a restart and without losing the world session, and saves the choice. The default build shows MIDI there and has no keyboard settings.

**Test Connection** connects to the broker with the current (unsaved) values and reports the result without starting the bridge. Values are validated and clamped to the wire-protocol hard limits on save. **Save & Restart** (shown while the bridge runs) applies changes immediately. **Reset Defaults** restores all fields to built-in defaults without saving. **Reload** discards unsaved edits and reloads from disk.

---

## Security

- **Connection key rotation**: the bridge generates a random key `<session>-<key>` (4 + 8 alphanumeric characters), rotated on a configurable interval with a grace period for the old key. Log commands must include the current key to be processed, preventing stale log replay. The session part stays the same across rotations and changes with every bridge session.
- **Topic restriction**: All MQTT operations are restricted to the configured `BaseTopic` prefix. Publishing or subscribing to topics outside this prefix (or under the reserved `bridge/` subtopic) is rejected.
- **User whitelist**: The in-world UdonSharp behaviour only activates for players listed in `whitelistedUsers`. For all other players, the GameObject is disabled entirely.

---

## Reliability

- **Reconnect backoff**: broker reconnection is single-flight with exponential backoff + jitter (1 s → 60 s cap). Subscriptions are re-established on every successful (re)connect — never in the disconnect path — and use QoS 1.
- **Bridge status topic + Last Will**: the bridge publishes retained JSON status to `<BaseTopic>/bridge/state` (`{"state":"online","session":…,"version":…}`). The broker's Last Will flips it to `{"state":"offline"}` the moment the bridge dies ungracefully, so external watchdogs see outages without the bridge's cooperation.
- **Ping timeout**: the world pings ~every 10 s; if pings stop for `PingTimeoutSeconds` the world is marked disconnected (and reconnected automatically when pings resume within the same session).
- **Bridge restart**: a restarted bridge has no subscriptions, while a world that never missed a pong still counts on its old ones. The world sees the new session part of the key in the first PONG and has its consumers subscribe again within about a second.
- **Drop notices**: inbound MQTT messages over `MaxMessageSizeBytes` trigger a JSON notice on `<BaseTopic>/bridge/dropped` so the producer can detect the misconfiguration.

## MIDI Ingress

With `IngressMode` `midi` (the default for a new configuration) the bridge sends each TB2 line as frames over a MIDI output instead of typing it. The world's `UdonMQTTMidiIngress` (part of the UdonMQTT Manager prefab since UdonMQTT 2.5) reassembles the lines and hands them to the same record parser the keyboard channel uses, so the world accepts both transports at any time.

**Setup**

1. Install [loopMIDI](https://www.tobias-erichsen.de/software/loopmidi.html). On its **Setup** tab type `UdonMQTT` as the new port name (1) and click **+** (2); the port appears in the list (3).

   ![loopMIDI Setup tab: the UdonMQTT port](docs/images/loopmidi-port.png)

2. On the **Advanced** tab untick **Feedback-Detection**. Under this traffic it mutes the port, and every frame is lost until the port is unmuted.

   ![loopMIDI Advanced tab: Feedback-Detection off](docs/images/loopmidi-feedback-off.png)

3. Start VRChat with `--midi=UdonMQTT` (VRChat opens the first input whose name contains that text). The bridge checks the argument in the log and warns when it is missing or names another port.
4. `IngressMode` `midi` and `MidiDeviceName` `UdonMQTT` are the defaults of a new configuration. The default build sends over MIDI whatever the configuration says. In a build with keyboard ingress, a configuration from before 1.4 stays on `keyboard`: switch it in the header selector, the Settings tab or with `--ingress-mode midi`.

**Frames and flow control** - a frame is a Control Change header (sequence number, length, start/end of line), Note On / Note Off events carrying 19 payload bits each, and a Control Change trailer with a Fletcher-16 checksum. VRChat's PortMidi adapter reads at most 128 events per frame and overruns its buffer beyond that, so a frame holds at most 64 events (147 payload bytes) and only one frame is in flight. The world acknowledges in the log: `[UdonMQTT] MACK <seq>` (accepted) or `MNAK <seq>` (arrived corrupt, sent again at once). A frame without an answer for `MidiQueryAfterMs` gets a query (one Control Change outside a frame, its value a query id), which the world answers with `MRDY <seq> <id>`, its last accepted frame. Only the answer to the frame's own query counts. MIDI keeps the order of events, so the query reaches the world after the frame, also when a frame time hike delayed both: a frame the answer reports missing is lost and is sent again at once. The world writes nothing to its log while no frame is under way, and a duplicate is acknowledged again and dropped by its sequence number. A frame plus its resend stay within VRChat's 128 events. Throughput follows the frame rate: one frame per rendered frame (about 2.7 KB/s at 20 fps, 13-17 KB/s unlocked).

**When MIDI fails** - after a PortMidi overrun (another MIDI sender on the port, heavy MIDI input) VRChat logs `Index was outside the bounds of the array` from `VRCMidiHandler.Update`, loses the events of that read, and its MIDI reader can stay dead until the client restarts. The bridge recognises VRChat's MIDI errors in the log (warning + `udonmqtt_vrchat_midi_errors_total`). The keyboard fallback exists only in builds with keyboard ingress and is opt-in there (`MidiFallbackToKeyboard`, off by default). Turned on, it switches to typing as soon as frames stop reaching VRChat while the world still answers, types the interrupted line, and returns to MIDI when the next VRChat client starts; the fallback is shown in the header but not saved. Turned off, a line waits until MIDI works again (port unmuted, VRChat restarted with `--midi`); once VRChat logged a MIDI read error, lines that do not get through are dropped.

**Remote switch** - a non-retained message `midi` or `keyboard` on `<BaseTopic>/bridge/ingress/set` switches the running bridge (every bridge on that base topic; `keyboard` only in builds with keyboard ingress); the current transport is the `ingress` field of `<BaseTopic>/bridge/state`.

**Log tailing** - Windows reports no reliable change notification while VRChat holds its log open, so the log parser blocks between size checks: every `LogparserIntervalMS` while idle and every millisecond (high-resolution waitable timer) while a MIDI frame waits for its acknowledgement. Nothing spins.

## Monitoring

UdonMQTT exposes Prometheus metrics at `http://127.0.0.1:9100/metrics` (configurable via `PrometheusMetricsHost` and `PrometheusMetricsPort`).

Key metrics: `udonmqtt_mqtt_messages_published_total`, `udonmqtt_mqtt_messages_received_total`, `udonmqtt_mqtt_connected`, `udonmqtt_world_connected`, `udonmqtt_window_found`, `udonmqtt_logfile_found`, `udonmqtt_keyboard_strings_sent_total`, `udonmqtt_keyboard_queue_depth`, `udonmqtt_world_last_ping_timestamp_seconds`, `udonmqtt_world_badlines_total`, `udonmqtt_midi_frames_total{result}` (acked / resent / nak / failed / fallback), `udonmqtt_vrchat_midi_errors_total{kind}` (read / open), `udonmqtt_commands_rejected_stale_key_total`, `udonmqtt_errors_total`, `udonmqtt_process_uptime_seconds`.

Per-topic traffic: `udonmqtt_mqtt_topic_messages_published_total{topic}` / `udonmqtt_mqtt_topic_published_bytes_total{topic}` (bridge → broker) and `udonmqtt_mqtt_topic_messages_received_total{topic}` / `udonmqtt_mqtt_topic_received_bytes_total{topic}` (broker → bridge), labelled with the concrete message topic. Per-subscription forwarding: `udonmqtt_mqtt_subscription_messages_forwarded_total{connection_id, topic}` / `udonmqtt_mqtt_subscription_forwarded_bytes_total{connection_id, topic}`, labelled with the subscribed topic *filter*, counted only for messages actually queued for the keyboard channel — these back the Status tab's subscription table. Each label family (published topics, received topics, subscription filters) is independently capped at 100 distinct values; overflow folds into `(other)`.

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
| `MaxCharsPerSecond` | `800` | Token bucket rate limit |
| `MinLineIntervalMs` | `100` | Minimum gap between typed lines (`\|` line-delimiter pacing; accepted as `MinNewlineIntervalMs` in pre-rename config files and CLI overrides) |
| `PerConnectionMinIntervalMs` | `700` | Minimum gap between lines serving the same connection (keeps consumer NetworkCalling relays under their caps) |
| `MaxBurstChars` | `1600` | Token bucket burst size |
| `ChunkSize` | `16` | Characters per keyboard chunk (VRChat on Unity 6 drops anything past ~16 chars of one burst - keep at 16 or below) |
| `ChunkIntervalMS` | `16` | Pause between chunks (ms) |
| `LogparserIntervalMS` | `50` | Interval between log size checks while idle (ms); 1 ms while a MIDI frame waits for its acknowledgement |
| `KeyUpdateIntervalMinutes` | `1` | Connection key rotation interval |
| `KeyGracePeriodMinutes` | `1` | Old key acceptance window |
| `LogSearchTimeoutSeconds` | `30` | Deprecated — no longer used (kept for config-file compatibility) |
| `MinVrcProcessSeconds` | `20` | Minimum seconds VRChat must have been running before its log is picked up |
| `PingTimeoutSeconds` | `35` | World marked disconnected when no PING arrives for this long (min 15) |
| `PrometheusMetricsHost` | `127.0.0.1` | Metrics bind address |
| `PrometheusMetricsPort` | `9100` | Metrics port |
| `MaxMessageSizeBytes` | `4096` | Maximum inbound message size (clamped to ≤ 4096 - the world parser's payload gate) |
| `MaxBatchContainerBytes` | `1200` | TB2 batch budget per keyboard line, in framed-record UTF-8 bytes (clamped to ≤ 4106) |
| `MaxRecordsPerLine` | `16` | Maximum TB2 records per keyboard line (clamped to ≤ 64, the world's armor) |
| `MaxRecordsPerConnectionPerLine` | `2` | Per-connection record cap per line (keeps consumer NetworkCalling relays under their rate caps) |
| `IngressMode` | `midi` | `midi` (frames over `MidiDeviceName`) or `keyboard` (typed into the VRChat window, builds with keyboard ingress only); switchable while running. A config file from before 1.4 without this field stays on `keyboard`; the default build sends over MIDI either way |
| `MidiDeviceName` | `UdonMQTT` | MIDI output for the MIDI ingress; VRChat must run with `--midi=<this name>` |
| `MidiEventsPerFrame` | `64` | Events per MIDI frame (clamped to 3..64: a frame plus its resend must stay within VRChat's 128-event read) |
| `MidiQueryAfterMs` | `1000` | A frame without an answer this long gets a query; the world answers with its last accepted frame and a lost frame is sent again (min 250) |
| `MidiAckTimeoutSeconds` | `30` | A line is dropped when the world shows no sign of life for this long (min 5) |
| `MidiFallbackToKeyboard` | `false` | Opt-in: type when MIDI frames stop reaching VRChat, until the next VRChat client starts (builds with keyboard ingress only) |
| `DebugMode` | `false` | Enable verbose debug output |
| `AutoStartOnLaunch` | `false` | Start bridge automatically on app launch |

---

## Building from Source

```bash
git clone https://github.com/Eurofurence-VR/UdonMQTT-Bridge
cd UdonMQTT-Bridge
dotnet build
```

Requires the [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). The project targets `net8.0-windows` (WPF).

To produce a self-contained executable:

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

### Build options

| MSBuild property | Default | Effect |
|---|---|---|
| `KeyboardIngress` | `false` | `true` compiles in the keyboard ingress (`PostMessage(WM_CHAR)` into the VRChat window), the keyboard fallback of the MIDI ingress and their settings |

```bash
dotnet build -p:KeyboardIngress=true
```

The default build and the releases (1.7 and newer) send over MIDI only: VRChat reads that port through its own documented MIDI input, and no code in the bridge posts messages to VRChat's window. The world side has the same switch: UdonMQTT 2.7 and newer read typed lines only when the world is built with the scripting define `UDONMQTT_KEYBOARD_INGRESS`. Tests run against either build (`dotnet test -p:KeyboardIngress=true`). `build-publish.ps1` takes `-KeyboardIngress true` (or `KEYBOARD_INGRESS=true`).

---

## Project Structure

```
UdonMQTT-Bridge/
├── Core/               # UdonMQTT engine (MQTT, keyboard sender, log parser, Prometheus)
├── Services/           # Bridge lifecycle, config I/O, metrics fetching, console capture
├── ViewModels/         # MVVM view models (MainViewModel, SettingsViewModel, DebugViewModel)
├── Converters/         # WPF value converters (bool → color/visibility, uptime formatting)
├── docs/               # Technical documentation (keyboard ingress delivery semantics + visual flow diagram)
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

**Keyboard input (ingress, builds with `-p:KeyboardIngress=true` only).** The default build and the releases do not contain it. UdonMQTT uses `PostMessage(WM_CHAR)`, a standard Windows API, to send characters to VRChat's window - functionally identical to a user typing on a touch screen keyboard. `WM_CHAR` is the exact message a hardware keystroke produces after `TranslateMessage`, the same translated-character path used by touch keyboards, IMEs, and accessibility tools, and every instruction that processes it is VRChat's own unmodified code. The only handle involved is an `HWND` (a public window identifier, verified by PID against `VRChat.exe`) - never a process handle: the kernel copies the message into a queue *it* owns, and VRChat's own message loop dequeues it voluntarily. The bridge never posts `WM_KEYDOWN`/`WM_KEYUP` and never calls `SendInput`, so no key state is ever synthesized - `Input.GetKey` never fires and avatar movement, jumping, or other keybinds cannot trigger. On the receiving side, `Input.inputString` is explicitly listed as an available API in [VRChat's official Udon Input Events documentation](https://creators.vrchat.com/worlds/udon/input-events/). The delivery mechanics - including a point-by-point comparison with what code injection would actually entail - are documented in [docs/keyboard-ingress.md](docs/keyboard-ingress.md#sending-not-injection).

**MIDI input (ingress).** With MIDI ingress the bridge writes MIDI messages to a virtual MIDI port such as loopMIDI - the same thing a MIDI keyboard or controller does. VRChat opens that port itself through its documented [`--midi=<device>` launch option](https://docs.vrchat.com/docs/launch-options) and hands the events to the world as the documented [Udon MIDI events](https://creators.vrchat.com/worlds/udon/midi/realtime-midi/) (`MidiNoteOn`, `MidiNoteOff`, `MidiControlChange` through a VRC Midi Listener). The bridge touches neither VRChat's process nor its window for this; the world's acknowledgements come back through the log like every other egress line.

**No network interception.** UdonMQTT does not inspect, intercept, modify, or decrypt any VRChat network traffic. Its MQTT communication is entirely separate - connecting to a user-configured broker with no relationship to VRChat's infrastructure.

| Concern | UdonMQTT's Approach |
|---|---|
| Client modification | No - standalone external process, VRChat binary untouched |
| Code injection | No - no DLL injection, hooking, or memory access |
| Reverse engineering | No - no decompilation or inspection of VRChat code |
| Anti-cheat circumvention | No - does not interact with EAC or any anti-tamper system |
| Log file reading | Read-only, same approach as ToNSaveManager / VRCX / other community tools |
| Input method (keyboard, opt-in builds only) | `Input.inputString` - [officially documented Udon API](https://creators.vrchat.com/worlds/udon/input-events/) |
| Input method (MIDI) | VRChat's [`--midi` launch option](https://docs.vrchat.com/docs/launch-options) and [Udon MIDI events](https://creators.vrchat.com/worlds/udon/midi/realtime-midi/) - officially documented |
| Output method | `Debug.Log()` - [officially documented for Udon debugging](https://creators.vrchat.com/worlds/udon/debugging-udon-projects/) |
| Network interception | No - MQTT traffic is entirely separate from VRChat's servers |

> **⚠️ Important - Do not use UdonMQTT to collect user data against users' will.** UdonMQTT is a transport layer. World creators building on top of it are responsible for what data they publish via MQTT. VRChat's SDK License prohibits content from sending data collected from users to external servers without authorization, and Section 8.10 of the TOS prohibits worlds from collecting information that provides the real identity of users. Do not use Udon APIs (such as `VRCPlayerApi`) to harvest other players' display names, positions, or other personal information and publish it to MQTT without those players' informed consent.

> **Note:** This section reflects our understanding of VRChat's Terms of Service and Community Guidelines as of March 2026. TOS interpretation is ultimately at VRChat's discretion.

---

## License

See [LICENSE](LICENSE) for details.

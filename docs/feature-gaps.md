# UdonMQTT-Bridge — Feature Gaps

Improvement backlog for the bridge, grounded in the current source and the 2026-08-05
vrphone01 outage investigation. Items move to "Closed" with the version that shipped
them. **2026-08-07: everything implementable without a world-package change shipped on
branch `bridge-hardening` (unreleased)** — the remaining A-items below need coordinated
world + bridge + editor-driver changes.

## Open gaps

### A. Protocol & handshake (need world-side changes)

#### A1. BADLINE is telemetry-only — no retransmission (2026-08-07)

The world reports corrupt keyboard lines (`[UdonMQTT] BADLINE <stage>`, stages
d/l/p/r) and the bridge only logs + increments `udonmqtt_world_badline_total`
(`LogParser.Badline`). The records on that line are lost forever — the ingress channel
is QoS-0 end to end.

Proposed design (needs a coordinated world + editor-driver change; TB2 framing lives in
three places that must stay in sync — `KeyboardManager.FrameData`, the world parser, the
editor driver):

- Add a **line sequence number** to the TB2 container (e.g. a new head record
  `n<seq>;`, or a container-level prefix before the first record). Monotonic per bridge
  session, reset announced via the key line.
- Bridge keeps a **ring buffer of recently typed lines** (records, not the base64 —
  re-batching is fine) keyed by seq.
- World tracks the expected next seq. On a corrupt line it can't read the bad line's
  seq, but it knows the last good one: report `BADLINE <stage> <lastGoodSeq>`.
- Bridge re-enqueues every buffered record with seq > lastGoodSeq (dupes possible —
  see A2 for exactly-once; short-term, at-least-once already beats silent loss for
  state-topic consumers which are idempotent).
- A gap detected on a *valid* line (seq jumped) covers the lost-line-without-corruption
  case (quota abort, window loss mid-line) — same recovery path.

Workaround today: consumers must treat the channel as lossy; state topics with retained
messages + the world's SUB-retry are the only recovery.

#### A2. No world→bridge ack / sliding window for data records (2026-08-07)

Complementary to A1: the egress channel (log) exists and is reliable, so the world could
periodically log a **cumulative ack** ("highest contiguous line seq dispatched", e.g.
piggybacked on PING: `PING <seq>`). The bridge then:

- retransmits unacked lines after a timeout (covers lines lost with no BADLINE at all);
- trims the A1 ring buffer at the ack point;
- gains a real **channel-health signal** (outstanding window size → metric/UI).

With A1 + A2 the keyboard channel becomes an actual reliable link instead of
fire-and-forget. Dedup on the world side (skip seq <= last dispatched) upgrades
at-least-once to exactly-once.

#### A5b. World re-subscribe on bridge restart — the proper fix (2026-08-05)

The bridge-side mitigation (subscriptions persisted to `subscriptions.json`, restored +
re-acked on start) shipped 2026-08-07 and was **removed 2026-08-11**: it kept stale
subscriptions alive across VRChat exits/restarts, and a bridge restart mid-session is
rare enough that a world rejoin is acceptable. The clean protocol fix is still open:
include a **bridge session ID** in the key line (`k…`) or a new record; the world
compares it and re-SUBs everything when it changes. The bridge already generates a
session ID (published in `bridge/state`) — it just isn't carried in the handshake yet.

#### A10. Protocol/version handshake (2026-08-07)

Nothing in the handshake states the wire-format version. A TB1 world against a TB2
bridge (or future TB3) fails silently/weirdly. Carry a version in the key line or ONLINE
args; bridge logs + surfaces a mismatch instead of producing garbage.

#### A11. Connection ID collisions: detection but no arbitration (2026-08-05, partially closed in v1.1.0)

v1.1.0 added the WARN + last-wins replace (the EFPortalGun/tictactoe ID-20 lottery).
Remaining gap: the losing device is still silently dead until the next world rejoin.
Protocol option: a NAK record (`c<id>;`) telling the device its SUB was displaced so it
can surface an in-world error; or device-unique tokens in SUB so the bridge can map
collisions to distinct virtual connections. Real fix remains unique IDs in the world.

### B. UI (larger surfaces, follow-up)

#### B2. No test/diagnostic tools in the GUI (2026-08-07)

Test Connection shipped 2026-08-07; still missing: publish an arbitrary MQTT message
(topic + payload + retain) under the base topic, inject a test record onto the keyboard
channel (verifies window/typing end to end), and a "clear retained message on topic X"
helper (the 2026-08-05 stale-retained-phonebook bug was fixed with a manual
`mosquitto_pub -r -n`).

#### B8. Status cards don't show the pipeline, only its parts (2026-08-07)

The six cards are independent booleans, but the system is a chain: Broker → Bridge →
Keyboard → VRChat window → World → Log → back. Render the status row as a flow diagram
(the repo already has exactly this picture in `keyboard-ingress-flow.html`) with the
broken link highlighted — one glance answers "where is it stuck" instead of six.

#### B9. No status history — outages are invisible after they end (2026-08-07)

Every card shows only the current instant. A per-signal history strip (status-page
style: one colored bar per hour/minute for broker / window / log / world over the last
24 h, kept in-process) would have made the August outage patterns — and the
world-session flapping — obvious without opening Grafana.

#### B10. No live traffic inspector (2026-08-07)

The only way to see messages flowing is DebugMode console spam. Add a "Traffic" tab:
a rolling table of the last N messages in both directions — timestamp, direction,
topic, connection ID, size, and disposition (forwarded / dropped-oversized / no-match /
queued). Filterable by connection or topic. The single biggest debugging win for world
developers. (B9 + B10 + the existing per-connection stats all want a small in-process
event store — build that once.)

#### B12. Throttles are invisible — no rate gauges (2026-08-07)

Counters are lifetime totals; the rate limits that govern the channel
(MaxCharsPerSecond token bucket, newline interval, per-connection pacing) have no
visualization. Add small sparklines (msg/s, chars/s over the last few minutes) under
the counter cards and a token-bucket fill bar. Queue depth (shipped 2026-08-07) covers
the "is it backed up" half; this covers "how close to the limit am I running".

#### B13b. Settings: per-field default indicator + revert (2026-08-07)

Test Connection and defaults-in-tooltips shipped 2026-08-07. Still open: highlight
non-default values and offer per-field revert (the dirty-tracking infrastructure
already knows which fields changed).

#### B14b. Theming (2026-08-07)

✓/✕ glyphs (color-blind redundancy) shipped 2026-08-07. Optional polish remains: light
theme, and a contrast audit of muted text on dark cards.

#### B15b. Remaining operator conveniences (2026-08-07)

Stop-confirmation and Open-Log-Folder shipped 2026-08-07. Still open: diagnostics
bundle export (config with password redacted + recent logs + metrics snapshot),
clickable world-join links to vrchat.com, compact always-on-top mini widget.

#### B5. Tray icon / background operation (2026-08-07)

The bridge is a long-running companion app (vrphone01 runs it 24/7) but has no
minimize-to-tray, no start-minimized, no "start with Windows" option. Tray icon should
mirror the health state. Note: for headless deployments the LWT/`bridge/state` topic
(shipped 2026-08-07) is the better alerting backbone; the tray mostly serves desktop
use.

#### B6. Local degraded-state alerting (2026-08-07)

`bridge/state` + LWT (shipped 2026-08-07) enables broker-side/Grafana alerting. A local
Windows toast when a status card goes red for > N min would additionally cover desktop
users without monitoring infrastructure. Pairs with B5's tray balloon.

### C. Operational / engine

#### C1. VRChat-gone watchdog hook (2026-08-07)

Out of scope to *restart* VRChat from the bridge (the separate VRC Launcher owns that),
but the bridge is the component that *knows* VRChat exited. The state is now visible
externally via `bridge/state` + the window/process gauges; optionally add an
"exec command when VRChat missing > N min" config hook so operators can wire their own
restart.

#### C2. Config password stored in plaintext JSON (2026-08-07)

`mqtt_config.json` holds the broker password in clear text. Encrypt at rest with DPAPI
(CurrentUser scope) — transparent on load/save, no UX change. Keep plaintext accepted
on load for migration.

#### C3. Multi-instance VRChat selection (2026-08-07, niche)

`FindWindow(null, "VRChat")` picks an arbitrary window when several VRChat instances
run (the PID check only rejects non-VRChat processes). Config option to pin a PID or
pick the newest/oldest instance. Low priority — single-instance hosts today.

## Closed

Shipped 2026-08-07 on branch `bridge-hardening` (unreleased):

- **A3 Reconnect storm** — single-flight reconnect loop with exponential backoff +
  jitter (1 s → 60 s); failed-connect re-entry absorbed by the guard; initial connect
  uses the same loop.
- **A4 Resubscribe race** — subscriptions re-established in `ConnectedAsync` (never the
  disconnect path); "connected but broker has no subs" can no longer happen.
- **A5 (bridge side) Subscription persistence** — shipped 2026-08-07, **removed
  2026-08-11**: it kept stale subscriptions alive across VRChat exits. Subscriptions
  now live for exactly one world session — cleared on world RESET *and* on VRChat
  window loss. A bridge restart mid-session needs a world rejoin; protocol fix tracked
  as A5b.
- **A6 QoS 1 subscriptions** — all broker-side subscribes now AtLeastOnce.
- **A7 LWT + bridge status** — retained JSON on `<base>/bridge/state`
  (online/offline/session/version), LWT flips to offline on ungraceful death; graceful
  stop publishes offline. Drop notices on `<base>/bridge/dropped` (A12).
- **A8 Ping timeout** — world marked disconnected after `PingTimeoutSeconds` (default
  35 s, config + UI) without a PING; auto-recovers when pings resume in-session.
- **A9 Stale-key visibility** — `udonmqtt_commands_rejected_stale_key_total` + rate-
  limited WARN instead of silent drops.
- **A12 Drop notices** — oversized inbound messages publish a JSON notice to
  `<base>/bridge/dropped`.
- **B1 Channel-health counters** — World Badlines, Quota Drops, Queued Records
  (new `udonmqtt_keyboard_queue_depth` gauge + per-connection depths in the
  subscription list), Last World PING age (new
  `udonmqtt_world_last_ping_timestamp_seconds`); red highlighting on badlines/quota.
- **B3 Settings validation** — protocol-limit clamps + port/timeout sanity on save,
  live worst-case-line vs pong-timeout warning in the Rate Limiting group,
  **Save & Restart** button while running, dead `LogSearchTimeoutSeconds` removed from
  the UI (kept in config for compatibility), defaults shown in tooltips.
- **B4 Log viewer** — severity coloring (error/warn/debug), live text filter, Copy and
  Open-Log-Folder buttons.
- **B7 In-process metrics** — the Status tab reads the metric registry directly; a
  metrics-port conflict no longer blanks the GUI (HTTP endpoint unchanged for
  Prometheus).
- **B13 (part) Test Connection** — connects with current unsaved values via the exact
  option-building the bridge uses, reports result without starting the bridge.
- **B14 (part) Status glyphs** — ✓/✕ instead of color-only dots.
- **B15 (part)** — stop confirmation while a world is connected; Open Log Folder.

Shipped in v1.1.0 (2026-08-05):

- **SUB ack lost → world waits forever** — duplicate SUBs now always re-ack.
- **SUBACK reason codes unchecked** — per-topic codes ≥128 now rejected.
- **Connection ID collision invisible** — WARN + last-wins replace +
  `subscription_info` metric + GUI list; arbitration still open as A11.
- **Dead logging on broken stdout** — file write ordered before console, console
  wrapped.

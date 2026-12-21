# Keyboard Ingress - Character Delivery Semantics

Keyboard ingress is compiled in only with `-p:KeyboardIngress=true` ([Build options](../README.md#build-options)); the default build and the releases send over MIDI.

How characters sent by the bridge travel into an Udon script, and the Unity input-buffer rules the design depends on. Researched and verified against the Unity 2022.3 documentation, [UnityCsReference](https://github.com/Unity-Technologies/UnityCsReference/blob/2022.3/Modules/InputLegacy/Input.bindings.cs), player-loop references, and the VRChat creator docs (VRChat currently runs Unity 2022.3.22f1, legacy Input Manager).

Terminology note: the bridge **sends** characters to the VRChat window as standard Win32 window messages - the same mechanism a keyboard uses. Nothing is injected into the VRChat process; see [Sending, not injection](#sending-not-injection) below and the TOS section in the [README](../README.md#vrchat-tos-compliance).

A visual version of this pipeline (including the egress return path) lives in [keyboard-ingress-flow.html](keyboard-ingress-flow.html).

## Delivery pipeline

```
KeyboardManager (bridge)
  └─ PostMessage(hWnd, WM_CHAR, ch)      one message per character, posted to the
                                          VRChat window thread's Win32 message queue

VRChat / Unity player (window thread)
  └─ message pump                         queued messages persist until the player
                                          drains them - nothing is lost between frames
  └─ legacy Input Manager rebuild         once per rendered frame, in the player loop's
     (EarlyUpdate.UpdateInputManager)     input update, before FixedUpdate/Update/LateUpdate
  └─ Input.inputString                    every character that arrived since the previous
                                          frame, concatenated into one string

Udon world (receiver, UdonMQTT world package)
  └─ Update() reads Input.inputString     every rendered frame
  └─ accumulator string                   lines can span many frames
  └─ '|' terminates a LINE                base64-decoded into a TB2 container of one
                                          or more records, each dispatched in order
```

**TB2** (*tag-batch, version 2*) is the ingress wire format - the redesign that replaced the original one-JSON-object-per-line scheme. Each record is a single tag character (`m` data, `k` connection key, `s`/`r`/`u` acks) followed by positional, length-framed fields - `m<id>,<len>:<payload>;` - so several records can be batched into one keyboard line and parsed in Udon without any JSON handling on the hot path.

## Sending, not injection

`WM_CHAR` is the exact message a hardware keystroke produces after `TranslateMessage` - the same translated-character path used by touch keyboards, IMEs, and accessibility tools. Every instruction that processes it is VRChat's own, unmodified code. "Injection" means placing foreign code or data *inside* the target process; nothing in this channel crosses that line:

- **HWND, not a process handle.** The only handle the bridge holds is an `HWND` - a public window identifier any process can look up (`FindWindow`), verified by PID against `VRChat.exe`. The bridge never calls `OpenProcess` and has no access into VRChat's process.
- **The kernel owns the transport.** `PostMessage` hands the two parameter words to the window manager (`win32k`), which copies them into a posted-message queue *it* owns. At no point does the bridge write into VRChat's address space (`WriteProcessMemory`), create threads there (`CreateRemoteThread`), or hook its code paths (`SetWindowsHookEx` with a DLL, IAT/inline patching).
- **Delivery is pull, not push.** VRChat's own message loop (`GetMessage`/`PeekMessage`) dequeues each message when its window thread chooses to. The sender cannot force any code to run in the target - the receiving code path is the same one every keystroke takes.
- **No synthesized key state.** The bridge never posts `WM_KEYDOWN`/`WM_KEYUP` and never calls `SendInput`. `Input.GetKey` never sees anything, so no movement, jump, or other keybinds can trigger - only translated character input that feeds `Input.inputString`, an API [VRChat's official Udon documentation](https://creators.vrchat.com/worlds/udon/input-events/) lists as available to worlds.

Anti-tamper (EAC) has nothing to observe: no process handle, no memory access, no altered runtime behaviour. Functionally the channel is identical to typing on an on-screen keyboard.

## `Input.inputString` rules

These are the load-bearing facts the channel is built on:

**It is a one-frame snapshot.** The Unity docs define it as "the keyboard input entered this frame (Read Only)" ([2022.3 scripting reference](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Input-inputString.html)). The engine rebuilds it once per rendered frame during the player loop's input update (`Initialization.SynchronizeInputs` / `EarlyUpdate.UpdateInputManager`), which runs before `FixedUpdate`, `Update`, and `LateUpdate`. Each frame's rebuild replaces the previous frame's string - characters live exactly one rendered frame, whether or not anything read them. (Unity never documents the exact clear point in prose; this model is derived from the frame-scoped definition plus the player-loop structure, and no contradicting evidence exists.)

**Reading is non-destructive.** The property is a pure extern getter with no managed-side logic (`public extern static string inputString { get; }` in UnityCsReference). Reading it does not consume anything: repeated reads within a frame return the same string, and multiple scripts can poll it in the same frame without stealing characters from each other. There is no API to clear it.

**A loss-free receiver must read every rendered frame.** Because the buffer only lives one frame, `Update()` (or `LateUpdate()` - the value is identical anywhere in the frame) is the only safe cadence:

- `FixedUpdate` runs zero-to-many times per rendered frame - it duplicates characters at low framerate and misses whole frames at high framerate. Community consensus is unambiguous: never read the legacy Input Manager from `FixedUpdate`.
- Any slower poll (timers, delayed events) silently drops every frame's characters it doesn't observe.

The receiver in the UdonMQTT world package therefore reads in `Update()` and accumulates into a persistent string until a `'|'` terminates the line. The accumulator is mandatory: a line routinely spans many frames.

**Characters are never lost *between* frames.** `PostMessage` places each `WM_CHAR` in the window thread's message queue, where it persists until the player pumps it. A slow frame on the receiving side simply means the next frame's `inputString` is longer - Unity's own docs example (`foreach (char c in Input.inputString)`) is designed for multi-character frames. This is why the bridge can pace sends by wall clock without synchronizing to the receiver's framerate.

**The hard limit is the Win32 queue, not Unity.** Windows caps posted messages at 10,000 per queue; beyond that `PostMessage` returns `FALSE` with `ERROR_NOT_ENOUGH_QUOTA` and the character is silently dropped unless the sender checks the return value ([PostMessageW docs](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew)). The bridge's token bucket (default 800 chars/s, 1600 burst - see the [configuration reference](../README.md#configuration-reference)) keeps the outstanding backlog far below this. No Unity-side length cap for `inputString` is documented anywhere. The bridge checks `PostMessage`'s return value: a quota drop aborts the current line, increments `udonmqtt_keyboard_chars_dropped_quota_total`, and a residue `'|'` re-frames the channel before the next line.

**ASCII only.** The docs state `inputString` contains only ASCII characters. The base64 payload plus framing characters sit safely inside that alphabet; the wire format must never extend past 7-bit ASCII.

**The line delimiter is `'|'`, not Enter.** TB2 deliberately terminates lines with a plain printable character outside the base64 alphabet: Enter is the one key that could submit VRChat UI (the chatbox) if a text field ever had focus. With `'|'` no Enter is ever posted - even a focused text field would only accumulate text, never submit - and the minimum line interval (`MinLineIntervalMs`, historically named `MinNewlineIntervalMs` when it was an Enter-safety margin) is a pure pacing knob. `'|'` is the only terminator; stray `'\n'`/`'\r'` from a human Enter keypress are outside the base64 alphabet and are skipped by the receiver's decoder like any other stray keystroke.

## Focus behavior

`inputString` is fed by translated **character messages**, not by raw key state (Unity: "Text input is tied to key repeat on the system"). That distinction explains the bridge's focus split:

- Messages posted with `PostMessage` land in the window's queue regardless of focus, so the keyboard channel works while VRChat is unfocused (Run In Background keeps the player pumping and rendering).
- Raw key-state and axis polling (`Input.GetKey`, joystick axes - used by the joystick ingress) is focus-gated by the OS and stops when the window loses focus.

No official Unity or VRChat documentation covers unfocused delivery either way - the working bridge is the empirical evidence. On the VRChat side, `Input.inputString` is explicitly listed as available to Udon in the [official Input Events documentation](https://creators.vrchat.com/worlds/udon/input-events/), and UdonSharp `Update()` runs unthrottled every frame.

## Known caveats and untested edges

- **VRChat text-input popup (chatbox):** VRChat documents that Udon "can't detect input" while its menus or the text-input popup are open - but that gating provably applies to VRChat's Input-Events layer, not to direct legacy `Input` polling (a bug tracked since 2023 shows `Input.GetKeyDown` passing through open menus). Whether the chatbox consumes characters before they reach `inputString` is untested; avoid sending while the chatbox is open until verified.
- **Editor testing is unreliable:** ClientSim under VRCSDK 3.6.1 broke `Input.GetKey` in Play Mode (editor-only; real builds unaffected - [ClientSim#117](https://github.com/vrchat-community/ClientSim/issues/117)). Validate the channel in a real build, not just Play Mode. In-editor, the UdonMQTT Editor Driver injects test messages directly instead of using the keyboard channel.
- **IME:** an active IME composition can divert character input away from `inputString`. Undocumented interaction; hosts running the bridge should not have an IME active in VRChat.
- **Framerate ties throughput:** everything in this channel scales with the receiver's rendered framerate. Timeouts and rate expectations on either side should be expressed in wall-clock time, never in frame counts.

## Sources

- [Input.inputString - Unity 2022.3 Scripting Reference](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Input-inputString.html)
- [Input class - Unity 2022.3 Scripting Reference](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/Input.html) ("Input flags are not reset until Update")
- [UnityCsReference - Modules/InputLegacy/Input.bindings.cs](https://github.com/Unity-Technologies/UnityCsReference/blob/2022.3/Modules/InputLegacy/Input.bindings.cs)
- [PlayerLoop.EarlyUpdate.UpdateInputManager](https://docs.unity3d.com/2022.3/Documentation/ScriptReference/PlayerLoop.EarlyUpdate.UpdateInputManager.html)
- [PostMessageW - Win32 API](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew)
- [VRChat Udon Input Events](https://creators.vrchat.com/worlds/udon/input-events/)
- [VRChat current Unity version](https://creators.vrchat.com/sdk/upgrade/current-unity-version/)

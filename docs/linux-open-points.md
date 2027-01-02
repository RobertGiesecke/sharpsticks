# Linux: open points

Windows comes first. Most of this page hasn't run on a Linux machine: the Linux code builds (`dotnet build src\App -r linux-x64`) and its parts are unit tested with fakes. Profiles and the rule for `/dev/uinput` were tried on Linux Mint and CachyOS.

## Not built

- **Tray icon.** It is a StatusNotifierItem with a com.canonical.dbusmenu menu (`DBusTray`), and notifications go to org.freedesktop.Notifications. Only tried against a made-up bus so far. To look at on a real desktop: the icon itself, either mouse button, the marks in the menu, the panel started again while the app runs, and a notification. GNOME shows no such icons without an extension, so the editor keeps "Quit SharpSticks".
- **Mouse and keyboard as inputs.** `LinuxHostInput` has no mouse and no keyboard, so routes from them, and keys in Listen, do nothing.
- **Sound** when two profiles could start. Windows only.
- **An Apply that needs a new process** is an unplug for the game: the open uinput device isn't given to the new process, so it goes away and comes back. An Apply that keeps the process doesn't do that.

## Built, never run

- **Sounds of macros** (`LinuxSoundCall`): through `libpulse-simple`, which PipeWire has as well. WAV files are read by SharpSticks, all others by `libsndfile`, which reads MP3 from version 1.1 on. Without the libraries the profile runs, with a problem that names what is missing. A sound that is ended while only its last part is left plays to its end, because `pa_simple_drain` can't be interrupted. To look at: whether a sound server without a device still lets a sound end. If it doesn't, a macro stops waiting 5 s after the length of the sound.
- **Speech of macros** (`LinuxSpeechCall`): starts `spd-say` from speech-dispatcher for each text. Ending `spd-say` doesn't end the voice, so `spd-say -S` runs after it. That ends whatever is being said at that moment: if two texts of a profile wait for each other, it can be the other one. After that, the next `--wait` comes back at once, and the end of the text is guessed from its length. Without a sound card `--wait` never comes back, so a macro stops waiting after a time that depends on the length of the text. All of this goes away with the protocol of speech-dispatcher itself, see the TODO there. To look at: which names of voices `--synthesis-voice` takes. The voices aren't listed yet.
- **Programs that macros start**: the same code as on Windows. A program that forks stays a child of the profile until it ends.
- **Recording a macro**: only the buttons of devices, as long as there is no keyboard and no mouse as an input.
- **Programs that start and stop** (`LinuxProcessWatcher`, `LinuxProcesses`): reads `/proc`. Untested against games started through Proton or Flatpak, where the process name differs from the exe's.
- **Garbage while a program is looked for** (`LinuxProcesses`): each round reads the name and the command line of every process as new strings, and every path is one too. It is outside of the frame loop, but the collector stops all threads. Without them it takes native calls (`open`, `read`, `readlink`) with buffers that are used again, and a real machine to try them on.
- **Which window is in front** (`LinuxFocus`): X11 only. On Wayland it can't be told; a profile that pauses out of focus keeps running there, with a warning on that PC.
- **Several paused profiles**: a uinput device is gone when it is closed, so it can't be given up and taken back as a vJoy device can. A paused profile whose output another one needs says where it was and ends; it starts again in that mode when its turn comes. A game sees the device disappear and come back. Passing the open handle to the other process would avoid that.
- **An axis, button or hat that a connected device doesn't have** counts as let go, as on Windows. What the device has comes from evdev (`LinuxInputDeviceInfo`). The rule is tested with fakes that read such an axis as Linux does, never with a device.
- **Start with the PC** (`AutostartEntry`): a `.desktop` file in `~/.config/autostart`.
- **Second start opens the running editor** (`RunningEditorFile`).
- **Opening code** in an editor: finding the installed editors reads Start menu shortcuts and file associations, which is Windows only. What Linux finds is unchecked.
- **Hats of a virtual stick** (`LinuxOutputDevice.SetHatState`): two axes each, from `ABS_HAT0X` on. Tested with a made-up device that notes what is written to it. Whether games and Steam see them as hats is unchecked.

## Device IDs

- An ID is a hash of bus, vendor, product and serial number; without a serial number the port, and without that the event file. The firmware version is left out, so that an update of the device keeps its ID.
- Two equal devices without serial numbers are told apart by their port: plugged into another port, they swap or are not found.
- IDs written by older builds are still found (`FormerInstanceGuid`), and the next save stores the new one.

## To try on a real machine

- A profile made on Windows, opened unchanged: which devices are found and by what.
- `sharpsticks setup` itself: its rule works, but the command, and the button `Set up` in the editor (`pkexec`), were only tested with a made-up system. So was `sudo sharpsticks setup`, which reads the rights of the user from the ACL and the groups of `/dev/uinput`. `uaccess` needs systemd-logind or elogind; without one of them, the rule allows nothing.
- The output device (`uinput`) as a game sees it: axis ranges, button numbers, hats.
- Apply while a profile runs: the handover between the old and the new process.
- The editor in the default browser, started from the terminal menu.
- Extensions that write to a device: `FindPath` gives the event file there, and an extension may need the `hidraw` one. `FindParts` finds nothing on Linux yet.

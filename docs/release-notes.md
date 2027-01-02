# Release notes

## Next version (since 0.1.0-preview.3)

### Check these when you update a script

Scripts that use the packages normally need no changes in their code. A few things behave differently:

- Held keys and mouse buttons are released when `Run` ends.
- When the layer changes, an axis is centered only if the new layer doesn't drive it. It used to jump to the center first.
- `SharpSticks.Config` no longer brings the packages for your platform with it. If you reference only `SharpSticks.Config`, add `SharpSticks.PlatformDefaults`.
- Layers that activate each other forever, and a key that holds itself down, are now errors when the setup is built.
- While a macro runs, up to 16 further presses of its button wait for their turn. More are dropped, each with its release. There was no limit before.
- A macro step that returned `RunAgainNextFrame` waited for the next input. It now runs in the next frame.
- When a device is unplugged while the script runs, its buttons are released and its axes go to their neutral position. The script goes on when the device is back. `SuperviseDevices = false` turns off the watching for returning devices.
- `FineAxisRoute.Binding`, `AbsoluteRelativeAxisRoute.Binding` and `AxisBindingWithModifier.SourceAxis` are now an `IAxisSource`, so calculated axes work there too. Making them is as before. Only code that reads one of them and needs the device or the axis has to ask first: `route.Binding is AxisBinding axis`. Packages that use them have to be built again.
- An axis, button or hat that a connected device doesn't have counts as let go too, as on an unplugged device: the axis is at its neutral position. On Windows such an axis used to be read as pushed all the way to one end, so its route held the output there.
- While the lever of a fine axis (`FineAxisOptions.SwitchAxes`) is pulled, only the fine output moves now, and stops at its end. When the lever is let go, the coarse output takes over at once. Before, the coarse output also took over while the lever was pulled, for values above `FineAxisScale`. `Overflow = FineAxisOverflow.CoarseTakesOver` brings that back. Profiles change in the same way, and the editor has the choice as "Larger values while pulled". Without a lever nothing changes.
- A modifier that moves by itself, such as one that fades or smooths, goes on when no input moves, also inside another modifier. Inside a blend, merged axes or the value of another axis it used to stop halfway.
- A smoothed lever of a blend (`LeverSmoothingTimeConstant`) now arrives at its end without `Stateful` too. Before, the output could stop short of it when the lever stood still.
- The overlay (`SharpSticks.Overlay.Integration` and what belongs to it) has its own repository now, github.com/SharpSticks/SharpSticks.Overlay, and its own version. A script that uses it needs at least `0.1.0-preview.4` of it.
- Buttons of a vJoy device that are held when a script ends are let go. They used to stay pressed until something else wrote them.
- A macro that is stopped halfway, by another layer, a pause or `CancelAndRestart`, also lets go of the keys and mouse buttons that it has pressed. Before, only buttons of virtual devices were let go.
- `AxisZoneRoute.PulseDuration`, the same in the other kinds of zones, and `AxisZoneState.Margin` can be null now, which means the usual value. Setting them is as before. Only code that reads one of them has to expect null.

### New for scripts

- Hats of virtual sticks: `vJoy.BindHat(1, HatDirection.Up)` can be pressed like a button, by routes, zones and macros. Up and right together push the hat to up-right. Say how many hats it has with `Hats` in `[OutputDevice]`, or when you call `Register`. In “Configure vJoy” they have to be continuous.
- `stick.RouteAllTo(vJoy)` routes all axes, buttons and hats of a device at once that have no route yet.
- A running setup can use one of its outputs by itself after some seconds, to bind it in a game: `ISendingRuntime`.
- Your own modifiers, macro steps and calculated inputs, in classes marked with `DeriveConfig`. The editor shows a form for their settings. A calculated axis can go wherever an axis of a device can be a position: into fine axis routes, absolute-to-relative routes, and as the lever of a blend.
- Your own outputs: a class derived from `ButtonTarget` with `DeriveConfig` can be pressed and let go like a button of a virtual device or a key, by routes, zones and macros. `SharedConnections` opens a device once for all outputs that need it.
- Your own calculated inputs can also bring in data from outside, such as what a game or another program reports: their runtime object implements `IOutsideRuntimeSource`. The setup closes it at the end, wakes up when it calls `Set` of `IRuntimeContext.OutsideSignal`, and lets go of everything it works while there is no data.
- A class derived from `Connection<TClient>` with `DeriveConfig` describes the way to something outside, such as a game or a server: its address, a port, a passphrase. Your calculated inputs, outputs, modifiers and macro steps take it as a setting and share one client. `[Secret]` marks a text that is never shown and never written into a profile or a script.
- If an output and a calculated input of yours are about the same thing outside, such as a shift state of a stick, `INamesOutsideState` lets both name it. A setup that sets what it reads is then refused.
- The editor lists everything that an extension offers with `[OfferedEntries]`, with what it says now. `Subject`, `ValueName`, `IsCombination` and `Unit` of `OfferedEntry<T>` put entries together that belong together.
- `height.AsAxis(0, 200)` makes an axis from such a number: from 0 to 1, or the other way round with the numbers swapped. `temperature.AsCenteredAxis(-2, 2, 12)` makes one from -1 to 1, with the center at 2. More points between the ends bend the line. Without data the axis rests at 0.
- An extension can give numbers in their own unit with `IComputedValueSource`, such as a height in m. Expressions compare them: `[Height] < 50` in the editor, `height < 50` in a script. They replace axes with `IReportsNumber`, which will be removed.
- What an extension can do with one device only can differ from device to device. A static method with `[OfferedFor]` gets a `DeviceDescription` and returns the entries for that device. They stand on the tab of the device, below its own controls.
- `[ChoosesOnly]` on such a class means that it may choose modes and curves, but not press anything. Profiles that use it as the input of a route or a macro are refused.
- `[AdvancedSetting]` on a setting of your own class is for what most people never need to change: the editor shows it only after a click on "Advanced".
- Settings that are set once: how long a tap may last, the margin of zones and the pauses of macros can be given for a whole setup with `Defaults = [new TapTimes { LongestMs = 250 }]`, for a layer with `layer.Defaults<TapTimes>(times => times with { LongestMs = 180 })`, or under a name for single places. `DefaultsOfThisPc = SharedSettings.ReadThisPc()` also takes what is set for all profiles in the app. The margin is a part of the whole travel there, so 0.01 is 0.02 for an axis from -1 to 1. Without any of it nothing changes.
- An extension can have such settings too: a record derived from `SharedSettings<T>`, which its classes follow with `context.Follow(Times)`. `[InPlaceOf]` marks a setting that counts instead of one of them at a single place.
- Several modifiers one after the other: in `curve.Then(blend)`, the blend gets what the curve gives. It can stand wherever a modifier can, also inside another one.
- A button can count in other ways than while it is held: `Tapped()`, `HeldFor()`, `PressedTwice()`, `PressedOnce()` and `ToggledOrHeld()` work on everything that is a button, also a hat direction, a key or a zone. `trigger.Tapped()` and `trigger.HeldFor(500)` in two routes give one button two functions. With `trigger.PressedWhile(shift)`, Shift only counts at the press, and the press then lasts until the trigger is let go.
- `IButtonModifier` and `IRuntimeButtonModifier` are gone. Nothing ever called them.
- A curve through any number of points, straight or rounded: `new PointsCurve { Points = [new(0, 0), new(0.5, 0.2), new(1, 1)], SameOnBothSides = true }`. A rounded one never goes beyond its points. `AxisCurve.ToPoints()` makes one from a curve with an exponent, and `PointsCurve.Deadzone` one from the four values of a deadzone.
- `RoundDeadzone` is a deadzone in the shape of a circle for the two axes of a stick. `RoundDeadzone.ForBoth` makes the one for each axis.
- `Trim` moves the center of an axis with buttons: hold the position of now, more, less, and back to zero.
- `MovedAxis` is an axis that stays where it is until a small stick or two buttons move it, such as a throttle.
- `lever.RouteSteps(...)` presses a button or a key for each step that an axis moves up, and another one for each step down.
- A zone can count only if the axis comes from below or from above, with `Entry`.
- Merged axes have two more modes: `FartherFromCenter` and `CloserToCenter`. `Modifier` in `MergeAxesOptions` is for what comes out of both, such as one curve for a rudder of two toe brakes.
- An extension can run something for as long as a profile or a script does, with a class that implements `IProfileCompanion`. It starts before the devices are opened, says in a sentence what is wrong, and ends after they are closed. A script has it in `Companions = [new NowRunning { FilePath = "now.txt" }]`.
- An extension can make a profile of a file of another program, with a class that implements `IProfileImporter` and has `[ImportsFiles("Setup", ".xml")]`. It lists what it can't take over, and asks which device is which. Give the package the tag `sharpsticks-import`, and the editor offers it in “Import…”. For a file that nothing on this PC reads, “Import…” asks which extension can.
- `BuildOptions.AtStart` puts output axes somewhere until somebody moves them: `AtStart = [vJoy.BindAxis(Axis.Z).StartAt(-1)]`.
- `WithEnds` says where a worn axis really ends and rests. What is left of its travel is then all of it.
- Zones, toggles and inverted buttons as inputs. `InEqualZones` divides an axis into several zones of the same width.
- `seesaw.SplitIntoHalves(...)` is the opposite of `MergeWith`: one axis moves two outputs, each with one half of its travel. `SplitAxisOptions` says where it is split, how far around that both outputs rest, and whether each moves over its whole travel or from its center. Each half has its own modifier.
- Hat switches: every direction can be used like a button, for example `Stick.Hats.Hat1.Up`. Up, right, down and left also count as pressed on the diagonals beside them.
- A layer can replace or block a single inherited route.
- Curves of a running setup can be changed without building it again, with `BuildOptions.EnableLiveTuning`.
- `BuildOptions.PauseWhen` and `PauseUnless` pause a script, for example while the game isn't in front. `BuildAndRunAsConsole` has them too, and `WhilePaused` says where axes stay meanwhile.
- `FallbackTo` says where an axis goes when its device is gone.
- Packages can say in their tags for which devices or games they are, and the editor then suggests them to people who have those. The README of a new extension has the list of tags. Packing warns with `STICKS054` if a class asks for devices of a maker and the package has no tag for it.
- New extensions get an id such as `YourName.SharpSticks.ButtonBox`. Ids of those you have already stay as they are.
- Macros can repeat: `Repeat = MacroRepeat.Times(5)`, `MacroRepeat.WhileHeld()` or `MacroRepeat.UntilPressedAgain()`, each with a pause of its own if it needs one.
- `Macros.WaitForNextPress()` makes a chain: each press runs the next part. With a time, a press that comes later starts over. `Macros.WaitForRelease()` waits until the button is let go.
- `OthersWait = true` in a macro: no other macro begins while it runs.
- `vJoy.BindAxis(Axis.Z).MoveTo(1, TimeSpan.FromSeconds(2))` moves an output axis as a step of a macro. What changed last counts, so a route to the same axis takes over when its input moves.
- Macros can play a sound, say a text, start a program and end the script: `Macros.PlaySound`, `Say`, `StartProgram` and `StopProfile`. A script that uses none of them doesn't get any bigger. `BuildOptions.MacroHost` replaces what the system does for them.
- `button.RouteToMouseMove(MouseMoveDirection.Left, speed: 400)` moves the mouse steadily while the button is held.
- `PressShortly`, `Macros.PressKeyShortly` and `Macros.PressMouseButtonShortly` hold for the time in `MacroTimes`, which is 15 ms as before.
- `Name` in the options of `ComplexRoute` says what the route is for, such as "Hold for gimbals". The editor calls it that when the script is imported.
- `button.BackToPreviousLayer()` goes back to the layer that was chosen before, and so does the macro step `BackToPreviousLayer()`. `TakesOverNothing = true` on a layer makes one that has only its own routes: everything else does nothing while it is active.
- `StartLayer` says in which layer a setup starts. With `LastLayer = new LastLayerFile("flight.layer")` it starts in the one it was in when it ended. `PauseWhilePressed` pauses it for as long as a button or a state is on.
- Both triggers of an Xbox controller are axes of their own on Windows: the left one is `Slider1`, the right one `Slider2`. The axis that they share is still there. A profile calls them “Left trigger”, “Right trigger” and “Both triggers” when the controller is added.

### New: profiles and the tray app

- Profiles are JSON files in `~/sharpsticks/profiles`. The tray app runs one at a time, and also works from a terminal. On Linux it has the same icon where the desktop shows such icons, its menu is in the terminal as well, and the editor opens if there is none.
- On Linux, the app says at the start what is missing on the PC, and `sharpsticks setup` allows virtual sticks. The editor shows it too, also as a problem of each profile with a virtual stick, with a button that sets it up. Profiles can start right after that. `setup uinput` in a script does the same. It no longer adds you to the group `input`, whose members can read every keyboard. With `sudo` in front, both do it at once.
- The app is ready to download for Windows and Linux, on x64 and ARM. There is a smaller one without the editor. It asks in its menu, or with `sharpsticks allow`, before extensions may run.
- `sharpsticks run` says which devices it waits for, and when they come and go.
- A device of which a profile only has the name is found, if only one connected device is called so.
- The app can start when you log in. Its menu has a switch for that, and so has the Settings page.
- A profile can start with a program and pause while that program isn't in front. If several profiles fit, the order on the Settings page decides. While you still have to choose one, a sound tells you, which you can turn off there. A profile you start yourself runs until you stop it, start another one, or choose Automatic in the tray menu.
- Several profiles can be paused at the same time, and only one runs. A paused profile keeps its mode, and its outputs unless the running one needs them. The editor shows its live inputs in that mode.
- When a profile stops, it releases its buttons on the vJoy device, and its axes stay where they are. If its process was killed, the app releases the buttons and the hats.
- On a PC that can't tell which window is in front, such as Linux with Wayland, a profile that pauses out of focus or has a state "program in front" runs all the same: "in front" then counts as true while the program runs. The editor says so with a warning on that PC only.
- The editor opens in the browser from the tray app and edits everything without code: modes, routes, curves and blends, macros, zones, devices and names.
- "Export profile…" saves a profile with its devices as one file for another PC, also with the pictures of the devices and the sounds of its macros. A file with pictures needs this version there. For an older one, export without pictures.
- One device library for all profiles: names, resting positions, grouped inputs and pictures of a device are set once. A profile can have some of it for itself, and the editor lists what differs. If a profile follows another library than the others, "Use one library…" on the Devices tab makes one of them.
- A profile whose file can't be read is still in the list. A page says what is wrong and in which line, and offers its last good version. The damaged file is kept.
- A profile with several modifiers one after the other needs this version. An older one leaves its file alone, but doesn't show the profile in the editor.
- The editor has the same address each time the app starts, so a bookmark works, and the browser can install it as an app of its own. The address contains a key, which each installation makes for itself. On the Settings page you can make a new one, or have a new one at every start.
- If you open the installed editor or a bookmark while SharpSticks isn't running, a page says so. On Windows it has a button that starts SharpSticks, and then goes on to the editor. For this button, SharpSticks registers the link `sharpsticks:` for your user when it serves the editor. `sharpsticks remove-link` removes it again, for example before you delete SharpSticks.
- `sharpsticks --no-editor` starts the tray app without the editor, so nothing listens on a port. Profiles still start, pause and stop with their programs, and from the menu.
- One profile can run while no other profile’s program does: “While no profile’s program runs, run” on the Settings page.
- A program can be given with its folder: `bin\game.exe` is only the one in a folder `bin`.
- “Show the log” has what the app and the running profile said since the app was started. It is only kept in memory. “Copy” leaves out your folders, the key of the editor and passphrases.

### New: the editor

- Every valid edit is saved. While a profile runs, Apply puts the edits into it. The outputs keep their values, unless you changed which outputs the profile uses. If you only changed names, macros that are running go on too.
- With Tune while running, a curve changes in the running profile while you drag it.
- What an extension needs to reach a game or a server is set once for all profiles, below the extension on the Profile tab, which also says whether it works. A profile can have its own, and there can be several with names. The settings stay on this PC: profiles, versions and exported files only have the name.
- Where an extension fits a connected device or a program of the profile, the editor says so there, with buttons to add it. A notice says it once for each extension. "Don't suggest" keeps one away for good, and the Settings page can bring it back or turn all suggestions off. The app compares the list of all extensions on your PC, so nuget.org never hears which devices and games you have.
- "Add extension…" says for each extension what it is for, lists what fits the profile first, and has filters for games and for devices. Search also finds the name of a game.
- When a device is unplugged or comes back, the editor says so and shows which routes wait for it.
- Live values on routes, inputs, outputs and curves, also without running the profile.
- The modes at the left can be made wider or narrower, or hidden. A button before the tabs then says which mode is shown, and changes it.
- Listen: press or move a control and the editor finds it, also on a device the profile doesn't have yet or that you plug in just then. Where a key or a mouse button fits, it finds those too.
- Listen and the lists for choosing an input also take a key you press in the editor itself, and the right and middle mouse buttons. Tab, Enter, Escape, the arrows, F2, anything with Ctrl or Alt, and the left, back and forward mouse buttons keep what they do in the editor: press those while another window is in front.
- Every list of outputs begins with the next free one: the one after the output that you used last, and the lowest free one. A new route is Insert, the button, and Enter.
- Hats of virtual sticks are outputs like buttons, one for each direction. A whole hat goes to a whole hat at once: choose "Hat 1, all directions" or "The whole hat…" for a new route. Up and right together push it to up-right. The details of a virtual stick say how many hats it has, and what to set in "Configure vJoy" if it has too few.
- "Route everything…" sends all of a device that has no route yet to a virtual stick, each to the same number or the next free one. You see the list first and can take lines out. It is in the details of a device and on the Outputs tab.
- "Send it in 3 s" on an output helps to bind it in a game: press it, go to the game, and the running profile uses only this output for a second, or three times.
- Routes that merge two axes, split one into two halves, make an axis finer, or turn a relative axis into an absolute one. "Add route" has them under "More than one input or output" once you have chosen an axis, and merging and splitting are also in the menu of a right-click on an axis and in the search. After the second axis of a merge, you choose what should come out: one goes left and the other right, the one that is pushed further counts, or both add up. The details show both inputs and the result. What comes out can have a modifier of its own: click "Comes out" below the two inputs.
- An axis that is split, such as one seesaw for two brakes, has both halves in one graph. An older version doesn't open a profile with one.
- “When” beside a button says how it counts: held down, tapped, held longer, pressed twice, pressed once, switched by each press, switched by a tap or while held, or pressed while something else is true. It is there for routes, macros, modes, states and everything else that takes a button. “Add what a longer press does…” gives the button of a route a second function. An older version doesn't open a profile that uses this.
- Stages that are active only while a button is held.
- A tab for everything with a name that several routes can use: curves, blends, smoothing, lists of steps and the modifiers of extensions. It shows what uses each of them, and you edit one there as in a route. If you remove one that is used, each route gets its own copy, or another one that you choose.
- All settings of a blend have a field. Those that most people never need, such as a curve for the lever, are below "Advanced".
- Several modifiers one after the other, as a list of steps that you drag, also from one list to another. "Add step" asks what the step should do: a curve, smoothing, a blend, or one that has a name already. Hold Ctrl to copy. The graph shows one step or all of them.
- A curve through your own points: drag them in the graph, double-click to add one, press Delete to remove one, or type the numbers. “Use points instead” begins with the curve that is there.
- A round deadzone for the two axes of a stick, and a trim with buttons. An axis that stays where it is until a small stick or two buttons move it, such as a throttle.
- Steps of an axis: a press for each part of its travel, such as every 5 %. A zone can count only if the axis comes from below or from above, and the page says when it never can.
- “Measure” on an axis of a device: move it to both ends and let go, and a worn axis reaches its ends and its center again. In Devices, “Measure the ends…” does that for all axes at once. An output axis can have a place “At the start”.
- States: a part of an axis, a running program or another button can be used like a button, in routes, macros and modes. An extension can add states of its own, such as what a game reports, and says there why it has no data.
- Macros that can be pressed again while they run, that move the mouse, and whose steps can be dragged.
- Macros can repeat: a number of times, while held, or until pressed again. Their steps can also wait for the next press or until the button is let go, move an axis over some time, play a sound, say a text, start another profile or stop this one. Other macros can be kept waiting until one is done.
- Record the steps of a macro: press keys, mouse buttons and the buttons of your devices, with or without the times between them.
- A macro can start a program. The editor shows the whole command and asks you first, on each PC and again when the command changes, so a profile from somebody else never starts anything by itself.
- A button can move the mouse steadily in any direction while it is held.
- A macro can have a name that says what it is for, and is then called that everywhere. An older version loads such a profile too, but leaves the name out when it saves.
- Defaults: how long a tap may last, the margin of zones and the like are set once, in the tab “Profile”, in the details of a mode, or in the settings for all profiles. A field that follows them shows the value that counts and where it is from. With a right-click, a value that was tried at one place counts for the mode, the profile or everywhere.
- The list of versions on the Profile tab can be made higher or lower by its upper edge, and hidden. All that is above it has one scroll bar.
- Versions of a profile with their changes, branches, and taking changes over from one branch into another. Several editor windows stay in step.
- Device files that several profiles share.
- All zones of an axis are on one bar: drag the middle of a zone to move it, or one of its ends. "Zones on this axis" says how many there are, and "Make all equal" gives them the same width. Shift+click selects several, for making only those equal. A zone stands in the lists of states and inputs only if you check "List as a state". It works without that, and choosing an input still finds it. In a script, `.ListedAsState()` says the same.
- A number that a game or a device reports is a value, with its own unit: compare it, such as `[Height over ground] < 50`, or put zones on it. What an output shows can follow it too, such as a light that gets brighter near the ground. Where a route needs an axis, "Make an axis from…" makes one from it, and you choose which numbers are its ends.
- Smoothing softens a hand that trembles, a worn sensor, or the number of a game that only comes now and then: as a modifier of a route, on an output whatever drives it, or on an axis that is made from a value. It can leave out short spikes, follow fast moves at once, and have another time for the way down. A graph shows what it does to what really came in. In a script it is `new Smoothing { … }`, `SmoothedOutputs`, or `.Smoothed(…)` on an axis made from a value. An older version doesn't open a profile with it.
- Pictures of your devices with zones that light up. A zone can also have a light of the device, and shows its color. What the profile uses and no zone stands for is listed above the picture. A zone can lie at an angle, so that a hat or a wheel lines up with the device. An axis can be an arrow around the grip, from side to side, or forward and back, that shows how far it is moved, and goes behind the device if the picture has a transparent background. The editor can remove a background of one color.
- An extension can bring outputs, such as a function of a device. They are listed with the keys and the mouse, and their settings are shown where they are used. A profile that uses one needs this version.
- What an output shows can follow an axis, such as a light that goes from green to red with a lever. An older version doesn't open such a profile.
- When SharpSticks is replaced by another version, an open editor page saves what was edited and loads itself again.
- When SharpSticks is started again after a while, an open editor page finds it within a few seconds, also in Firefox, where it could take a minute.
- Extensions: packages with your own code, for one profile or for all. Your code opens in Rider, VS Code, Passenger, Zed or another program that you choose on the Settings page.
- A profile with your own code gets a program of its own for each applied version, so it starts faster. For other profiles you can have one made. The Settings page lists these programs with their size, and you choose there how many programs and versions are kept.
- Scripts can be imported as profiles, also ones for an older version. The app builds them with its package `SharpSticks.ScriptExport`, which writes the setup instead of running it. Nothing of this is in the programs that you publish yourself.
- “Import…” also takes files of other programs, if an extension reads them: choose one, drop it on the page, or pick one from its usual folder. The editor finds such extensions on nuget.org too. It asks which of your devices is meant, and remembers it for the next file. The file becomes a new profile or a branch of the open one. What a profile can't do is listed under “7 not imported” at the top, and each goes away with “Done”. What works differently than in the other program is under “Works differently”, and again with the version that the import has saved.
- Extensions can add switches to a profile, below “While it runs” on its Profile tab, for something that runs along with it. What is wrong with it is said there. Some are needed: if they fail, the profile doesn't start. One that is switched off keeps its settings, and a profile from somebody else also runs without the extension.
- A search for every input, output, route, mode, modifier and action (Ctrl+K).
- A mode can say its name when it starts and take over nothing of the others, and a button can go back to the mode before. A profile can start in any mode or in the one used last, and a button or a state can pause it. Both buttons can count in other ways too, such as one that pauses with one press and goes on with the next.
- “Print” makes a sheet of a profile: the pictures of the devices with what their controls do, and a list for each mode.
- “Show virtual sticks” in the Devices tab offers the sticks that other programs made, as inputs. A profile that sends to a vJoy device gets none of vJoy, because nobody can tell there which one is its own.

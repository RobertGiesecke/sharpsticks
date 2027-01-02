# SharpSticks

An experiment in building low-latency [vJoy](https://github.com/njz3/vJoy) configurations purely from C# code, with heavy assistance from a Roslyn source generator that materialises a strongly-typed `Devices` / `Typed` surface so scripts can refer to axes and buttons by name (`RightStick.Axes.X`, `VJoy1.Buttons.Fire`).

See [`examples/`](examples/) for working scripts, and the [release notes](docs/release-notes.md) for what is new.

## Prerequisites

### Windows
Any version of vJoy, and the .NET 11 SDK (the project targets .NET 11):

```
winget install -e --id ShaulEizikovich.vJoyDeviceDriver
winget install -e --id Microsoft.DotNet.SDK.11
```

If you don't already have a modern C# editor, install VS Code:

```
winget install -e --id Microsoft.VisualStudioCode
```

or download it from <https://code.visualstudio.com/>.

### Linux

An editor like VS Code or Zed and the .NET 11 SDK. The project targets .NET 11.

Few distributions have version 11 in their packages. [Microsoft's page](https://learn.microsoft.com/dotnet/core/install/linux) says how to install it on yours.

#### Allow virtual sticks

Most distributions let only root make virtual devices. If a profile or a script says that SharpSticks can't make virtual sticks yet, set it up once, with either of these:

```
"/path/to/sharpsticks" setup
dotnet run your-game.cs -- setup uinput
```

It shows the commands that it runs as root, and asks before. They add one rule, `/etc/udev/rules.d/70-sharpsticks-uinput.rules`, which allows it for whoever is logged in at the PC. You don't have to log in again. `--check` only looks, `--yes` doesn't ask, and `--remove` takes the rule away again.

## Writing a script

Create a new `.cs` file (e.g. `your-game.cs`) and open it in VS Code. Put this as the first line — it pulls down the package and everything needed for the editor to give you full IntelliSense over the typed device surface:

```csharp
#:package SharpSticks.Console@0.1.0-preview.3
```

when you have problems in vscode with some types not known, then use this package
```csharp
#:package SharpSticks.Editor@0.1.0-preview.3
```


Run it with `dotnet run your-game.cs`.

Create a small standalone exe (no dependency on dotnet) with `dotnet publish your-game.cs`.

### Route layers

Unlayered routes belong to `Layer.Main`. Declare additional layers in `Layers`, then assign routes using `.In(layer)` or `.In("name")`. Layer references accept either a layer instance or its name, including mixed cycle lists. Layers inherit unmatched routes from their base (the main layer by default); a layer can also name another base with `new Layer("alternate", precision)` or `new Layer("alternate", "precision")`.

```csharp
var precision = new Layer("precision") { HideSameTarget = true };
var alternate = new Layer("alternate", precision);

BuildAndRunAsConsole(new()
{
    Name = "Layered profile",
    Layers = [precision, alternate],
    Routes =
    [
        RightStick.Buttons.Trigger.RouteTo(VJoyDevice1.Buttons.FireWeapon1),
        RightStick.Buttons.Trigger.RouteTo(VJoyDevice1.Buttons.FireWeapon2).In(precision),
        RightStick.Buttons.SecondStageTrigger.RouteTo(VJoyDevice1.Buttons.FireWeapon2).In("alternate"),
        RightStick.Buttons.CounterMeasureHatEast.CycleLayers([Layer.Main, "precision", alternate]),
        // A direction of a hat switch is a button. Up is also pressed on the two diagonals beside it, UpRight only there.
        RightStick.Hats.Hat1.Up.RouteTo(VJoyDevice1.Buttons.Btn9),
        // So is one of a virtual stick. Up and Right together push the hat to UpRight, and opposite ones cancel each other.
        RightStick.Buttons.Btn5.RouteTo(VJoyDevice1.Hats.Hat1.Up),
        LeftVpcStickWarBRD.Buttons.Btn1.UseLayer(precision),
    ],
});
```

The hats of a virtual stick are declared like its buttons: `[OutputDevice(1, "VJoyDevice1", Hats = 1)]`, at most four. A vJoy device needs them too: in “Configure vJoy”, set “POV Hat Switch” to “Continuous”.

`RightStick.RouteAllTo(VJoyDevice1)` routes everything that a stick has at once: each axis, button and hat to the one with the same number, or to the next free one if that is taken. What has a route in the same layer already is left out.

`CycleLayers` advances once per press; `UseLayer` takes precedence while held (use `inverted: true` to activate while released). The last active hold wins if multiple holds are asserted. `HideSameSource` defaults to true; set it to false to retain inherited routes driven by the same input. `HideSameTarget` defaults to false; enable it to shadow inherited routes writing to the same output. A newer axis route always replaces an inherited axis route writing to the same output axis. Inactive stateful routes keep their state but do not integrate time while overridden; inherited routes that remain active continue normally. All route contexts and layer selections are prepared when the runtime is built, not when switching layers.

Layers can also run macro actions when their effective ancestry is entered or exited:

```csharp
precision.OnActivated = [Macros.Press(VJoyDevice1.Buttons.FireWeapon1)];
precision.OnDeactivated = [Macros.Release(VJoyDevice1.Buttons.FireWeapon1)];
```

`OnActivated` and `OnDeactivated` accept the same actions as button macros, including waits; an action sequence already in progress continues after its layer is deactivated. Shared base-layer hooks run once while moving between descendant layers. The default layer can be configured through `Layer.Main`.

Button macros can also change the persistent layer selection:

```csharp
Routes =
[
    new ButtonMacroRoute
    {
        Binding = LeftVpcStickWarBRD.Buttons.Btn2,
        OnPress = [Macros.ActivateLayer("precision")],
        OnRelease = [Macros.DeactivateLayer(precision)],
    },
    new ButtonMacroRoute
    {
        Binding = LeftVpcStickWarBRD.Buttons.Btn3,
        OnPress = [Macros.CycleLayers([Layer.Main, precision, "alternate"])],
    },
],
```

`ActivateLayer` selects that layer persistently; `DeactivateLayer` returns to `Layer.Main` only when its layer is currently selected. `CycleLayers` advances from the current persistent selection, wrapping to its first entry when needed. These actions can be combined with waits and layer lifecycle hooks; temporary `UseLayer` holds continue to take precedence and restore the persistent selection when released.

`stick.BindButton(4).BackToPreviousLayer()` goes back to the layer that was selected before, so pressing it again and again swaps between two. A layer with `TakesOverNothing = true` has only its own routes. The setup itself starts in `StartLayer`, or with `LastLayer = new LastLayerFile("flight.layer")` in the one it was in when it ended, and `PauseWhilePressed = stick.BindButton(8)` pauses it for as long as the button is held.

### Tap, hold and press twice

A button can count in other ways than while it is held. That works with everything that is a button, also a direction of a hat, a key, a zone or a state.

```csharp
RightStick.Buttons.Trigger.Tapped().RouteTo(VJoyDevice1.Buttons.FireWeapon1),       // let go again within 300 ms
RightStick.Buttons.Trigger.HeldFor().RouteTo(VJoyDevice1.Buttons.FireWeapon2),      // from 300 ms on, until it is let go
LeftVpcStickWarBRD.Buttons.Btn1.PressedTwice(250).UseLayer(precision),              // while the second press is held
LeftVpcStickWarBRD.Buttons.Btn1.PressedOnce(250).RouteTo(VJoyDevice1.Buttons.Btn9), // no second press followed, so it comes later
LeftVpcStickWarBRD.Buttons.Btn2.ToggledOrHeld().RouteTo(VJoyDevice1.Buttons.Btn10), // a tap switches it, and it is on while held
```

For a button with Shift, `PressedWhile` asks for the other one only at the press. Letting go of Shift first doesn't let go of the output, and pressing it later doesn't press anything:

```csharp
RightStick.Buttons.Trigger.PressedWhile(shift).RouteTo(VJoyDevice1.Buttons.FireWeapon2),
RightStick.Buttons.Trigger.PressedWhile(!shift).RouteTo(VJoyDevice1.Buttons.FireWeapon1),
```

`Toggled()` switches with each press. A tap is only known when it is over, so `Tapped` and `PressedOnce` press for 50 ms. None of them changes what other routes of the same button do. Times that several have in common can be in one `new TapTimes { LongestMs = 200, HeldMs = 200 }`, given as `times:`.

### Settings that are set once

`TapTimes`, `ZoneSettings` and `MacroTimes` can also count for everything, or for a layer. What a route says itself counts first, then the layer and those it is based on, then `Defaults`:

```csharp
Defaults = [new TapTimes { LongestMs = 250 }, new ZoneSettings { Margin = 0.015 }],  // in the options, next to Routes; a margin is a part of the whole travel
```

`combat.Defaults<TapTimes>(times => times with { LongestMs = 180 })` changes only that one value while the layer is active. With `DefaultsOfThisPc = SharedSettings.ReadThisPc()`, what you have set for all profiles in the tray app counts below all of it. A press that has begun keeps its times when the layer changes.

### States made of others

A state can be made of buttons, other states, layers, and axes that are compared with a number or with another axis. It can stand wherever a button can.

```csharp
var landing = new Layer("landing");
var gearDown = LeftVpcStickWarBRD.Buttons.Btn4.Toggled().Named("Gear down");
var brakePulled = LeftVpcStickWarBRD.Axes.BrakeLever > 0.5;
var approach = (gearDown & (brakePulled | landing.IsActive)).Named("Approach");

BuildAndRunAsConsole(new()
{
    Name = "Combined states",
    Layers = [landing],
    Routes =
    [
        LeftVpcStickWarBRD.Buttons.Btn1.UseLayer(landing),
        approach.RouteTo(VJoyDevice1.Buttons.Btn10),
        (!gearDown & brakePulled).RouteTo(VJoyDevice1.Buttons.Btn11),
    ],
});
```

`State.AllOf(a, b, c)`, `State.AnyOf(...)`, `State.NoneOf(...)` and `State.NotAllOf(...)` say the same for any number of them. A comparison changes back 0.02 behind the number, or halfway to the end of the axis if that is nearer, so that it doesn't flicker. `BrakeLever.InRange(0.2, 0.6, includeLower: false)` is pressed between two numbers or other axes, and changes back like that at both ends, but at most a quarter of its own width away. Something without data, such as a stick that isn't connected, is neither true nor false, so `!x` isn't true then either. A state that leads back to itself is refused when the runtime is built.

### One axis from two, and two from one

`MergeWith` makes one output of two axes, such as a rudder of two pedals. `SplitIntoHalves` is the opposite: each half of an axis moves an output of its own.

```csharp
Pedals.Axes.LeftToe.MergeWith(Pedals.Axes.RightToe, new()
{
    OutputBinding = VJoyDevice1.Axes.Rudder,
    // Both rest at their lower end, so they meet in the middle.
    First = new() { Scale = -0.5 },
    Second = new() { Scale = 0.5 },
    // One curve for the rudder that both make. Each input can have one of its own too.
    Modifier = new AxisCurve { Exponent = 1.5 },
}),
Pedals.Axes.Seesaw.SplitIntoHalves(new()
{
    Lower = new() { OutputBinding = VJoyDevice1.Axes.LeftBrake },
    Upper = new() { OutputBinding = VJoyDevice1.Axes.RightBrake },
    Gap = 0.05,
}),
```

## Tray app and JSON profiles

`src/App` is a small tray app that runs profiles written as JSON, one at a time. It lists the files in `~/sharpsticks/profiles`; click the icon to switch, stop, or let the app start at login. [examples/profiles](examples/profiles) has a profile that needs no joystick.

[Releases](https://github.com/SharpSticks/sharpsticks/releases) have it for Windows and Linux, on x64 and ARM. The files with `noeditor` in their name have the same app without the editor: no page and no web server. They ask in the menu, or with `sharpsticks allow`, before extensions may run. On Windows for ARM, virtual sticks aren't possible, because there is no vJoy for it.

To build it yourself, do that on the system it should run on. Windows needs the C++ build tools for native AOT:

```
dotnet publish src/App -c Release -f net11.0 -o artifacts/app
```

The editor needs the workload `wasm-tools` for that. With `-p:WithoutEditor=true`, it is left out.

It also works from a terminal. On Windows, put `start /wait` in front to wait for the profile to end.

```
sharpsticks check profile.json
sharpsticks run profile.json
sharpsticks setup                Linux: allow virtual sticks on this PC
sharpsticks --no-editor          the tray app without the editor
sharpsticks allow profile.json   allow its extensions to run on this PC
sharpsticks remove-link          remove the link sharpsticks: from Windows, before you delete SharpSticks
```

With `--no-editor`, nothing listens on a port. Profiles still start, pause and stop with their programs, and from the menu.

On Linux the icon appears in KDE, Cinnamon and most other desktops; GNOME needs an extension for it. The same menu is shown in the terminal. Without a terminal, such as after a double-click, the editor opens too. There you can also end the app with "Quit SharpSticks", the last entry of the menu with the profiles.

### Import a script as a profile

The editor makes a profile from a script that calls `BuildAndRunAsConsole`. In its list of profiles, choose **Import…** and type the whole path of the `.cs` file. This needs the .NET SDK 10 or newer.

The app builds the script with the package `SharpSticks.ScriptExport` in place of `SharpSticks.Editor` and `SharpSticks.Console`, in the version of the app. That package has the same classes, but its `BuildAndRunAsConsole` only writes the setup and quits. No output device is opened, and the script and the files of its own builds stay as they are. The code before `BuildAndRunAsConsole` runs as usual.

A script that you run or publish can't export its setup. With `export` as its first argument, it says so and doesn't start.

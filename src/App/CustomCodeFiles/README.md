# {{id}}: your own code for SharpSticks

SharpSticks reads your sticks and other controls and passes them on to virtual devices that games see. A profile says how. In this solution you write C# classes that profiles can use on that way. The app makes the NuGet package `{{id}}` of it, and profiles use that.

This file has all you need to write such a class and a test for it, whether you are a person or a coding agent. The source of SharpSticks is at <https://github.com/SharpSticks/sharpsticks>.

Created with SharpSticks {{version}}.

## What you can write

| Kind | What it does | Chapter |
| --- | --- | --- |
| Axis modifier | Changes the value of an axis, as a curve does | [Axis modifiers](#axis-modifiers) |
| Macro step | Does something when a macro reaches it, as "press a button" or "wait" do | [Macro steps](#macro-steps) |
| Computed source | An axis or a button worked out from other inputs, such as an axis from two buttons, or from what a game or another program reports | [Computed sources](#computed-sources) |
| Output | Something that can be pressed and let go, such as a function of a device or a text in a file | [Outputs](#outputs) |
| Output with values | Something that shows one of several values, such as a light with a color | [Outputs with values](#outputs-with-values) |
| Importer | Reads a file of another program and makes a profile of it | [Importers](#importers) |
| Companion | Does something for as long as a profile runs, such as telling another program | [Companions](#companions) |

There are no other kinds, see [What you can't write](#what-you-cant-write).

## What works today

| | State |
| --- | --- |
| Writing modifiers, macro steps, computed sources and outputs, building them, testing them with fake devices | Works |
| `[DeriveConfig]` and the attributes for settings | Work: the build checks them and generates the code that profiles need |
| The app builds your classes, packs them and offers them in the editor, with a form for their settings | Works |
| The app runs profiles that use them | Works, also with `sharpsticks run` on the command line |
| Each applied version of a profile with your code gets its own program | Works. With the C++ build tools it is compiled ahead of time |
| Searching nuget.org for extensions, and updating them from there | Works. The app asks nuget.org when you search or look for an update, and at most once a day by itself for newer versions of extensions that came from there. You can turn that off in the settings. It never updates by itself |

## Quick start

You need the .NET SDK 11. In this folder:

```
dotnet build
dotnet test
```

The easiest way to a new class is "New custom …" in the lists of the editor, where you choose a curve, a step or an input. It asks for a name and adds a class that works, with a test for it, for you to change. You can also do it by hand. To add a modifier:

1. Copy `Extensions/MouseAssist.cs` to a new file in `Extensions` and rename the class. For a modifier without state, start with `Steps` below.
2. Give it a new name in `[DeriveConfig]`, and change the settings, `FillDevices`, `CreateModifierRuntimeContext` and `Apply`.
3. Copy `Tests/MouseAssistTests.cs` in the same way and say what you expect.
4. Run `dotnet test`.

To add a macro step, do the same with `Extensions/Chord.cs` and `Tests/ChordTests.cs`. There you change the settings, `FillOutputs`, `CreateRuntimeAction` and `Step`.

For a computed source, start with `Extensions/ButtonAxis.cs` if it is an axis, or `Extensions/BothPressed.cs` if it is a button. Their tests are `Tests/ButtonAxisTests.cs` and `Tests/BothPressedTests.cs`. You change the settings, `FillDevices`, `CreateRuntimeSource`, and `GetValue` or `IsPressed`. If its data comes from a game or another program, start with `Extensions/WordInFile.cs`, see [Data from outside](#data-from-outside).

New `.cs` files belong to their project without being listed anywhere.

## The files

| File | What it is | Who changes it |
| --- | --- | --- |
| `{{id}}.slnx` | The solution. Open it in your IDE | You |
| `Extensions/Extensions.csproj` | The project with your classes. Only this one goes into the package. The id and the version of the package are in it | You |
| `Extensions/MouseAssist.cs` | An example of an axis modifier. You can delete it, together with its test | You |
| `Extensions/Chord.cs` | An example of a macro step. You can delete it, together with its test | You |
| `Extensions/ButtonAxis.cs`, `Extensions/BothPressed.cs` | Examples of computed sources, an axis and a button. You can delete them, together with their tests | You |
| `Extensions/WordInFile.cs` | An example of a computed source whose data comes from outside. You can delete it, together with its test | You |
| `Extensions/Exports.cs` | Makes the build generate the list of your classes, see [The list of your classes](#the-list-of-your-classes). Keep it | You |
| `Tests/Tests.csproj` | The tests. They never get into a profile, and an error in them doesn't stop one | You |
| `Tests/MouseAssistTests.cs`, `Tests/ChordTests.cs`, `Tests/ButtonAxisTests.cs`, `Tests/BothPressedTests.cs`, `Tests/WordInFileTests.cs` | The tests of the examples | You |
| `Directory.Build.props` | Settings of both projects, such as the .NET version and the C# version | You |
| `Directory.Packages.props` | The versions of all packages, except those of SharpSticks | You |
| `SharpSticks.Packages.props` | The versions of the SharpSticks packages | **SharpSticks.** Your changes here get lost |
| `NuGet.Config` | Where packages come from: the folder `packages` in your `sharpsticks` folder, and nuget.org | You |
| `README.md` | This file | You |

The assemblies are `{{id}}` and `{{id}}.Tests`, and the namespaces are `{{namespace}}` and `{{namespace}}.Tests`. Keep these names. They keep this code apart from that of your other solutions.

`Extensions` must build without `Tests`, so never refer to `Tests` from it.

## Axis modifiers

An axis modifier gets the value of an axis in every frame and returns another one. The curves in the editor are axis modifiers.

In the editor, yours are in the list where you choose the curve of an axis route. The settings appear below it, with a preview of the curve. For the preview, your modifier runs with simulated devices: each point is a fresh start with every other control at rest. So what it remembers, and what changes with time, doesn't show there.

### Where it sits

A route takes an axis of a stick to an axis of a virtual device. For each frame, the value goes through these steps:

1. **Input:** the axis is read and brought to the range from -1 to 1, or from 0 to 1 if the route reads it that way. Its deadzone and inversion are applied here.
2. **Scale and offset** of the route: `value * scale + offset`.
3. **Modifier:** yours gets that number and returns a new one.
4. **Output:** the result is sent to the virtual device. Return a value from -1 to 1. The device can't go beyond.

A route has one modifier. To combine several, give a modifier a setting of type `IAxisModifier`, as `MouseAssist` does with `StickCurve`.

### Its two parts

A modifier is two objects:

- **The settings**: a public `record` that implements `IAxisModifier`. It is what a profile stores. It never changes.
- **The runtime object**: implements `IRuntimeAxisModifier`. It is created from the settings when a profile starts, once for each route that uses them, and does the work.

This is the smallest useful one. It has no state:

```csharp
{{file:Steps.cs}}
```

### The settings record

`IAxisModifier` has two methods:

| Member | When it is called | What it has to do |
| --- | --- | --- |
| `void FillDevices(ICollection<int> deviceIds)` | Before the start | Call `FillDevices` of every setting that is an axis, a button or a modifier. A device that isn't named here isn't opened. Leave it empty if there are none |
| `IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)` | Once per route, at the start | Register the inputs you want to read, and create the runtime object. The constraint `where TInputDevice : JoystickDevice` is part of the signature |

Settings are `init` properties. The value after `=` is the default, and a `required` one has to be set. The record needs a constructor without parameters, and can't be abstract, generic, private or nested in something private. `public` is best, because the tests need to see it.

What `context` offers there:

| Member | What for |
| --- | --- |
| `context.RegisterAxisSource(source)` | Lets you read another axis. Gives an `AxisSourceSlot` |
| `context.RegisterButtonSource(source)` | Lets you read a button or key. Gives a `ButtonSourceSlot` |
| `context.TimeSource` | The clock, an `ITimeSource` |
| `modifier.CreateModifierRuntimeContext(context)` | The runtime object of a modifier that is one of your settings |

Register only in `CreateModifierRuntimeContext`. During a frame it is too late.

### The method for each frame

```
double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
```

- `input` is the value after scale and offset.
- `frame` has all inputs of this frame. You read them with the slots you registered:

| Member | Result |
| --- | --- |
| `frame.GetAxisValue(slot)` | The value of the axis. 0 if its device can't be read |
| `frame.IsButtonPressed(slot)` | Whether the button is held. `false` if its device can't be read |
| `frame.IsAxisAvailable(slot)`, `frame.IsButtonAvailable(slot)` | Whether the device could be read |

- `applyMode` is `ApplyMode.Update` for the real frame. With `ApplyMode.Peek`, another modifier only asks what you would return, so nothing may change. If you call the `Apply` of another modifier, always pass on `frame` and `applyMode`.

Rules for `Apply`:

- **Be quick.** It runs up to thousands of times a second for each route. No files, no network, no waiting, no locks.
- **Create no objects.** The garbage collector would cause small delays. That means no `new` of a class, no LINQ, no string building, no lambdas that capture variables. Structs and numbers are fine.
- **Don't throw.** An exception ends the running profile. Check settings when the runtime object is created.
- **Never return `NaN`.** Take care when you divide.

### State between frames

A modifier whose result depends only on this frame has no state. Implement `IRuntimeAxisModifier` directly, as `Steps` does.

If it has to remember something, derive the runtime object from `StatefulRuntimeInputModifier<TValue, TState>`, with `double` as `TValue` and a number or a `struct` as `TState`. Then override this method instead:

```
protected override double Apply(double input, InputFrame frame, ref TState state, ApplyMode applyMode)
```

Read and write `state` freely. For `ApplyMode.Peek` the base class passes a copy, so you can't break anything. Don't keep state in fields of your own, and never in the settings record: several routes can share it.

The runtime object must then be a `record`, because the base class is one. It starts with `default(TState)`. If that isn't right, pass the first state to the constructor of the base class.

### Time and frame rate

Frames don't come evenly. There is one whenever a device reports something, and none while everything rests.

- Never count frames to measure time. Take `context.TimeSource`, remember `GetTimestamp()`, and divide the difference by `Frequency` to get seconds.
- If your value keeps changing while the stick rests, also implement `IContinuousRuntimeModifier` on the runtime object. It has no members. Frames then come at least every 4 ms.
- That interface counts only on the modifier that the route itself uses. If you wrap a modifier that needs it, implement it on yours too.
- While a route belongs to a mode that isn't active, its modifier isn't called, and its state stays. The same goes for all modifiers while the profile is paused. Implement `ISuspendableRuntimeModifier` to learn how long that took. Without it, the next difference you measure includes that time.

This one uses all of it:

```csharp
{{file:Smooth.cs}}
```

### The full example

This is `Extensions/MouseAssist.cs`. It reads a second input, uses another modifier, has a reset button and keeps state:

```csharp
{{file:MouseAssist.cs}}
```

## Macro steps

A macro is a list of steps that runs when a button is pressed or released, or when a mode starts or ends. Your step can be anywhere in that list. The steps run one after the other.

In the editor, yours are in the list where you choose what a step does, under "Custom actions". The settings appear when you select the step.

### Its two parts

Like a modifier, a step is two objects:

- **The settings**: a public `record` that implements `IMacroAction`. It is what a profile stores. It never changes.
- **The runtime object**: implements `IRuntimeMacroAction`. It is created when the profile starts, once for each place in a macro that uses the step, and does the work.

This is `Extensions/Chord.cs`:

```csharp
{{file:Chord.cs}}
```

### The settings record

What [the settings record](#the-settings-record) of a modifier needs, this one needs too. `IMacroAction` has these methods:

| Member | When it is called | What it has to do |
| --- | --- | --- |
| `void FillOutputs(ICollection<OutputButtonBinding> outputs)` | Before the start | Add every output button that the step can press or release. If you have a step as a setting, call its `FillOutputs` too. Leave it empty if there are none |
| `void FillTargets(ICollection<ButtonTarget> targets)` | Before the start | Only needed for a setting of the type `ButtonTarget`, which can also be a key or an [output](#outputs) of an extension: add it here. Otherwise leave the method out |
| `void FillAxes(ICollection<OutputAxisBinding> axes)` | Before the start | Only needed for a step that moves output axes: add each of them. Otherwise leave the method out |
| `IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext)` | Once per place, at the start | Look up what the step needs, and create the runtime object. Throw an exception if something is missing |

What `runtimeContext` offers there:

| Member | What for |
| --- | --- |
| `runtimeContext.TryGetOutputStateIndex(button)` | The index of an output button, which pressing it needs. `null` if `FillOutputs` didn't name it |
| `runtimeContext.TryGetTargetStateIndex(target)` | The same for what `FillTargets` named |
| `runtimeContext.TryGetAxisMover(axis)` | What moves an output axis that `FillAxes` named |
| `runtimeContext.InputSynthesizer` | Presses keys and mouse buttons, moves the mouse and scrolls. It can be `null`, for example in a test that doesn't set it |
| `runtimeContext.ResolveLayer(mode)` | The number of a mode, for `ActivateLayer` and `DeactivateLayer`, which you can call while the step runs |

### The method that does the work

```
MacroStatus Step(MacroContext ctx)
```

It is called when the macro reaches the step. What it returns says how the macro goes on:

| Result | What happens |
| --- | --- |
| `MacroStatus.Done` | The next step runs, in the same frame |
| `MacroStatus.WaitUntil(time)` | **This step is finished too.** The next one runs at that time. Get the time from `ctx.DeadlineFromNow(duration)` |
| `MacroStatus.RunAgainNextFrame` | This step is called again in the next frame, and the steps after it wait. That is at the latest after 4 ms, also if no input changes |

A step that wants to be called again has to return `MacroStatus.RunAgainNextFrame`, never `MacroStatus.WaitUntil`. Frames don't come evenly, so don't count the calls to measure time: compare `ctx.Now` with a time you got from `ctx.DeadlineFromNow(duration)`. If the step only waits, return `MacroStatus.WaitUntil`.

What `ctx` offers:

| Member | What it does |
| --- | --- |
| `ctx.Press(index)` | Presses an output button. It stays pressed after the macro has ended, until a step of the same route releases it |
| `ctx.Release(index)` | Releases an output button, also if something else holds it |
| `ctx.DeadlineFromNow(duration)` | The time that far from now |
| `ctx.Now`, `ctx.Frequency` | The clock. The difference of two times divided by `Frequency` gives seconds |

This one waits:

```csharp
{{file:RandomWait.cs}}
```

Rules for `Step`:

- **Never wait inside it**, for example with `Thread.Sleep`. All routes would stand still.
- **Be quick, create no objects and don't throw**, for the same reasons as in `Apply` of a modifier.
- **Better keep nothing in fields.** The runtime object is used again each time the macro runs. If a macro is stopped halfway, because its button was pressed again or its mode ended, the step isn't told, and its fields stay as they were.
- **Release keys in the same step, or with a later one.** If a macro is stopped, SharpSticks releases the output buttons that you pressed with `ctx`, but not what you pressed with `InputSynthesizer`.

A step can't read inputs: it has no `InputFrame`. It can't have a modifier as a setting either.

## Computed sources

A computed source is an axis, a button or a number that no device has. It reads other inputs and works out one value from them: an axis from two buttons, the difference of two toe brakes, a button that needs two others held. Routes use it like any other input.

In the editor, they are called computed inputs. Where you choose the input of a route, those of the profile are in the group "Computed", and "New computed input…" makes one from your classes. The tab "Inputs" has the same group. Select one there to change its name and settings, and to see which inputs it reads and what uses it. While live values are shown and a route uses it, its value is there too.

### Its two parts

Like a modifier, a computed source is two objects:

- **The settings**: a public `record`. It is what a profile stores. It never changes.
- **The runtime object**: works out the value in every frame. It is created when the profile starts. Routes that use the same settings share one.

Which interfaces they implement depends on what you want:

| You want | The record implements | The runtime object implements |
| --- | --- | --- |
| An axis that rests in the middle, from -1 to 1 | `IComputedAxisSource` | `IRuntimeAxisSource` |
| An axis like a lever, from 0 to 1 | `IUncenteredComputedAxisSource` | `IRuntimeAxisSource` |
| A button | `IComputedButtonSource` | `IRuntimeButtonSource` |
| A number as it was measured, such as a speed in m/s | `IComputedValueSource` | `IRuntimeValueSource` |

This is `Extensions/ButtonAxis.cs`, an axis that takes some time to move:

```csharp
{{file:ButtonAxis.cs}}
```

And this is `Extensions/BothPressed.cs`, a button without state:

```csharp
{{file:BothPressed.cs}}
```

### The settings record

What [the settings record](#the-settings-record) of a modifier needs, this one needs too. It has two methods:

| Member | When it is called | What it has to do |
| --- | --- | --- |
| `void FillDevices(ICollection<int> deviceIds)` | Before the start | Call `FillDevices` of every setting that is an axis or a button, as in a modifier |
| `CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)` | Once, at the start | Register the inputs you want to read, and create the runtime object. It returns an `IRuntimeAxisSource`, an `IRuntimeButtonSource` or an `IRuntimeValueSource`. The constraint `where TInputDevice : JoystickDevice` is part of the signature |

`context` offers the same as in a modifier. The inputs are settings, so whoever uses the source chooses them. A macro step can't be a setting here.

### The method for each frame

For an axis:

```
double GetValue(InputFrame frame)
```

For a button:

```
bool IsPressed(InputFrame frame)
```

For a number, the same as for an axis:

```
double GetValue(InputFrame frame)
```

- It is called once per frame, before all modifiers and routes, however many routes use the source. There is no `ApplyMode`, so you can keep state in ordinary fields.
- You read the inputs from `frame`, with the slots you registered, as in a modifier.
- **If the value changes while the inputs stand still**, as with the time in `ButtonAxis`, add `IContinuousRuntimeModifier` to the runtime object, and take the time from `context.TimeSource`. Without it, the next frame only comes with the next input.
- While the profile is paused, your method isn't called. If you measure time, add `ISuspendableRuntimeModifier` as `ButtonAxis` does, to learn how long the pause took. Without it, the next difference you measure includes that time.
- While one of the inputs can't be read, the source can't be read either: the axis is 0 and the button is released. Your method isn't called then.
- Values of an axis beyond its range are cut off. `NaN` counts as an axis or a number that can't be read.
- Be quick, create no objects and don't throw, for the same reasons as in `Apply` of a modifier.

### What can use it

Routes of axes, buttons and macros can, and so can the controls of modes, the states of a profile, the settings of your modifiers and other computed sources. One that reads another gets its value of the same frame. If they lead back to each other, the profile has the problem `computed.cycle`.

Fine axis routes, absolute-to-relative routes, the levers of a blend and modifiers of the kind `axisValue` can too. Those need a position, so a profile can't use an axis of the mouse there.

Inversion and deadzone belong to the route and not to the source. In code, a route gets its own with `new ComputedAxisBinding { Source = …, Invert = true, Deadzone = 0.1 }`.

### Numbers

A speed, a height or the percent of a battery is no axis: it has no end where it stops. Use `IComputedValueSource` for those, and give the number in its own unit. Expressions compare it, in the editor as "[Height] < 50" and in a script as `height < 50`. A route or a lever takes an axis that is made from it: "Make an axis" in the editor, or `height.AsAxis(0, 200)` in a script, where 0 is one end and 200 the other. Without data, that axis rests at 0. Three properties of the record say what the number is like, and you can leave out each of them:

- `Unit`: what it is in, such as `m/s`. For a share, use `%` and give numbers from 0 to 100.
- `IsWhole`: it is always a whole number. Only such a number can be compared with `=` and `<>`. Others also change back a little later than at the number itself, 1 % of it, so that nothing flickers.
- `UsualRange`: where it usually is, such as `new(0, 200)`. It limits nothing. The editor begins with it when somebody compares the number.

All three may depend on the settings. The editor also asks for them without a running profile, so answer from the settings alone. While you don't know the number, return `NaN`. An expression with it then doesn't hold, and its opposite doesn't either.

### Data from outside

A computed source can also bring in something that no input has: what a game reports, a file, a message from the network. In the editor, a button of that kind is a state like all others. "Add from extension" in the tab "States" makes one.

Its settings are as above, but `FillDevices` has nothing to do. The runtime object also implements `IOutsideRuntimeSource`, which has three members:

| Member | What it is |
| --- | --- |
| `bool IsAvailable` | Whether there is data now. Asked in every frame, before `GetValue` or `IsPressed`, which aren't called without data |
| `string? Problem` | Why there is none, as a sentence for the user, such as "The game isn't running." The editor shows it with the source. `null` if nothing is wrong. You can leave it out |
| `void Dispose()` | Called once, when the profile ends or goes on with changed settings. A pause doesn't end it |

This is `Extensions/WordInFile.cs`, a button that follows a text file:

```csharp
{{file:WordInFile.cs}}
```

- **Never wait in a frame.** Read on a thread of your own, keep the last value in a field, and let `IsAvailable`, `GetValue` and `IsPressed` only return what is there. `Problem` is asked for from another thread, about once a second.
- **Call `Set` of `context.OutsideSignal` after each change.** Without it, the change is only seen with the next movement of an input. You can call it from any thread and as often as you like, also after the end.
- **If `context.OutsideSignal` is `null`, open nothing.** The editor is only trying out your class then, and it counts as without data. While the editor watches a profile that doesn't run, the signal is there, so that you see the real values.
- **Without data, everything is let go**, as when a stick is unplugged: the button is released, the axis is at rest, and a macro runs the steps for the release. States made from it are off, also inverted ones. When the data is back, it counts at once.
- **The new one opens before the old one closes.** When a changed profile is applied, both are there for a moment. If only one connection is possible, open it through `SharedConnections`, as described under [Outputs](#rules). Sources with equal settings already share one runtime object.

If a source is only meant to choose something, add `[ChoosesOnly]` to its record. It can then switch modes and curves, but the profile check refuses it as the input of a route or a macro, also through a state, and for modes with steps for entering or leaving. A script that does it anyway stops with the same message when it starts. That keeps a game from pressing buttons in itself, which some games don't allow. Say why in a whole sentence, as in `[ChoosesOnly("The game doesn't allow its data to press anything.")]`. The editor shows it wherever such an input can't be chosen.

### A connection that several share

If several inputs and outputs talk to the same game, server or device, put the address and the password into a class of its own. The user sets it up once for the PC, in the tab "Profile" below your extension, and all of them share one client.

- **The settings** are a record that derives from `Connection<TClient>`, with `[DeriveConfig]`. Give each one a default if you can, so that nobody has to open it.
- **The client** is any class that is `IDisposable`. `CreateRuntimeClient` makes it, and must not wait for the other side. The library disposes it after the last one that uses it.
- **Your inputs and outputs** have a property of the type of the record, and get the client from `context.Open(…)`. It is `null` while the editor only tries out your class, so open nothing then.

This is `Extensions/WordFromServer.cs`, with a connection and a button that uses it:

```csharp
{{file:WordFromServer.cs}}
```

| Part | What it does |
| --- | --- |
| `[Secret]` | On a `string` that nobody else may read, such as a password. It is kept on this PC only, never gets into a profile, a version or an exported script, and the editor shows it only when asked to. It is only possible in a connection |
| `IReportsProblem` | On the client: the editor shows its `Problem` with the connection, or "Connected" if that is `null` |
| `IsFault` | Of `IReportsProblem`. Return `false` while nobody has to do anything, as for a game that isn't running. The editor then doesn't show it in red. You can leave it out |

A profile only stores which connection it uses, and nothing at all for the default. After a change, the profiles that use it get a new client at once, without letting go of anything. Settings that stay the same keep the client they have.

## Outputs

An output is something that a profile can press and let go, as it does with a button of a virtual device or a key. Routes of buttons, zones of an axis and macros can use it. Think of a function of a device that a program can switch, or of a text that another program shows.

In the editor, yours are in the list where you choose the output of a route, under "New, from extensions", with the buttons, the keys and the mouse. The settings appear below it. In a macro, a step can press it, release it, or do both, and **Settings** in its line shows the settings. Two places with the same settings are the same output.

### Its two parts

- **The settings**: a public `record` that derives from `ButtonTarget`. It is what a profile stores. It never changes.
- **The runtime object**: implements `IButtonStateSink`. It is created when the profile starts, once for all places with the same settings, and does the work.

This one writes into a file:

```csharp
{{file:StatusFile.cs}}
```

### The two methods

| Member | When it is called | What it has to do |
| --- | --- | --- |
| `IButtonStateSink CreateRuntimeSink(IButtonSinkContext context)` of the settings | At the start of the profile, only if it really runs. For live values and previews in the editor it is never called | Create the runtime object. Open what it needs here, or later on your own thread |
| `void SetButtonState(bool pressed)` of the runtime object | Only when the state changes | Pass the state on. `true` is pressed |

If the runtime object has something to close, it also implements `IDisposable`.

### Rules

- **Don't wait in `SetButtonState`.** All routes would stand still. If a device or a file can be slow, let a thread of your own write the newest state, as above. Create no objects there and don't throw.
- **Letting go and closing are two things.** At the end of a profile, and when it is paused, SharpSticks calls `SetButtonState(false)` for everything that is held. `Dispose` comes after that. It changes nothing, but it waits until the last state has arrived.
- **Expect `SetButtonState(false)` without a `true` before it.** If a profile crashed, SharpSticks creates your object once more, lets go of the output and closes it again. It waits 2 seconds at most.
- **While a profile is paused, write nothing**, also not when a device is plugged in again. Another profile may use the device then.
- **With each Apply, the new version is created before the old one is closed.** What both hold with the same settings stays pressed. Everything else is let go first.
- **Open a device once.** Several outputs can belong to the same one, and so can those of the old and the new version. `SharedConnections` does the counting: keep one in a `static readonly` field, call `Open(key)`, use its `Value`, and dispose what you got in your own `Dispose`. The device is closed when the last one is done.

- **If it can't work, say why.** When the runtime object also implements `IReportsProblem`, the editor shows its `Problem` with the output while the profile runs, such as "The stick isn't connected."

### The same thing as an input and an output

A device can have a state that a program can both set and read, such as a shift of a stick. Then write an output that sets it and a computed source that reads it, and let both open the device through the same `SharedConnections`.

A route that sets what it reads would keep itself going. So that SharpSticks can find that, both records implement `INamesOutsideState`, and their `OutsideState` gives the state the same name, with the device in it, such as `$"Shift {Number} of {Stick}"`. Put `[ConfigIgnore]` on that property, because it is no setting. The profile check then refuses such a route, also if the way back leads through other states or a macro. If it leads through a mode, it is only a warning. A macro step that sets such a state itself can implement `INamesOutsideState` too.

For an [output with values](#outputs-with-values), the state can depend on the value. It implements `INamesOutsideState<T>` with its type of values, and `OutsideStateOf(value)` gives the name, or `null` if this value sets nothing. A rule that shows a value while it reads the same state may be what somebody wants, such as a light that blinks as long as it is on. So that is only a warning, and the user can say that it is intended.

A macro step of your own can press such an output too, with a setting of the type `ButtonTarget`. See `FillTargets` in [Macro steps](#macro-steps).

## Outputs with values

A light of a stick isn't just on or off: it has a color. For an output like that, you also define what its values are. SharpSticks itself knows nothing about colors.

In the editor, choose the tab "Outputs", there "Extensions", and then **Add output**. Below its settings, such an output has a list of rules: *when* a button, a state or a mode is on, it *shows* a value. The first rule that holds counts. If none does, the output is released, and the device decides again what it shows. A profile can have only one list of rules for the same output.

- **The value**: a `struct`, best a `readonly record struct`, or an enum, a number or a `bool`. The parts of a struct can be enums, numbers and `bool`, and each has its field in the editor.
- **The settings**: a public `record` that derives from `OutputTarget<T>`, with your value as `T`. Two of them with the same settings are the same output.
- **The runtime object**: implements `IOutputSink<T>`. It is created when the profile starts, and does the work.

This one writes a color into a file:

```csharp
{{file:StatusColor.cs}}
```

### What a value looks like

Give the value a property that can only be read, and put `[Preview(PreviewAs.Color)]` on it. The editor then shows the color wherever it shows the value. The property is a `string` such as `#FF8000`, or a `System.Drawing.Color`. With `[Preview]` alone, it is a `string` that the editor shows instead of the parts. It isn't a setting and is never stored.

To choose by color, the value also needs [a grid](#a-grid-to-choose-from).

The defaults of the parts are what a new rule in the editor starts with. C# only uses the ones of a `struct` if it has a constructor, so write `= 1;` behind the property and add an empty constructor without parameters. The editor can't read defaults from code in the constructor, and the build warns with `STICKS046` then.

### Along an axis

A rule can also follow an axis: one value at its low end, another one at its high end, and everything between them while the axis moves. Put `[FollowsAxis]` on the parts of the value that can go along. That works for numbers, and for enums whose members are in order, such as off, half and full. If the value is a number or an enum itself, put it on the output instead.

Each part goes in its own steps: those of `[InRange]`, the values of `[ChooseFrom]`, or the members of the enum. `Set` only comes when the value is another one. Parts without the attribute are the same at both ends. Without the attribute anywhere, the editor doesn't offer it.

In a script it is `light.ShowAlong(throttle, lowEnd: green, highEnd: red)`, or one of the rules in `Show`.

The axis can also be divided into zones. Each one has its own value, or goes from one to another. Where there is no zone, the next rule counts: `light.ShowAlong(throttle, [new(-1, 0, green), new(0, 0.7, green) { FadeTo = amber }, new(0.7, 1, red)])`. The numbers are positions in the range that the axis is read in. Only a zone that goes over to another value needs `[FollowsAxis]`. An edge between two zones has a small margin, so that the light doesn't flicker there.

### If the device doesn't decide by itself

Some devices keep what they were told last. Then there is nothing that could decide when no rule counts. Give the output a setting with the type of its values, and put `[ShownWithoutRule]` on it. If it has a default, write it with fixed values, so that the editor can read it.

The editor then has it as the last line of the rules, "Otherwise", and not among the settings. Its `Release` has to show that value. This also counts after a crash, when `Release` is called without a `Set` before it.

### A value to test with

**Hold to test** in the editor shows the value of the rule that is open, to find out which number is which light. So that it also works before there is a rule, put `[TestValue]` on a static property of the value's type. Take a value that can't be overlooked, such as white. If the value is an enum or a number, put the property into the output instead. There can be only one. Without it, the button says that it needs a rule.

### The methods of the runtime object

| Member | When it is called | What it has to do |
| --- | --- | --- |
| `void Set(T value)` | Only when the value changes | Show it |
| `void Release()` | When no rule holds anymore, when the profile is paused, and at its end | Let the device decide again |

The [rules for outputs](#rules) hold here too: don't wait in these methods, share the connection to a device, expect `Release` without a `Set` before it, and say with `IReportsProblem` why something doesn't work. If a profile with the same output is applied again, `Set` can come with the value that is shown already. Then don't tell the device a second time.

## Importers

An importer reads a file of another program and makes a profile of it. In the editor it is under **Import…**, by the name in `[DisplayName]`, and a file of its kind can also be dropped on the page. It is no part of a profile.

- It is a public `record` that implements `IProfileImporter`, with `[DeriveConfig]` and at least one `[ImportsFiles]`. It has no settings.
- `[ImportsFiles]` names a kind of file and says how the names of such files end. `Folders` says where they usually are, and the editor lists the ones that are there.
- `ProfileImportResult Import(ProfileImportRequest request)` gets the file and the devices that are connected to this PC. It returns the profile as JSON, or a sentence with `ProfileImportResult.Refused`.

This one reads a list of buttons:

```csharp
{{file:ButtonList.cs}}
```

It runs in a program of its own, which ends after one file. It may take its time, but after two minutes the user is told that it hangs. What it throws is shown as a mistake of the extension, so say with `Refused` what is wrong with a file.

**Lose nothing without a word.** What the other program has and a profile can't have belongs into the profile as "not imported", with the reason. The editor then lists it until the user has dealt with it.

**Say what works differently.** What the profile has, but does in another way than the other program, goes into the `Differences` of its `Origin`, as a sentence like the one above, and with what it is about: a `Route`, a `Layer`, an `Output` or a `Device` by its id, or none for the whole profile. The editor shows these notes after the import, and again with the version that the import has saved. The user has nothing to do for them, so don't use them for something that is missing.

**Ask about the devices.** Return an `AskedDevice` for each device of the profile, and the editor asks "Which device is …?". It doesn't ask if the profile has the `InstanceGuid` of a connected device, and it remembers the answer for the next file, by the `Key` that you give.

If you publish it, add the tag `sharpsticks-import` to `PackageTags`. The editor then finds it under "From another program…".

## Companions

A companion does something for as long as a profile runs: it hides the real sticks from a game, or tells another program which profile it is. Each profile has a switch for it in the tab "Profile", which is off at first, and its settings are below that.

- It is a public `record` that implements `IProfileCompanion`, with `[DeriveConfig]` and `[ProfileSwitch]`, which has the text of the switch. Its properties are its [settings](#settings). They can't be an axis, a button, a modifier, a macro step or a connection.
- `CompanionAnswer Start(CompanionRequest request)` is called before the devices of the profile are opened. It gets the name of the profile and the devices that it reads.
- What it returns with `CompanionAnswer.Ready` is disposed after the devices are closed. If there is nothing to end, leave it out.

This one writes the name of the profile into a file:

```csharp
{{file:NowRunning.cs}}
```

- **If it can't work, say why** with `CompanionAnswer.Failed`. The profile runs all the same, and the editor shows the sentence as a problem. If the profile must not run without it, return `true` from `IsNeeded`. On a PC that doesn't have your extension, the profile runs without it.
- **Answer within ten seconds.** The profile waits that long for its start, and then goes on without it.
- **It may end without a word.** If the profile crashes, nothing is disposed. So do only what undoes itself, or what doesn't matter.
- If something can go wrong later, let what you return implement `IReportsProblem`. The editor shows its `Problem` while the profile runs.
- **In a script** it is in the options: `Companions = [new NowRunning { FilePath = path }]`.

## Settings

These chapters are about the settings of anything you write here.

### Types

| Type | What it is | In the editor |
| --- | --- | --- |
| `double`, `int`, `uint`, `short`, `ushort`, `byte` | A number | Number field |
| `bool` | On or off | Checkbox |
| `string` | Text | Text field |
| An `enum` | One of several values | List |
| `TimeSpan` | A duration | Number field with "ms" in its name |
| `InputDeviceRef` | An input device. `Name` is the one of the product, `Identity` has the ids by which it is found, and `FindPath()` gives the path of this very device while it is connected. If another part of the device takes the messages, `FindParts(ConnectedInputDevices.HidInterface)` gives the paths of all of them, also of a part that isn't HID if you give it the interface class of its driver. `ConnectedInputDevices.Changed` says when to look again. Its `DeviceId` is an `int` | List of devices |
| `OutputDeviceRef` | A virtual device. Its `DeviceId` is a `uint` | List of outputs |
| `Key`, `MouseButton` | A key or mouse button, by name and not whether it is pressed | List |
| `IAxisSource` | Any axis, of a device or the mouse | Input picker |
| `AxisBinding` | An axis of a device | Input picker |
| `MouseAxisBinding` | An axis of the mouse, such as `Mouse.X` | Input picker, with the counts for a full deflection |
| `IButtonSource` | Any button, of a device, the mouse or the keyboard | Input picker |
| `ButtonBinding`, `KeyBinding`, `MouseButtonBinding` | One kind of button | Input picker |
| `ProcessCondition` | Whether a program is running or in front | Input picker |
| `LayerReference` | A mode of the profile | List of modes |
| `ButtonTarget` | Anything that can be pressed: an output button, a key, a mouse button or the wheel | Output picker |
| `OutputButtonBinding`, `KeyTarget`, `MouseButtonTarget`, `ScrollTarget` | One kind of it. In a macro step, use `OutputButtonBinding`, or `Key` for a key | Output picker |
| `IAxisModifier` | Any modifier, such as a curve. Not in a macro step | Curve picker, with the settings of an own curve |
| `AxisCurve`, `BlendedAxisCurve`, `Smoothing`, `WhenButtonPressedAxisModifier`, `AxisBindingWithModifier`, `ModifierChain` | One kind of modifier. Not in a macro step | Curve picker |
| `IMacroAction` | Any macro step | Step picker |
| A record of your own or of SharpSticks that derives from `SharedSettings<T>`, with a `?` | [Settings that are set once](#settings-that-are-set-once) | List of those with a name |
| `ImmutableArray<T>` of one of these | Several of them | List with add and remove |

Add `?` to a type if the setting can be empty. Any other type is a compiler error, unless the property has `[ConfigIgnore]`. `Key` needs `using SharpSticks.InputSynthesis.Keyboard;`, `MouseButton` needs `using SharpSticks.InputSynthesis.Mouse;`, and `ImmutableArray<T>` needs `using System.Collections.Immutable;`. The others need nothing.

`MouseAxisBinding` has two modes. `Mouse.X` is a virtual stick, which keeps its position. `Mouse.X.AsDelta(countsPerUnit)` gives the movement since the last frame, which is what you want if you add it up yourself.

### The name in profiles

`[DeriveConfig("{{prefix}}.mouseAssist")]` on the record makes the build generate the code that describes its settings, and reads them from a profile and writes them. Without it, profiles and the editor can't use the class.

The name is what profiles store, so it must never change, even if you rename the class. Two classes can't have the same one. Use the start of the package's id, a dot, and the class name with a small first letter: `{{prefix}}.mouseAssist`.

### The help text in the editor

The editor shows your doc comments. The `<summary>` of the class appears where you choose it and with its settings, and the `<summary>` of a setting is the tooltip of its field. `<remarks>` follows as a second paragraph. This needs no option in the project, and it also works for classes from a package.

`[Description("…")]` from `System.ComponentModel` replaces the doc comment, if the editor should say something else. `[DisplayName("…")]` gives the class or a setting a readable name.

### Attributes

They say what a number or a text means. The editor can then show the right control, and wrong values are found before the profile starts. A setting has at most one of them, besides `[ConfigName]` and `[AdvancedSetting]`.

| Attribute | On | Valid | In the editor |
| --- | --- | --- | --- |
| `[Ratio]` | `double` | 0 to 1 | Number field |
| `[AxisPosition]` | `double` | -1 to 1, or 0 to 1 with `Unsigned = true` | Number field |
| `[Exponent]` | `double` | Above 0 | Number field |
| `[Factor]` | `double` | Any number. 1 changes nothing | Number field |
| `[MouseCounts]` | `double`, `int` | Above 0 | Number field with "counts" in its name |
| `[PerSecond]` | `double` | 0 or more | Number field with "per second" in its name |
| `[Duration]` | `TimeSpan`, `double` | 0 or more. On a `TimeSpan` it is only needed for limits, which are in milliseconds. A `double` with it is a time in milliseconds, and its name ends with `Ms` | Number field with "ms" in its name |
| `[AxisInput(MouseMode = MouseAxisMode.Delta)]` | An axis | If it is one of the mouse, it has to give movements | Input picker, which sets that for the mouse |
| `[InputDevice]` | `InputDeviceRef`, `int`, `string` | An input device of the profile. With an `int` you get its id and with a `string` its product name, which two devices can share. `Vendor` is the USB id of a maker, such as `[InputDevice(Vendor = 0x3344)]`, if only the devices of that one will do. Name them with `Products` if not all of that maker will, such as `[InputDevice(Vendor = 0x044F, Products = [0x0404])]` | List of devices, or of those that will do |
| `[OutputDevice]` | `uint`, `string` | An output device of the profile. You get its number or the id it has in the profile | List of outputs |
| `[InRange(0, 65535)]` | Every type of number | From the first number to the second one. `Step` is how far one step of the slider goes. Without it, a `double` has 1001 values in a [grid](#a-grid-to-choose-from) | Slider with a number field |
| `[ChooseFrom(nameof(Steps))]` | Every type of number | Only what the static property `Steps` of the same type has: an array, a span or any other list of the same type of number. It is read once, when the extension is loaded | List |
| `[ButtonNumber(nameof(Device))]` | `int` | A button of the device in the property `Device` | Number field |
| `[LayerName]` | `string` | A mode of the profile | List of modes |
| `[ProcessName]` | `string` | A file name without a path, such as `game.exe` | Text field |

The ones for numbers and durations also take `Min`, `Max` and `Step`, for example `[Exponent(Max = 5)]` or `[Duration(Min = 10, Max = 5000)]`. They can only make the range smaller.

`[AdvancedSetting]` is for settings that most people never need to change. The editor shows them only after a click on "Advanced", below the other ones. Profiles store them like all others, so you can add or remove it at any time. A `required` setting is always shown.

Two are about what the editor offers by name, so that people find "Zoom" and not only "Virpil state":

- `[OfferEachValue]` on a setting that is an enum: each of its values is an entry of its own. What is picked has that name and that value. Only one setting of a class can have it.
- `[OfferedEntries]` on a static property of the class that is a list of `OfferedEntry<T>`, with `T` for the class itself: for a longer list, or for entries that set more than one setting. `Name` and `Settings` are needed. `Group` is the heading above the entry, and `Description` stands beside its name. The list is read once, when the extension is loaded, so it can't depend on anything outside. Leave a device empty in it, and the editor asks for it.

Some devices of a maker can do more than others. `[OfferedFor]` on a static method says what there is for one device. It takes a `DeviceDescription` and returns a list of `OfferedEntry<T>`, in addition to the two above. The class needs exactly one required setting with `[InputDevice]`, which you leave empty: the editor fills in the device. With a `Vendor`, it is asked about the devices of that maker, or only about its `Products`, and without one about every device. Return nothing for a device that the class can't do anything with. If it offers nothing else, the editor then doesn't list it with that device.

- `ProductName`, `Vendor` and `Products` of `DeviceDescription` say which device it is. `Products` has the USB product numbers, and more than one if the profile knows the device by several.
- `AxisCount`, `ButtonCount` and `HatCount` are null if nobody knows them.

The description is what the profile has stored, so the method is also asked about devices that aren't connected. Answer only from it, and don't open the device. If the method throws, the editor shows the message with the device.

The Inputs tab also has a list of everything that the two give for computed sources, with what each says now, whether or not the profile uses it. If a class needs a device, give its `[InputDevice]` the `Vendor`: the list then has a heading for each device of that maker in the profile. Without that, and if an entry needs anything else, it is not in the list. Your code is only asked while somebody looks at the list. Four more properties of `OfferedEntry<T>` make that list easier to read:

- `Subject` and `ValueName`: entries with the same `Subject`, such as "Landing gear", are one row, and `ValueName` is what the row says while the entry is on, such as "going down". Without them, an entry is a row of its own that says "yes" or "no".
- `IsCombination`: the entry is on for several of the others, such as "down or going down". The row says the exact one then.
- `Unit`: what a number is in, such as `m/s`. An `IComputedValueSource` says it itself, so you can leave it out there. For an axis, the editor shows a share in percent.

### Settings that are set once

Some settings should be the same everywhere, such as how long a tap may last. They are set once: for all profiles of a PC, for a profile, for a mode, or under a name that a place can choose. A place that needs another value can still have its own.

Put them into a record of their own that derives from `SharedSettings<T>`, with the usual value behind each property. A class that uses them has a property of that type with a `?`:

```csharp
{{file:Blinking.cs}}
```

- `context.Follow(Times)` is called once, while the runtime object is made. `Current` of what you get is always the finished record with all values that count now. Reading it is as quick as reading a field.
- `[InPlaceOf]` is on a setting that counts instead of one of theirs, only at this place. It has the same type with a `?`. Only what you give such a setting can be changed at a single place.
- **What has begun keeps its values.** Read `Current` when a press or a pause begins, and go by that until it is over. Otherwise a change of the mode in the middle would cut it short.
- Numbers, `bool`, `string` and enums can be in such a record, and no axis, no button and no password. Everybody who gets the profile can read it.

For each value on its own, the first of these that says something counts: the setting at the place, the named settings chosen there, the mode and then those it is based on, the profile, the PC, and then the usual value in your record. A field of the editor without a value of its own shows the one that counts, and where that is from.

`TapTimes`, `ZoneSettings` and `MacroTimes` are there already. Use those for taps, zones and macros, so that whoever changes them changes your class too.

In a script, they are given where they should count:

```
Defaults = [new BlinkTimes { PressedMs = 100 }],                            // in the options: for everything
combat.Defaults<BlinkTimes>(times => times with { PauseMs = 150 })          // for a mode
new Blinking { Button = trigger, Times = new() { Name = "Quick", PauseMs = 80 } }
```

### A grid to choose from

Several settings can be chosen with one click, from a grid that shows their combinations. `[ChoiceGrid]` on the type says which settings it is made of, by `nameof`. The value of [`StatusColor`](#outputs-with-values) has one that is 9 tiles wide and 3 tiles high. It works for the value of an output, for a setting that is a `struct`, and for the settings of a class with `[DeriveConfig]`.

- `Across` and `Down` name the settings from left to right and from top to bottom. The last one of each changes with every tile. Each is an enum, a `bool`, or a number with `[InRange]` or `[ChooseFrom]`.
- `Show` names the property with `[Preview]` that a tile shows. Without it, a tile shows the names of what it sets.
- Every setting also has its own field. One that the grid doesn't name keeps its value when a tile is clicked, and the tiles follow it. With three ranges, put two of them into the grid, and the third is a slider beside it.
- A new value starts with the default that is written at each property. Where there is none, it starts with the lowest value of a range, the first one of a set or an enum, or `false`. So give a setting such as the brightness a default, or the grid starts all black.
- The more there is to choose from, the smaller the tiles, down to one pixel. A text needs room, so then there can be at most 8 tiles across and 11 down.

The editor asks your code for the tiles, with thousands of them at once while somebody drags a slider. So the preview should only calculate. If it throws, the tile stays empty, and the editor says so. A `System.Drawing.Color` is quicker than a text.

### What is stored

Two attributes change it:

- `[ConfigName("oldName")]` keeps the stored name after you rename a property. Give exactly the name that profiles have, with `Ms` at the end for a `TimeSpan`.
- `[ConfigIgnore]` keeps a property out of profiles. It can't be a `required` one.

### In a profile

Profiles are JSON files. Where a modifier or a macro step can be, there can be an entry of the kind `custom`, with the name from `[DeriveConfig]`, the id of the package it is in, and the settings. A modifier:

```json
{
  "kind": "custom",
  "type": "{{prefix}}.mouseAssist",
  "package": "{{id}}",
  "values": {
    "mouseDelta": { "kind": "mouseAxis", "axis": "x", "mode": "delta", "countsPerUnit": 1500 },
    "limit": 0.5,
    "stickCurve": { "kind": "curve", "exponent": 1.5 },
    "reset": { "kind": "key", "key": "KeypadDecimal" }
  }
}
```

And a macro step:

```json
{
  "kind": "custom",
  "type": "{{prefix}}.chord",
  "package": "{{id}}",
  "values": {
    "buttons": [
      { "kind": "outputButton", "output": "vjoy", "button": 1 },
      { "kind": "outputButton", "output": "vjoy", "button": 3 }
    ],
    "release": true
  }
}
```

An output is the `target` of a route or of a zone, with the kind `custom` too. In a macro, the kinds are `pressCustom` and `releaseCustom`:

```json
{ "kind": "custom", "type": "{{prefix}}.statusFile", "package": "{{id}}", "values": { "filePath": "C:\\Stream\\weapons.txt", "whenOn": "armed" } }
```

A computed source has its own entry under `computed`, with an id that you choose. Its settings are under `settings` instead of `values`. Routes name the id as their source, here with the axis inverted. These are the two parts of a profile that belong to it:

```json
{
  "computed": {
    "rudder-keys": {
      "name": "Rudder keys",
      "type": "{{prefix}}.buttonAxis",
      "package": "{{id}}",
      "settings": {
        "left": { "kind": "key", "key": "A" },
        "right": { "kind": "key", "key": "D" },
        "rampMs": 300
      }
    }
  },
  "routes": [
    {
      "kind": "axis",
      "id": "rudder",
      "layer": "main",
      "source": { "kind": "computed", "source": "rudder-keys", "invert": true },
      "target": { "output": "vjoy", "axis": "rz" }
    }
  ]
}
```

- The names are those of the properties, with a small first letter. A `TimeSpan` is a number of milliseconds, and its name ends in `Ms`: `Delay` becomes `delayMs`.
- Settings that are left out keep their default. A name that the class doesn't have is an error.
- Devices are stored by the name they have in the profile, never by number.
- If the class isn't there, the app keeps the entry, reports `modifier.custom.unknown`, `action.custom.unknown`, `source.custom.unknown` or `target.custom.unknown`, and doesn't apply the profile.
- `sharpsticks check <file>` lists the problems of a profile without running it. It builds your classes for that if the profile uses them.

## The list of your classes

This is `Extensions/Exports.cs`:

```csharp
{{file:Exports.cs}}
```

With `[assembly: GenerateExtensionExport]`, the build generates the class `{{namespace}}.CustomTypes`. It is how a program that runs profiles gets at your classes:

| Member | What it has |
| --- | --- |
| `CustomTypes.All` | Everything with `[DeriveConfig]`, of this project and of the assemblies it references |
| `CustomTypes.TryGet(key, out var kind)` | One of them, by its name in `[DeriveConfig]`, such as `{{prefix}}.mouseAssist` |
| `CustomTypes.Exports` | The lists of the referenced assemblies that have one |

Only the name in `[DeriveConfig]` counts for finding a class, never the name of the class or its namespace.

If a referenced assembly has classes with `[DeriveConfig]` but no list of its own, their code is generated here. Those classes and their settings must then be public, or the build stops with `STICKS035`. The editor also can't show the default values of their settings.

There is no second type for the stored settings. The class is its own settings object: a profile's entry is read into a new object of your record, and that object is written back.

### Using another solution

Your classes can use those of another extension, whoever wrote it. It is a package like any other, see [Other packages](#other-packages). For one of your own, click **Pack a release** in the editor first, and refer to that version. Don't refer to a version with `-debug.` in it, because the app deletes old ones, and don't refer to the other project itself: its classes wouldn't be in your package.

This project's `CustomTypes.All` then has the classes of both. That also works for references of references.

Two different classes with the same name in `[DeriveConfig]` can't be in one list. The build stops with the error `STICKS025`, also if one of them comes from a reference. Starting each name with the id of its package avoids that.

### From a script

A SharpSticks script in C# can use these classes too, or have classes like them. To import it as a profile, pass the list that the build generates to `BuildAndRunAsConsole`: `CustomTypes = CustomTypes.All`. If the classes are from this solution, it is `{{namespace}}.CustomTypes.All`. Without it, the profile gets placeholders in their place, which don't work.

The app can also make an extension from a single `.cs` file with such classes, if it has no main program: on the **Profile** tab, **Add extension…** and then the path of the file. When the file has changed, **Pack again** makes a new version of it.

## Building and saving

`dotnet build` builds both projects. `dotnet build Extensions` builds only what goes into profiles. You need these only for yourself and for the tests, because the app does its own builds:

- It builds `Extensions` and packs it, after every good build that has changed something. `Tests` isn't part of it. The package goes into the folder `packages/dev` in your `sharpsticks` folder, which belongs to the app. Old ones are deleted there once no profile names them, also none of its branches and kept versions.
- For each profile, it builds a program with the packages in the profile's list and those for all profiles. A profile that uses none of their classes runs without such a build.
- The first build takes some seconds. What the app builds is kept in `%LocalAppData%\SharpSticks\custom-builds`. Nothing is written into this folder here.
- While the editor is open, saving a file builds again, and errors show up at the top. The new code isn't used yet: click **Reload extensions** for that. The editor then has the new classes and settings, and its graphs start over.
- A profile gets the new code with the next **Apply** or start after that. One that runs isn't touched before.
- The graph of a modifier in the editor uses one object of your class for as long as it is shown. So you can see what the modifier remembers: move the input in the graph, and its other inputs below it.
- What your code writes with `Console.WriteLine` while the editor uses it is in **Messages of extensions**, below the list of problems. An exception is in that list, with the line in your code.
- To draw the curve, the editor calls `Apply` with `ApplyMode.Peek`, which must not change anything the modifier remembers. The base class `StatefulRuntimeInputModifier` takes care of that. Pass the mode on to modifiers inside yours.
- Compiler errors appear in the editor, with file and line. They never stop a profile that is running.

With each **Apply**, the app builds a program in the background that has this version of the profile, your code and its packages in it. The profile runs in it from the next start on. It also runs without the app, and a copy of your source is kept with it.

If the C++ build tools are on this PC, that program is compiled ahead of time. Code that creates types or methods at run time doesn't work then, so the build of `Extensions` warns about it. That also applies to the packages you use. If it can't be compiled like that, the app makes a normal .NET program.

## Testing

```
dotnet test
```

The tests need no stick, no virtual device and no game. The package `SharpSticks.Testing` has fakes for all of it, and even for the clock. The test runs the same code that runs a real profile.

This is `Tests/MouseAssistTests.cs`:

```csharp
{{file:MouseAssistTests.cs}}
```

Step by step:

1. `FakeDeviceManager` owns everything that is fake. `AddInputDevice` and `AddOutputDevice` describe a device, `AddAxis` and `AddButtons` say what it has, and `Build` creates it. Using an axis that the output doesn't have is an error.
2. `BuildRuntime` starts a profile with the fakes. `BindAxis` names an axis of a device, and `RouteTo` makes a route from it, with your modifier as the argument `modifier`. It also takes `scale` and `offset`.
3. `SetAxisValue` moves the stick. Nothing happens until `ProcessFrame`: it lets the given time pass and calculates one frame. Then `GetAxisValue` reads what a game would see.
4. `HostInput.Mouse` is the fake mouse. Process a frame before you move it for the first time, because a profile ignores movements from before its start.
5. A frame without any change shows that the offset is kept.
6. The third argument of `Assert.Equal` is how far the numbers may differ. Always give one for a `double`.

A macro step is tested in the same way. This is `Tests/ChordTests.cs`:

```csharp
{{file:ChordTests.cs}}
```

- `BindButton` names a button, of the stick or of the output. `ComplexRoute` makes a route with a macro: `OnPress` has the steps for when the button goes down, and `OnRelease` those for when it comes up. `Name` says what the route is for, and the editor calls it that.
- Press the button, process a frame, and look at the output. A macro starts in the frame that sees the button change.
- For a step that sends keys or mouse input, set `InputSynthesizer = new FakeInputSynthesizer()` next to `Routes`. Nothing is really pressed. `FakeInputSynthesizer.Events` lists what your step has sent.

For a computed source that is an axis, this is `Tests/ButtonAxisTests.cs`:

```csharp
{{file:ButtonAxisTests.cs}}
```

And for one that is a button, `Tests/BothPressedTests.cs`:

```csharp
{{file:BothPressedTests.cs}}
```

- The source takes the place of the stick's axis or button: `RouteTo` makes the route right from it.
- Its inputs are those of the fake stick. Process a first frame before you press a button, so that the time of the ramp starts at a known moment.

A source with data from outside is tested with something the test can write itself. This is `Tests/WordInFileTests.cs`:

```csharp
{{file:WordInFileTests.cs}}
```

With a connection, the test can be the server. This is `Tests/WordFromServerTests.cs`:

```csharp
{{file:WordFromServerTests.cs}}
```

What the fakes offer:

| Member | What it does |
| --- | --- |
| `FakeDeviceManager.AddInputDevice(name)`, `FakeDeviceManager.AddOutputDevice()` | Start a new device |
| `FakeDeviceManager.InputDevices` | All input devices, for `ConnectedDevices` |
| `FakeDeviceManager.BuildRuntime(options)` | Starts a profile with the fakes |
| `FakeDeviceManager.BuildProfile(profile, customTypes)` | Starts a whole profile with the fakes, see [below](#a-whole-profile) |
| `FakeDeviceManager.HostInput` | The fake mouse and keyboard |
| `FakeJoystickDevice.SetAxisValue(axis, value)` | Moves an axis, from -1 to 1. Deadzones aren't imitated |
| `FakeJoystickDevice.PressButton(number)`, `FakeJoystickDevice.ReleaseButton(number)` | Buttons, starting at 1 |
| `FakeMouse.Move(dx, dy)`, `FakeMouse.Scroll(delta)` | Moves the mouse or the wheel |
| `FakeMouse.Press(button)`, `FakeMouse.Release(button)` | Mouse buttons, such as `NamedMouseButton.Left`. Needs `using SharpSticks.InputSynthesis.Mouse;` |
| `FakeKeyboard.Press(key)`, `FakeKeyboard.Release(key)` | Keys, such as `NamedKey.A`. Needs `using SharpSticks.InputSynthesis.Keyboard;` |
| `FakeOutputDevice.GetAxisValue(axis)`, `FakeOutputDevice.GetButtonState(number)` | What the profile has sent |

To test something that takes time, give `ProcessFrame` that time. The test doesn't wait for it:

```csharp
{{file:SmoothTests.cs}}
```

And for a macro that waits:

```csharp
{{file:RandomWaitTests.cs}}
```

And for an output:

```csharp
{{file:StatusFileTests.cs}}
```

An output with values gets its rules from `Show`, and is in `Outputs` instead of `Routes`:

```csharp
{{file:StatusColorTests.cs}}
```

What is set once for a profile is in `Defaults`:

```csharp
{{file:BlinkingTests.cs}}
```

A companion needs no profile for its test:

```csharp
{{file:NowRunningTests.cs}}
```

### A whole profile

`BuildProfile` starts a profile as it is in a file, such as the one that your importer has made. This is the test for the importer above:

```csharp
{{file:ButtonListTests.cs}}
```

- `LoadedProfile.Load(path)` reads a profile from a file, and `LoadedProfile.FromDocument` takes one that you already have.
- Each device of the profile is the fake one with the same name, and each output is the fake one with its number, from 1. If one is missing, the message names it.
- If the profile uses your classes, pass them on: `fakes.BuildProfile(profile, CustomTypes.All)`.
- Nothing is really pressed, played or started. `FakeDeviceManager.InputSynthesizer` has the keys and the mouse input in `Events`, and `FakeDeviceManager.MacroHost` has the sounds, the spoken texts and the programs in `Started`. Their types, such as `PlaySoundCall`, need `using SharpSticks.InputSynthesis.Calls;`.
- Companions aren't started, and nothing is read from your `sharpsticks` folder. So a profile with a connection needs it in `LoadedProfile.Connections`.

More examples are in the [tests of SharpSticks](https://github.com/SharpSticks/sharpsticks/tree/main/src/Tests).

## What you can't write

| Kind | State |
| --- | --- |
| Button modifiers, such as a long press | Not yet. With `[DeriveConfig]`, they are the compiler error `STICKS022` |
| Conditions | Not planned |
| Outputs that follow an axis | Not yet |
| Support for other devices | Not planned. What another device or a game reports can come in through a computed source, see [Data from outside](#data-from-outside). A source that isn't a computed one is the compiler error `STICKS022` too |

## Other packages

1. Add the version to `Directory.Packages.props`: `<PackageVersion Include="Name" Version="1.2.3" />`
2. Add the package to the project, without a version: `<PackageReference Include="Name" />`

Packages that are only on this PC go into the folder `packages` in your `sharpsticks` folder. To use another folder, add it to `NuGet.Config` of this solution. For profiles that use its packages directly, add it under **Folders with packages** in the settings of SharpSticks.

## Id and versions

The id and the version are in `Extensions/Extensions.csproj`, as `PackageId` and `Version`.

- **An id has three parts**: your name or that of your group, `SharpSticks`, and what the extension is for, such as `Acme.SharpSticks.ButtonBox`. So people see at once on nuget.org what it belongs to and who has made it. Ids that begin with `SharpSticks.` are only for SharpSticks itself.
- **The version is the one you mean**, for example `1.0.0`. The app counts its own builds: `1.0.0-debug.1`, `1.0.0-debug.2` and so on. It never uses a number twice, and it goes on counting when you change the version.
- **A profile names the package and one exact version**, under `packages`: `{ "id": "{{id}}", "follow": true, "version": "1.0.0-debug.7" }`. With `follow`, **Reload extensions** moves the version to the newest build. Without it, the version stays until you choose another one.
- **Each branch of a profile has its own list.** So one branch can follow your newest code while another one stays with a version that works.
- **A package for all profiles** isn't in their lists but in the file `extensions.json` in your `sharpsticks` folder. The editor changes it.
- **Changing the id makes another package.** Profiles that name the old one don't find your code anymore.

## Updates of SharpSticks

The app builds your classes with the SharpSticks packages of exactly its own version, from nuget.org or the folder `packages`. `SharpSticks.Packages.props` asks for the same ones. After an update of the app, it writes the new version there before it builds or opens this solution. Nothing else changes. Run `dotnet test` then, to see whether your code still works.

## Sharing your classes

Click **Pack a release** in the editor. It puts the package, in the version of the project and without `-debug`, into the folder `packages` in your `sharpsticks` folder. This does the same:

```
dotnet pack Extensions -o ../../packages
```

You can give that file to somebody, or publish it on nuget.org yourself. The app never publishes anything. For nuget.org, the id has to be one that nobody else has. Set a new version in the project after each release, because NuGet keeps the content of a version it has seen. Remember that whoever installs a package runs your code with their own rights.

Pack without `--no-build`. The build puts the id and the version into the classes.

### Being found

The tags of the package say what it is for. They are in `PackageTags` of `Extensions.csproj`, with a space between two of them. The app reads them from nuget.org and from the folders with packages. When somebody has a device or a game that your package is for, the app suggests it there.

| Tag | For | Example |
| --- | --- | --- |
| `{{tag}}` | Every extension. Without it, the app finds the package only by its whole id. It is there already | `{{tag}}` |
| `{{vendorTag}}<vendor>` | About everything that one maker has for players | `{{vendorTag}}3344` |
| `{{deviceTag}}<vendor>-<product>` | Only some devices of a maker, with one tag for each. Leave the tag for the maker out then | `{{deviceTag}}044f-0404` |
| `{{gameTag}}<program>` | A game: the name of its program without `.exe`, in small letters, with a `-` for each space. One tag for each program that it has. If the program has a name that says nothing, such as `game.exe`, take the name of the game | `{{gameTag}}dcs` |
| `{{importTag}}` | It reads the profiles of another program | `{{importTag}}` |

- The numbers are four small hex digits each. The editor shows them in the details of a device, as "Vendor : product".
- {{sharedVendors}} belong to many makers at once, because they came with a chip or were given away. They only count in a tag for a device.
- A tag is only a hint for people who look for something. What your class works with is what its `[InputDevice]` says. If that names a maker and the package has no tag for it, packing warns with `STICKS054` and names the tag to add.
- Give a package for a game a `Title` with the name that people know, such as "DCS World". A `Description` in one short sentence is shown beside the id.
- Nothing about the PC of anybody is sent for that. The app gets the whole list of extensions and compares it on the PC.

Whoever adds your package to a profile is asked once on each PC whether it may run there, because a package can already run code while it is built in. Nothing is built before that. A new version is asked about again. For your own code in this folder, the app doesn't ask, because it has created the folder. It does ask about a folder that somebody else has copied here.

## If something doesn't work

| What you see | What to do |
| --- | --- |
| `NU1101` or `NU1102`, a SharpSticks package isn't found | The version in `SharpSticks.Packages.props` is neither on nuget.org nor in the folder `packages`. This happens with a test build of the app. Put its packages into that folder |
| `NU1301`, a source can't be read | The folder `packages` in your `sharpsticks` folder is missing, or you are offline |
| `NU1008`, a version in a project | Move the version to `Directory.Packages.props` |
| `NU1010`, a package without a version | Add it to `Directory.Packages.props` |
| `NU5104` while packing | The SharpSticks packages are a preview, so yours has to be one too: use a version such as `1.0.0-preview.1` |
| `CS0246` for `DeriveConfig` or `Ratio` | The packages are older than the attributes. Check the version in `SharpSticks.Packages.props` |
| The modifier has no effect in a test | Pass it to `RouteTo` as `modifier`, and call `ProcessFrame` after each change of an input |
| `KeyNotFoundException` in `CreateModifierRuntimeContext` | You register an axis or button whose `FillDevices` isn't called in yours |
| The value stops before it has arrived | The runtime object needs `IContinuousRuntimeModifier` |
| `STICKS025` | Two classes that this project can reach have the same name in `[DeriveConfig]`. The message names both and their assemblies |
| `STICKS035` | A class of another assembly, or one of its settings, isn't public, and that assembly has no list of its own. Make it public, or give that assembly the file `Exports.cs` too |
| A macro step runs only once, though it should repeat | After `MacroStatus.WaitUntil`, the macro goes on with the next step |
| `output.button` or `output.unknown` at a macro step | `FillOutputs` names a button or a virtual device that the profile doesn't have |
| Your class doesn't appear in the editor | It has no `[DeriveConfig]`, or your code doesn't build. The editor then says so at the top, and a click shows the errors |
| "Packages to allow" in the editor | The profile uses a package that you haven't allowed on this PC. Click it for the list |
| "Ambiguous project name" while packing | The `PackageId` was given on the command line. It belongs into `Extensions/Extensions.csproj` |
| "This version was packed before" | Set a new `Version` in `Extensions/Extensions.csproj` |
| `modifier.custom.unknown`, `action.custom.unknown`, `source.custom.unknown` or `target.custom.unknown` | The profile names a class that isn't there, or one of another kind, such as a modifier where a macro step belongs |
| `computed.unknown` | A route names an id that isn't under `computed` |
| `computed.output` | The computed source is an axis where a button is needed, or the other way round |
| `choosing-only.route` or `choosing-only.mode` | A source with `[ChoosesOnly]` is the input of a route or a macro, or it switches a mode that has steps. Choose another input, or a mode without steps |
| `outside.shown` | A rule of an output shows a value that sets what the rule reads. Read another state, or say in the problem list that it is intended |
| `outside.loop` | A route or macro sets a state of an extension that it also reads. Read or set another state in one of the two places |
| `computed.cycle` | Computed sources read each other in a loop. The message names them in order. One of them has to read something else |
| `STICKS030` | The default of a number is outside its range. Without a default it is 0. The message says how to give it one |
| `STICKS046` | A part of a value gets its default in the constructor, where the editor can't see it. Write it behind the property |
| `STICKS047` | `[ShownWithoutRule]` is on a setting that can't have it. The message says why |
| `STICKS048` | `[FollowsAxis]` is on something that can't follow an axis. The message says why |
| `STICKS049` | `[InputDevice]` has `Products`, but no `Vendor`. Each maker numbers its products by itself, so set both |
| `STICKS050` | An importer doesn't say which files it reads, or `[ImportsFiles]` is on something else. The message says what is missing |
| `STICKS051` | A companion has no text for its switch, or `[ProfileSwitch]` is on something else |
| `STICKS052` | `[InPlaceOf]` is on a setting that can't have it. The message says why |
| `STICKS053` | Something is in [settings that are set once](#settings-that-are-set-once) that can't be there, such as an axis or a password |
| `STICKS054` | Only while packing: a class is for devices of a maker, but `PackageTags` has no tag for them. The message names the one to add, see [Being found](#being-found) |
| `STICKS037` | The name in `[DeriveConfig]` is one that profiles use for their own states: `axisZone`, `program` or `buttonState`. Put your own prefix before it |
| A setting is refused with `value.range` | It is outside the range of its attribute |
| `value.missing` | The setting is `required`, or it is `null` and its type has no `?` |
| `value.type`, `value.option` or `value.kind` | The stored value has another type than the property, isn't one of the choices, or is a kind of axis or button that doesn't fit |
| `value.unknown` | The class has no such setting. After renaming a property, add `[ConfigName]` |
| `value.refused` | The property itself threw an exception for this value |

## Links

- [SharpSticks on GitHub](https://github.com/SharpSticks/sharpsticks)
- [The interfaces and built-in modifiers](https://github.com/SharpSticks/sharpsticks/tree/main/src/InputAbstractions). `AxisCurve.cs` is a good modifier to read, and `Macros.cs` has the built-in macro steps
- [The fakes](https://github.com/SharpSticks/sharpsticks/tree/main/src/Testing)
- [Questions and problems](https://github.com/SharpSticks/sharpsticks/issues)

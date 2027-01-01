using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>What changes before a step. Everything not named stays where it was.</summary>
public sealed record SimulatedInputs
{
	/// <summary>The input of a modifier.</summary>
	public double? Value { get; init; }

	/// <summary>Starts a macro step, from its beginning if it still runs.</summary>
	public bool Run { get; init; }

	/// <summary>
	/// The other inputs, by the setting that holds them, such as <c>reset</c> or <c>stickCurve.reset</c>. An
	/// axis has the value that the setting reads, before its deadzone. A mouse axis has its movement in this
	/// step, in units of the setting. A button is pressed with any value but 0.
	/// </summary>
	public ImmutableSortedDictionary<string, double> Settings { get; init; } = ImmutableSortedDictionary<string, double>.Empty;
}

/// <param name="Output">
/// What the modifier or the computed input gives: 0 or 1 for one that is a button. NaN if it is no number, and for a macro step.
/// </param>
/// <param name="Blend">The share of the precision curve in it. Null without a blended curve.</param>
public readonly record struct SimulatedStep(double Output, double? Blend)
{
	/// <summary>The macro step isn't over: it wants the next frame, or the macro still waits because of it.</summary>
	public bool IsRunning { get; init; }

	/// <summary>How long the macro still waits before it goes on, in milliseconds. Null if it doesn't.</summary>
	public double? WaitMs { get; init; }

	/// <summary>
	/// What the macro step has sent since the last frame, in this order, as the steps that would do the same. Output buttons only
	/// come if they changed, and after the rest of the frame.
	/// </summary>
	public ImmutableArray<MacroActionDto> Sent { get; init; } = [];
}

/// <summary>What of a profile a <see cref="SimulatedPart"/> is.</summary>
public enum SimulatedKind
{
	Modifier,

	/// <summary>A computed input, from <see cref="ProfileDocument.Computed"/>.</summary>
	Source,

	/// <summary>A step of a macro.</summary>
	Action,
}

/// <summary>What became of a modifier's state when its settings were changed.</summary>
public enum SimulatedState
{
	/// <summary>
	/// It has none that the library knows of. One that a type keeps outside of
	/// <see cref="StatefulRuntimeInputModifier{TValue,TState}"/> has started over.
	/// </summary>
	None,
	Kept,

	/// <summary>Some of the modifiers in it started over.</summary>
	Partly,
	Lost,
}

internal static class SimulatedText
{
	public static string Of(SimulatedKind kind) => kind switch
	{
		SimulatedKind.Source => "computed input",
		SimulatedKind.Action => "step",
		_ => "modifier",
	};

	/// <param name="kind">What was asked.</param>
	/// <param name="name">What it was asked for. Null if that isn't known.</param>
	public static ProfileException UnknownInput(SimulatedKind kind, string? name = null) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error, Code = "input.unknown", Path = string.Empty,
		Message = name is null ? $"The {Of(kind)} has no such input." : $"The {Of(kind)} has no input '{name}' that can be moved.",
	});
}

/// <summary>
/// A part of a profile that is made once and kept: with the real runtime and devices that don't exist, so it does
/// what it does in a game. Also for one written outside the library. Opens nothing. Not for several
/// threads at a time.
/// </summary>
public abstract class SimulatedPart : IDisposable
{
	public const double MaxElapsedMs = 60_000;

	private readonly CustomKinds? _CustomTypes;

	private protected SimulatedPart(CustomKinds? customTypes)
	{
		_CustomTypes = customTypes;
	}

	private protected SimulatedControls Controls { get; } = new();
	private protected Made _Current = null!;

	/// <summary>A mouse axis was moved in the last step.</summary>
	private protected bool _HasMouseMoved;

	/// <param name="prepared">From one of the methods of <see cref="ModifierSimulator"/> that prepare a part.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <exception cref="ProfileException">The part has errors.</exception>
	public static SimulatedPart Open(LoadedProfile prepared, CustomKinds? customTypes = null) => KindOf(prepared) switch
	{
		SimulatedKind.Source => new SimulatedSource(prepared, customTypes),
		SimulatedKind.Action => new SimulatedAction(prepared, customTypes),
		_ => SimulatedModifier.Open(prepared, customTypes),
	};

	/// <summary>What a prepared profile was prepared for.</summary>
	public static SimulatedKind KindOf(LoadedProfile prepared) => prepared.Document.Routes!.Value[0] switch
	{
		ButtonRouteDto => SimulatedKind.Source,
		MacroRouteDto => SimulatedKind.Action,
		_ => SimulatedKind.Modifier,
	};

	public abstract SimulatedKind Kind { get; }

	/// <summary>Its output also changes while the input stands still.</summary>
	public abstract bool IsContinuous { get; }

	/// <summary>
	/// The names for <see cref="SimulatedInputs.Settings"/>, from <see cref="PathOf"/>, in the order of the settings. A message
	/// names an input by its place in here. Others have it after <see cref="Set"/>.
	/// </summary>
	public ImmutableArray<string> Inputs => _Current.Inputs;

	/// <summary>One frame.</summary>
	/// <param name="inputs">What moves before it.</param>
	/// <param name="elapsedMs">The time since the last one, up to <see cref="MaxElapsedMs"/>.</param>
	/// <exception cref="ProfileException">It has no such input. Nothing has happened then.</exception>
	public SimulatedStep Step(SimulatedInputs inputs, double elapsedMs)
	{
		if (elapsedMs is not (>= 0 and <= MaxElapsedMs))
		{
			throw new ArgumentOutOfRangeException(nameof(elapsedMs));
		}

		// All of them before the first one moves.
		var moves = inputs.Settings.Select(setting => Move(setting.Key, setting.Value)).ToList();
		_HasMouseMoved = false;
		foreach (var move in moves)
		{
			move();
		}

		Controls.Now += (long)(elapsedMs * TimeSpan.TicksPerMillisecond);
		return Step(inputs, Math.Max((long)(elapsedMs * TimeSpan.TicksPerMillisecond), 1));
	}

	/// <summary>The frame itself. The named inputs and the time have moved.</summary>
	private protected abstract SimulatedStep Step(SimulatedInputs inputs, long elapsedTicks);

	/// <summary>
	/// Gives it other settings. The inputs and the time stay, and also the state of every modifier whose
	/// type is still there. A mouse axis that is read as a stick is back at its center.
	/// </summary>
	/// <exception cref="ProfileException">The new settings have errors. The old ones stay then.</exception>
	public virtual SimulatedState Set(LoadedProfile prepared)
	{
		var before = _Current;
		var next = Make(prepared, before);
		var kept = 0;
		foreach (var group in before.Stateful.GroupBy(static modifier => modifier.GetType()))
		{
			var old = group.ToList();
			var now = next.Stateful.Where(modifier => modifier.GetType() == group.Key).ToList();
			// With one more or less, nobody can tell which is which.
			if (old.Count == now.Count)
			{
				kept += old.Zip(now).Count(static pair => pair.Second.TryTakeState(pair.First));
			}
		}

		_Current = next;
		before.Runtime.Dispose();
		return before.Stateful.IsEmpty ? SimulatedState.None
			: kept == before.Stateful.Length ? SimulatedState.Kept
			: kept > 0 ? SimulatedState.Partly
			: SimulatedState.Lost;
	}

	public void Dispose() => _Current.Runtime.Dispose();

	// ---- Making it --------------------------------------------------------------------------------

	private protected sealed record Made
	{
		public required LoadedProfile Profile { get; init; }
		public required IOutputRuntimeContext<SimulatedInput, SimulatedOutput> Runtime { get; init; }
		public required SimulatedSink Sink { get; init; }
		public required ImmutableArray<IStatefulRuntimeModifier> Stateful { get; init; }

		/// <summary>The part as the profile stores it, or its settings. The inputs are found in it.</summary>
		public required JsonElement Settings { get; init; }

		public required ImmutableArray<string> Inputs { get; init; }

		/// <summary>Stands in the route in place of the part. Null if nothing does.</summary>
		public required object? Probe { get; init; }
	}

	/// <summary>The profile that is compiled, if it isn't the prepared one.</summary>
	private protected virtual LoadedProfile Complete(LoadedProfile prepared, CustomKinds? customTypes) => prepared;

	/// <summary>The part, or its settings if it has no name for itself.</summary>
	private static JsonElement SettingsIn(LoadedProfile prepared) => prepared.Document.Routes!.Value[0] switch
	{
		AxisRouteDto { Source: ComputedAxisSourceDto axis } => SettingsOf(prepared.Document.Computed![axis.Source]),
		ButtonRouteDto route => SettingsOf(prepared.Document.Computed![((ComputedButtonSourceDto)route.Source).Source]),
		MacroRouteDto macro => JsonSerializer.SerializeToElement(macro.OnPress!.Value[0], ProfileJsonContext.Default.MacroActionDto),
		var route => JsonSerializer.SerializeToElement(((AxisRouteDto)route).Modifier!, ProfileJsonContext.Default.ModifierDto),
	};

	/// <summary>Puts something into the route that listens.</summary>
	private protected abstract (IConfigurableRoute Route, object? Probe) Listen(IConfigurableRoute route, LoadedProfile prepared, SimulatedSink sink);

	/// <summary>Before the first frame of a runtime that replaces another one.</summary>
	private protected virtual void Continue(Made before, IOutputRuntimeContext<SimulatedInput, SimulatedOutput> runtime)
	{
	}

	private protected Made Make(LoadedProfile prepared, Made? before = null)
	{
		prepared = Complete(prepared, _CustomTypes);
		var deviceIds = DeviceMatching.AssignIds(prepared.Devices, DeviceMatching.CurrentPlatform);
		var compiled = ProfileCompiler.Compile(prepared, deviceIds, _CustomTypes, isTunable: false, isWatch: false, isTrial: Kind == SimulatedKind.Source);
		var sink = new SimulatedSink(prepared.Document.Outputs);
		var (route, probe) = Listen(compiled.Routes[0], prepared, sink);
		var runtime = StatefulModifiers.Collect(() => RuntimeBuilder.Build(new RuntimeBuilder.BuildOptions<SimulatedInput, SimulatedOutput>
		{
			Name = compiled.Name,
			OutputDeviceFactory = new SimulatedOutput.Factory(sink),
			InitializeInputSynthesizer = false,
			OpensExtensionOutputs = false,
			HostInput = new SimulatedHostInput(Controls),
			TimeSource = Controls,
			ConnectedDevices = [..deviceIds.Select(device => new SimulatedInput(device.Value, device.Key, prepared.Devices[device.Key], Controls))],
			MainLayer = compiled.MainLayer,
			Layers = compiled.Layers,
			Routes = [route],
			// Trying something out must not connect to a game a second time.
			OpensOutsideSources = false,
		}), out var stateful);
		try
		{
			if (before is not null)
			{
				Continue(before, runtime);
			}

			// Everything at rest. For a modifier this only reads the inputs, so that a sweep is possible and its state is
			// still that of the start.
			runtime.ProcessFrame();
		}
		catch
		{
			runtime.Dispose();
			throw;
		}

		sink.Clear();
		var settings = SettingsIn(prepared);
		return new()
		{
			Profile = prepared, Runtime = runtime, Sink = sink, Probe = probe, Stateful = stateful, Settings = settings, Inputs = InputsIn(prepared, settings),
		};
	}

	// ---- Inputs by name -----------------------------------------------------------------------------

	/// <summary>Finds the input in the settings as the profile stores them.</summary>
	/// <returns>What moves it.</returns>
	private Action Move(string name, double value)
	{
		if (!double.IsFinite(value) || Find(name) is not { } element)
		{
			throw Unknown(name);
		}

		try
		{
			// The value of an axis, which is a modifier of its own.
			if (NameIn(element) == "axisValue")
			{
				element = element.GetProperty("source");
			}

			return NameIn(element) is "axis" or "mouseAxis"
				? Move(name, element.Deserialize(ProfileJsonContext.Default.AxisSourceDto)!, value)
				: Move(name, element.Deserialize(ProfileJsonContext.Default.ButtonSourceDto)!, value != 0);
		}
		catch (Exception exception) when (exception is JsonException or NotSupportedException)
		{
			throw Unknown(name);
		}
	}

	private Action Move(string name, AxisSourceDto source, double value)
	{
		switch (source)
		{
			case DeviceAxisSourceDto axis:
				var reading = AxisReading.InModifier(_Current.Profile.Devices, axis);
				var isUnsigned = reading.Mode == AxisMode.Unsigned;
				var read = !reading.Invert ? value : isUnsigned ? 1 - value : -value;
				return () => Controls.SetAxis(axis.Device, axis.Axis, isUnsigned ? 2 * read - 1 : read);
			case MouseAxisSourceDto mouse:
				var counts = value * (mouse.CountsPerUnit ?? MouseAxisBinding.DefaultCountsPerUnit) * (mouse.Invert == true ? -1 : 1);
				return () =>
				{
					Controls.MoveMouse(mouse.Axis, counts);
					_HasMouseMoved = true;
				};
			default:
				throw Unknown(name);
		}
	}

	private Action Move(string name, ButtonSourceDto source, bool isPressed) => source switch
	{
		DeviceButtonSourceDto { Button: >= 1 and <= 128 } button => () => Controls.SetButton(button.Device, button.Button, isPressed),
		// A hat is in one place at a time: pressing a direction moves it there, and letting go of the one it is at puts it to rest.
		HatSourceDto { Hat: >= 1 and <= HatStates.MaxHats } hat => () =>
		{
			if (isPressed || Controls.Hats(hat.Device)[hat.Hat] == hat.Direction)
			{
				Controls.SetHat(hat.Device, hat.Hat, isPressed ? hat.Direction : null);
			}
		},
		KeySourceDto { Key: { UsagePage: Key.KeyboardUsagePage, Usage: < KeyboardState.KeyCount } key } => () => Controls.SetKey(key, isPressed),
		MouseButtonSourceDto { Button: { Index: >= 1 and <= 64 } button } => () => Controls.SetMouseButton(button, isPressed),
		ProcessSourceDto process => () => Controls.SetProgram(process.Program, process.Condition, isPressed),
		_ => throw Unknown(name),
	};

	/// <summary>The name of an input as it is in <see cref="Inputs"/>: <c>factors[0].source</c> is the same as <c>factors.0.source</c>.</summary>
	internal static string PathOf(string name) => string.Join('.', PartsOf(name));

	private static string[] PartsOf(string name) => name.Replace('[', '.').Split(['.', ']'], StringSplitOptions.RemoveEmptyEntries);

	/// <summary><see cref="Inputs"/> of a part that isn't made.</summary>
	/// <param name="prepared">From one of the methods of <see cref="ModifierSimulator"/> that prepare a part.</param>
	internal static ImmutableArray<string> InputsOf(LoadedProfile prepared) => InputsIn(prepared, SettingsIn(prepared));

	/// <summary>Everything that <see cref="Find"/> can find and that reads a control.</summary>
	private static ImmutableArray<string> InputsIn(LoadedProfile profile, JsonElement settings)
	{
		var names = ImmutableArray.CreateBuilder<string>();
		Add(string.Empty, settings);
		return names.DrainToImmutable();

		void Add(string path, JsonElement element)
		{
			element = Open(profile, element);
			if (path.Length > 0 && NameIn(element) is "axis" or "mouseAxis" or "axisValue" or "button" or "hat" or "key" or "mouseButton" or "process")
			{
				names.Add(path);
			}

			if (element.ValueKind == JsonValueKind.Object)
			{
				foreach (var property in element.EnumerateObject())
				{
					Add(path.Length == 0 ? property.Name : $"{path}.{property.Name}", property.Value);
				}
			}
			else if (element.ValueKind == JsonValueKind.Array)
			{
				var index = 0;
				foreach (var entry in element.EnumerateArray())
				{
					Add(path.Length == 0 ? $"{index}" : $"{path}.{index}", entry);
					index++;
				}
			}
		}
	}

	private JsonElement? Find(string name)
	{
		var at = Open(_Current.Settings);
		foreach (var part in PartsOf(name))
		{
			if (at.ValueKind == JsonValueKind.Array)
			{
				if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= at.GetArrayLength())
				{
					return null;
				}

				at = Open(at[index]);
			}
			else if (at.ValueKind == JsonValueKind.Object && at.TryGetProperty(part, out var next))
			{
				at = Open(next);
			}
			else
			{
				return null;
			}
		}

		return at.ValueKind == JsonValueKind.Object && NameIn(at) is not null ? at : null;
	}

	private JsonElement Open(JsonElement element) => Open(_Current.Profile, element);

	/// <summary>A reference leads to the shared modifier, a computed input to its settings, and a custom type to its own.</summary>
	private static JsonElement Open(LoadedProfile profile, JsonElement element)
	{
		// The validator refuses references in a circle, so this ends.
		while (NameIn(element) == "ref" && element.TryGetProperty("curve", out var id)
		       && profile.Document.Curves?.FirstOrDefault(curve => ProfileIds.Comparer.Equals(curve.Key, id.GetString())).Value is { } shared)
		{
			element = JsonSerializer.SerializeToElement(shared, ProfileJsonContext.Default.ModifierDto);
		}

		if (NameIn(element) == ComputedSourceDto.Kind && element.TryGetProperty("source", out var sourceId)
		    && profile.Document.Computed?.FirstOrDefault(source => ProfileIds.Comparer.Equals(source.Key, sourceId.GetString())).Value is { } computed)
		{
			return SettingsOf(computed);
		}

		return NameIn(element) == "custom" && element.TryGetProperty("values", out var values) ? values : element;
	}

	/// <summary>The settings, in which the inputs are.</summary>
	private protected static JsonElement SettingsOf(ComputedSourceDto source)
	{
		var settings = (JsonObject)source.Settings.DeepClone();
		// Its settings only have the name of the program and say what about it counts.
		if (BuiltInSources.Find(source.Type, source.Package)?.Schema.Type == BuiltInSources.Program
		    && settings[BuiltInSources.Settings.Program]?.GetValueKind() == JsonValueKind.String)
		{
			ButtonSourceDto program = new ProcessSourceDto
			{
				Program = settings[BuiltInSources.Settings.Program]!.GetValue<string>(),
				Condition = settings[BuiltInSources.Settings.When]?.ToString() == BuiltInSources.Settings.Focused ? ProcessConditionKind.Focused : ProcessConditionKind.Running,
			};
			settings[BuiltInSources.Settings.Program] = JsonSerializer.SerializeToNode(program, ProfileJsonContext.Default.ButtonSourceDto);
		}

		return JsonSerializer.SerializeToElement(settings, ProfileJsonContext.Default.JsonObject);
	}

	private static string? NameIn(JsonElement element) =>
		element.ValueKind == JsonValueKind.Object && element.TryGetProperty(ProfileJson.Discriminator, out var kind) && kind.ValueKind == JsonValueKind.String
			? kind.GetString()
			: null;

	private ProfileException Unknown(string name) => SimulatedText.UnknownInput(Kind, name);
}

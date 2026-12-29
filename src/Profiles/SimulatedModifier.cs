using System.Globalization;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>What changes before a step. Everything not named stays where it was.</summary>
public sealed record SimulatedInputs
{
	/// <summary>The input of the modifier.</summary>
	public double? Value { get; init; }

	/// <summary>
	/// The other inputs, by the setting that holds them, such as <c>reset</c> or <c>stickCurve.reset</c>. An
	/// axis has the value that the setting reads, before its deadzone. A mouse axis has its movement in this
	/// step, in units of the setting. A button is pressed with any value but 0.
	/// </summary>
	public ImmutableSortedDictionary<string, double> Settings { get; init; } = ImmutableSortedDictionary<string, double>.Empty;
}

/// <param name="Output">What the modifier gives.</param>
/// <param name="Blend">The share of the precision curve in it. Null without a blended curve.</param>
public readonly record struct SimulatedStep(double Output, double? Blend);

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

/// <summary>
/// A modifier that is made once and kept: with the real runtime and devices that don't exist, so it does
/// what it does in a game. Also for one written outside the library. Opens nothing. Not for several
/// threads at a time.
/// </summary>
/// <remarks>
/// <see cref="Sweep"/> asks this same object with <see cref="ApplyMode.Peek"/>, so it is exact and leaves no
/// trace, if the type keeps the contract of that mode: derive from
/// <see cref="StatefulRuntimeInputModifier{TValue,TState}"/>, and pass the mode on to modifiers inside.
/// </remarks>
//TODO: the same for macro steps and computed sources (source.open and source.step).
public sealed class SimulatedModifier : IDisposable
{
	public const double MaxElapsedMs = 60_000;

	/// <summary>The usual time between two frames.</summary>
	private static readonly long _FrameTicks = TimeSpan.FromMilliseconds(4).Ticks;

	private readonly SimulatedControls _Controls = new();
	private readonly CustomKinds? _CustomTypes;
	private Made _Made;
	private long _LastElapsed = _FrameTicks;

	/// <summary>In the last step.</summary>
	private bool _HasMouseMoved;

	private SimulatedModifier(LoadedProfile prepared, CustomKinds? customTypes)
	{
		_CustomTypes = customTypes;
		_Made = Make(prepared);
	}

	/// <param name="prepared">From <see cref="ModifierSimulator.Prepare"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <exception cref="ProfileException">The modifier has errors.</exception>
	public static SimulatedModifier Open(LoadedProfile prepared, CustomKinds? customTypes = null) => new(prepared, customTypes);

	/// <summary>Its output also changes while the input stands still.</summary>
	public bool IsContinuous => _Made.Probe.Inner is IContinuousRuntimeModifier;

	/// <summary>One frame.</summary>
	/// <param name="inputs">What moves before it.</param>
	/// <param name="elapsedMs">The time since the last one, up to <see cref="MaxElapsedMs"/>.</param>
	/// <exception cref="ProfileException">The modifier has no such input. Nothing has happened then.</exception>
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

		if (inputs.Value is { } value)
		{
			var source = _Made.Source;
			_Controls.SetAxis(source.Device, source.Axis, value);
		}

		_LastElapsed = Math.Max((long)(elapsedMs * TimeSpan.TicksPerMillisecond), 1);
		_Controls.Now += (long)(elapsedMs * TimeSpan.TicksPerMillisecond);
		var probe = _Made.Probe;
		probe.IsOn = true;
		_Made.Runtime.ProcessFrame();
		return new(probe.Output, (probe.Inner as IBlendingRuntimeModifier)?.Blend);
	}

	/// <summary>
	/// The curve that applies now: what the next frame would give for each input, as long after the last
	/// one as that one was. Changes nothing. Before the first <see cref="Step"/>, each point is a first frame.
	/// </summary>
	/// <returns>The output for each input.</returns>
	public ImmutableArray<double> Sweep(double from, double to, int points, CancellationToken cancellation = default)
	{
		if (!ModifierSimulator.IsValid(from, to, points))
		{
			throw new ArgumentOutOfRangeException(nameof(points), $"A sweep goes from -1 to 1 in 2 to {ModifierSimulator.MaxPoints} points.");
		}

		var probe = _Made.Probe;
		if (_HasMouseMoved)
		{
			// The movement was over with its step. A frame without it, which the modifier doesn't see.
			_HasMouseMoved = false;
			probe.IsOn = false;
			_Made.Runtime.ProcessFrame();
		}

		var values = ImmutableArray.CreateBuilder<double>(points);
		var now = _Controls.Now;
		_Controls.Now += _LastElapsed;
		try
		{
			for (var point = 0; point < points; point++)
			{
				cancellation.ThrowIfCancellationRequested();
				var value = from + (to - from) * point / (points - 1);
				values.Add(probe.Inner?.Apply(value, probe.Frame!, ApplyMode.Peek) ?? value);
			}
		}
		finally
		{
			_Controls.Now = now;
		}

		return values.MoveToImmutable();
	}

	/// <summary>
	/// Gives it other settings. The inputs and the time stay, and also the state of every modifier whose
	/// type is still there. A mouse axis that is read as a stick is back at its center.
	/// </summary>
	/// <exception cref="ProfileException">The new settings have errors. The old ones stay then.</exception>
	public SimulatedState Set(LoadedProfile prepared)
	{
		var before = _Made;
		var next = Make(prepared);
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

		_Made = next;
		before.Runtime.Dispose();
		return before.Stateful.IsEmpty ? SimulatedState.None
			: kept == before.Stateful.Length ? SimulatedState.Kept
			: kept > 0 ? SimulatedState.Partly
			: SimulatedState.Lost;
	}

	public void Dispose() => _Made.Runtime.Dispose();

	// ---- Making it --------------------------------------------------------------------------------

	private sealed record Made
	{
		public required LoadedProfile Profile { get; init; }
		public required IOutputRuntimeContext<SimulatedInput, SimulatedOutput> Runtime { get; init; }
		public required Probe Probe { get; init; }
		public required ImmutableArray<IStatefulRuntimeModifier> Stateful { get; init; }

		private AxisRouteDto Route => (AxisRouteDto)Profile.Document.Routes!.Value[0];
		public DeviceAxisSourceDto Source => (DeviceAxisSourceDto)Route.Source;
		public ModifierDto Modifier => Route.Modifier!;
	}

	private Made Make(LoadedProfile prepared)
	{
		var deviceIds = DeviceMatching.AssignIds(prepared.Devices, DeviceMatching.CurrentPlatform);
		var compiled = ProfileCompiler.Compile(prepared, deviceIds, _CustomTypes);
		var route = (AxisRoute)compiled.Routes[0];
		var probe = new Probe(route.Modifier);
		var runtime = StatefulModifiers.Collect(() => RuntimeBuilder.Build(new RuntimeBuilder.BuildOptions<SimulatedInput, SimulatedOutput>
		{
			Name = compiled.Name,
			OutputDeviceFactory = SimulatedOutput.Factory.Instance,
			InitializeInputSynthesizer = false,
			HostInput = new SimulatedHostInput(_Controls),
			TimeSource = _Controls,
			ConnectedDevices = [..deviceIds.Select(device => new SimulatedInput(device.Value, device.Key, prepared.Devices[device.Key], _Controls))],
			MainLayer = compiled.MainLayer,
			Layers = compiled.Layers,
			Routes = [route with { Modifier = probe }],
		}), out var stateful);
		try
		{
			// Reads the inputs without the modifier, so that a sweep is possible and its state is still that of the start.
			runtime.ProcessFrame();
		}
		catch
		{
			runtime.Dispose();
			throw;
		}

		return new() { Profile = prepared, Runtime = runtime, Probe = probe, Stateful = stateful };
	}

	/// <summary>Stands in the route in place of the modifier, and gives access to it and to the inputs of the last frame.</summary>
	private sealed class Probe(IAxisModifier? modifier) : IAxisModifier, IRuntimeAxisModifier
	{
		public IRuntimeAxisModifier? Inner { get; private set; }
		public InputFrame? Frame { get; private set; }
		public double Output { get; private set; }
		public bool IsOn { get; set; }

		public void FillDevices(ICollection<int> deviceIds) => modifier?.FillDevices(deviceIds);

		public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice
		{
			Inner = modifier?.CreateModifierRuntimeContext(context);
			return this;
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode)
		{
			Frame = frame;
			return IsOn ? Output = Inner?.Apply(input, frame, applyMode) ?? input : input;
		}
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
			if (Kind(element) == "axisValue")
			{
				element = element.GetProperty("source");
			}

			return Kind(element) is "axis" or "mouseAxis"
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
				var reading = AxisReading.InModifier(_Made.Profile.Devices, axis);
				var isUnsigned = reading.Mode == AxisMode.Unsigned;
				var read = !reading.Invert ? value : isUnsigned ? 1 - value : -value;
				return () => _Controls.SetAxis(axis.Device, axis.Axis, isUnsigned ? 2 * read - 1 : read);
			case MouseAxisSourceDto mouse:
				var counts = value * (mouse.CountsPerUnit ?? MouseAxisBinding.DefaultCountsPerUnit) * (mouse.Invert == true ? -1 : 1);
				return () =>
				{
					_Controls.MoveMouse(mouse.Axis, counts);
					_HasMouseMoved = true;
				};
			default:
				throw Unknown(name);
		}
	}

	private Action Move(string name, ButtonSourceDto source, bool isPressed) => source switch
	{
		DeviceButtonSourceDto { Button: >= 1 and <= 128 } button => () => _Controls.SetButton(button.Device, button.Button, isPressed),
		// A hat is in one place at a time: pressing a direction moves it there, and letting go of the one it is at puts it to rest.
		HatSourceDto { Hat: >= 1 and <= HatStates.MaxHats } hat => () =>
		{
			if (isPressed || _Controls.Hats(hat.Device)[hat.Hat] == hat.Direction)
			{
				_Controls.SetHat(hat.Device, hat.Hat, isPressed ? hat.Direction : null);
			}
		},
		KeySourceDto { Key: { UsagePage: Key.KeyboardUsagePage, Usage: < KeyboardState.KeyCount } key } => () => _Controls.SetKey(key, isPressed),
		MouseButtonSourceDto { Button: { Index: >= 1 and <= 64 } button } => () => _Controls.SetMouseButton(button, isPressed),
		ProcessSourceDto process => () => _Controls.SetProgram(process.Program, process.Condition, isPressed),
		//TODO: the inputs of a computed source.
		_ => throw Unknown(name),
	};

	private JsonElement? Find(string name)
	{
		var at = Open(JsonSerializer.SerializeToElement(_Made.Modifier, ProfileJsonContext.Default.ModifierDto));
		foreach (var part in name.Replace('[', '.').Split(['.', ']'], StringSplitOptions.RemoveEmptyEntries))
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

		return at.ValueKind == JsonValueKind.Object && Kind(at) is not null ? at : null;
	}

	/// <summary>A reference leads to the shared modifier, and a custom one to its settings.</summary>
	private JsonElement Open(JsonElement element)
	{
		// The validator refuses references in a circle, so this ends.
		while (Kind(element) == "ref" && element.TryGetProperty("curve", out var id)
		       && _Made.Profile.Document.Curves?.FirstOrDefault(curve => ProfileIds.Comparer.Equals(curve.Key, id.GetString())).Value is { } shared)
		{
			element = JsonSerializer.SerializeToElement(shared, ProfileJsonContext.Default.ModifierDto);
		}

		return Kind(element) == "custom" && element.TryGetProperty("values", out var values) ? values : element;
	}

	private static string? Kind(JsonElement element) =>
		element.ValueKind == JsonValueKind.Object && element.TryGetProperty(ProfileJson.Discriminator, out var kind) && kind.ValueKind == JsonValueKind.String
			? kind.GetString()
			: null;

	private static ProfileException Unknown(string name) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error, Code = "input.unknown", Path = string.Empty,
		Message = $"The modifier has no input '{name}' that can be moved.",
	});
}

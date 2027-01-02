namespace SharpSticks.OutputAbstractions;

/// <summary>
/// What a runtime in another process needs to go on where this one was, as data: see
/// <see cref="IHandoverRuntime.CaptureHandover"/> and <see cref="IHandoverRuntime.TakeOver"/>. Keys and mouse buttons
/// aren't in it: they are released instead of handed over.
/// </summary>
public sealed record RuntimeHandover
{
	/// <summary>The chosen layer and the layers below it by name, from the main one up. Empty before the first frame.</summary>
	public ImmutableArray<string> Layers { get; init; } = [];

	/// <summary>The layer that was chosen before that one, see <see cref="LayerRoutingExtensions.BackToPreviousLayer"/>. Null if there was none.</summary>
	public string? LayerBefore { get; init; }

	/// <summary>What modifiers kept, by <see cref="IContinuedRuntimeModifier.ContinuationKey"/>, and where the smoothed output axes are.</summary>
	public ImmutableDictionary<string, double> Positions { get; init; } = ImmutableDictionary<string, double>.Empty;

	/// <summary>Whether each state that is switched by a button is on, by its name in <see cref="HandoverNames.Toggles"/> or <see cref="HandoverNames.Presses"/>.</summary>
	public ImmutableDictionary<string, bool> Toggles { get; init; } = ImmutableDictionary<string, bool>.Empty;

	/// <summary>Where each virtual stick of the mouse is, by its name in <see cref="HandoverNames.MouseSticks"/>.</summary>
	public ImmutableDictionary<string, double> MouseSticks { get; init; } = ImmutableDictionary<string, double>.Empty;

	/// <summary>It was paused, and so held nothing.</summary>
	public bool IsPaused { get; init; }

	/// <summary>
	/// Somebody else may have had the output devices since. So nothing on them counts as known: <see cref="IHandoverRuntime.TakeOver"/>
	/// writes everything there once, also what the runtime doesn't use.
	/// </summary>
	public bool OutputsWereShared { get; init; }

	/// <summary>The buttons of output devices that are down.</summary>
	public ImmutableArray<HeldOutputButton> HeldButtons { get; init; } = [];

	/// <summary>The hats of output devices that are pushed.</summary>
	public ImmutableArray<HeldOutputHat> HeldHats { get; init; } = [];
}

/// <summary>
/// Names that last from one process to the next for what a runtime keeps and has no name for itself. A profile has
/// them: the ids of its states and routes. Within one process nothing needs them, there the sources themselves are
/// compared (<see cref="ITraceableRuntime.ContinueFrom"/>). What has no name here starts over in the other process:
/// toggles off, virtual sticks of the mouse in the middle.
/// </summary>
public sealed record HandoverNames
{
	/// <summary>A toggle counts as the same one whether it is inverted or not.</summary>
	public ImmutableDictionary<string, ToggleState> Toggles { get; init; } = ImmutableDictionary<string, ToggleState>.Empty;

	/// <summary>
	/// Only what a <see cref="PressKind.ToggledOrHeld"/> has switched on goes along. A press that is going on is forgotten, because the other process
	/// sees a button that is held already. The names must not be among those of <see cref="Toggles"/>.
	/// </summary>
	public ImmutableDictionary<string, PressState> Presses { get; init; } = ImmutableDictionary<string, PressState>.Empty;

	/// <summary>Sources in the mode <see cref="MouseAxisMode.VirtualStick"/>. One source can have several names.</summary>
	public ImmutableDictionary<string, MouseAxisBinding> MouseSticks { get; init; } = ImmutableDictionary<string, MouseAxisBinding>.Empty;
}

/// <param name="Device">The id of the output device.</param>
/// <param name="Button">Its number there.</param>
public readonly record struct HeldOutputButton(uint Device, int Button);

/// <param name="Device">The id of the output device.</param>
/// <param name="Hat">Its number there, from 1.</param>
public readonly record struct HeldOutputHat(uint Device, int Hat);

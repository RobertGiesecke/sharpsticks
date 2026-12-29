namespace SharpSticks.OutputAbstractions;

/// <summary>
/// What a runtime in another process needs to go on where this one was, as data: see
/// <see cref="IHandoverRuntime.CaptureHandover"/> and <see cref="IHandoverRuntime.TakeOver"/>. Keys and mouse buttons
/// aren't in it: they are released instead of handed over.
/// </summary>
//TODO: states that were switched on and the positions of virtual mouse sticks, once they have names that last. In one
// process they are taken over by what they read (ITraceableRuntime.ContinueFrom).
public sealed record RuntimeHandover
{
	/// <summary>The chosen layer and the layers below it by name, from the main one up. Empty before the first frame.</summary>
	public ImmutableArray<string> Layers { get; init; } = [];

	/// <summary>What modifiers kept, by <see cref="IContinuedRuntimeModifier.ContinuationKey"/>.</summary>
	public ImmutableDictionary<string, double> Positions { get; init; } = ImmutableDictionary<string, double>.Empty;

	/// <summary>It was paused, and so held nothing.</summary>
	public bool IsPaused { get; init; }

	/// <summary>The buttons of output devices that are down.</summary>
	public ImmutableArray<HeldOutputButton> HeldButtons { get; init; } = [];
}

/// <param name="Device">The id of the output device.</param>
/// <param name="Button">Its number there.</param>
public readonly record struct HeldOutputButton(uint Device, int Button);

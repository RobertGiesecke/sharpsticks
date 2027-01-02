namespace SharpSticks.InputAbstractions;

/// <summary>
/// Source-button-driven macro route. Edge-triggers <see cref="OnPress"/> when
/// <see cref="Binding"/> transitions from released to pressed, and
/// <see cref="OnRelease"/> on the inverse edge. Press and release runs share a
/// single FIFO so event order is preserved.
/// </summary>
public sealed record ButtonMacroRoute : IBoundRoute, IConfigurableRoute
{
	/// <summary>What the route is for, such as "Hold for gimbals": the editor calls it that, and nothing else depends on it.</summary>
	public string? Name { get; init; }

	public required IButtonSource Binding { get; init; }
	public ImmutableArray<IMacroAction> OnPress { get; init; } = [];
	public ImmutableArray<IMacroAction> OnRelease { get; init; } = [];

	public const MacroReentry DefaultReentry = MacroReentry.QueueUntilDone;
	public MacroReentry Reentry { get; init; } = DefaultReentry;

	/// <summary>Whether the steps of the press run again.</summary>
	public MacroRepeat Repeat { get; init; } = MacroRepeat.Once;

	/// <summary>
	/// While it runs, no other macro begins: a press of another one waits until this one is through. Those that run already go on, and so does
	/// what modes do when they begin and end.
	/// </summary>
	public bool OthersWait { get; init; }

	/// <summary>
	/// With <see cref="MacroReentry.QueueUntilDone"/>, how many presses wait while the steps run. A further one is
	/// dropped, together with its release.
	/// </summary>
	public const int MaxWaitingPresses = 16;

	IFillDevices IBoundRoute.InputSource => Binding;

	public IMergeableObject Merge(MergeObjectContext context)
	{
		var hasChanges = false;
		var x1 = Binding.MergeOrGet(context, ref hasChanges);

		var mergeOrGetAllOptions = new MergeableObjectExtensions.MergeOrGetAllOptions
		{
			ReturnUniqueItems = false,
		};
		var x2 = OnPress.MergeOrGetAll(context, ref hasChanges, mergeOrGetAllOptions);
		var x3 = OnRelease.MergeOrGetAll(context, ref hasChanges, mergeOrGetAllOptions);

		return !hasChanges
			? this
			: this with
			{
				Binding = x1,
				OnPress = x2,
				OnRelease = x3,
			};
	}
}
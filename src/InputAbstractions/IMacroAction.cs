namespace SharpSticks.InputAbstractions;

public interface IRuntimeMacroAction
{
	MacroStatus Step(MacroContext ctx);
}

public interface IMacroAction
{
	/// <summary>
	/// Report every output button this action might write to. The runtime
	/// builder unions these across all macro routes so the corresponding
	/// output devices get opened. Composite actions (If, Sequence) must
	/// recurse into their children.
	/// </summary>
	void FillOutputs(ICollection<OutputButtonBinding> outputs);

	/// <summary>
	/// The same for targets of any kind, such as the output of an extension. Whoever reports one here finds it again with
	/// <see cref="IRuntimeContext.TryGetTargetStateIndex"/>.
	/// </summary>
	void FillTargets(ICollection<ButtonTarget> targets)
	{
	}

	/// <summary>The same for output axes, for <see cref="IRuntimeContext.TryGetAxisMover"/>.</summary>
	void FillAxes(ICollection<OutputAxisBinding> axes)
	{
	}

	IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext);
}

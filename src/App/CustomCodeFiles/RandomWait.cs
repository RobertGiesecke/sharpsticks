namespace Globals.Extensions;

/// <summary>Waits for a different time in each run, before the macro goes on.</summary>
[DeriveConfig("globals.randomWait")]
public sealed record RandomWait : IMacroAction
{
	public TimeSpan Shortest { get; init; } = TimeSpan.FromMilliseconds(50);
	public TimeSpan Longest { get; init; } = TimeSpan.FromMilliseconds(100);

	// It presses nothing.
	public void FillOutputs(ICollection<OutputButtonBinding> outputs)
	{
	}

	public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext) =>
		new Runtime(Shortest, Longest > Shortest ? Longest - Shortest : TimeSpan.Zero);

	private sealed class Runtime(TimeSpan shortest, TimeSpan more) : IRuntimeMacroAction
	{
		public MacroStatus Step(MacroContext ctx) =>
			MacroStatus.WaitUntil(ctx.DeadlineFromNow(shortest + more * Random.Shared.NextDouble()));
	}
}

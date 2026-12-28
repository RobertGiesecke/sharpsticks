using System.Collections.Immutable;

namespace Globals.Extensions;

/// <summary>Presses or releases several buttons in the same frame.</summary>
[DeriveConfig("globals.chord")]
public sealed record Chord : IMacroAction
{
	public required ImmutableArray<OutputButtonBinding> Buttons { get; init; }

	/// <summary>Releases the buttons instead of pressing them.</summary>
	public bool Release { get; init; }

	// Names every output button that this step can press or release.
	public void FillOutputs(ICollection<OutputButtonBinding> outputs)
	{
		foreach (var button in Buttons)
		{
			outputs.Add(button);
		}
	}

	// Runs once, when the profile starts. The runtime knows the buttons by an index, which is looked up here.
	public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext)
	{
		var buttons = new OutputButtonStateIndex[Buttons.Length];
		for (var index = 0; index < buttons.Length; index++)
		{
			buttons[index] = runtimeContext.TryGetOutputStateIndex(Buttons[index])
			                 ?? throw new InvalidOperationException($"There is no output button {Buttons[index]}.");
		}

		return new Runtime(buttons, Release);
	}

	private sealed class Runtime(OutputButtonStateIndex[] buttons, bool release) : IRuntimeMacroAction
	{
		// Runs when the macro reaches this step.
		public MacroStatus Step(MacroContext ctx)
		{
			foreach (var button in buttons)
			{
				if (release)
				{
					ctx.Release(button);
				}
				else
				{
					ctx.Press(button);
				}
			}

			return MacroStatus.Done;
		}
	}
}

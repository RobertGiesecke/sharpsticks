namespace SharpSticks.Tests;

/// <summary>Steps that write down that they ran.</summary>
internal sealed class MacroStepsLog
{
	private readonly List<string> _Ran = new(1000);

	/// <summary>What ran since the last look.</summary>
	public string Take()
	{
		var ran = string.Join(" ", _Ran);
		_Ran.Clear();
		return ran;
	}

	public IMacroAction Step(string name) => new Action(this, name);

	private sealed class Action(MacroStepsLog log, string name) : IMacroAction, IRuntimeMacroAction
	{
		public void FillOutputs(ICollection<OutputButtonBinding> outputs)
		{
		}

		public IRuntimeMacroAction CreateRuntimeAction(IRuntimeContext runtimeContext) => this;

		public MacroStatus Step(MacroContext ctx)
		{
			log._Ran.Add(name);
			return MacroStatus.Done;
		}
	}
}
namespace SharpSticks.InputAbstractions;

/// <summary>A step that goes on while the macro waits for it, and that has to know when the macro is stopped in the meantime.</summary>
public interface ICancellableRuntimeMacroAction : IRuntimeMacroAction
{
	/// <summary>On the frame loop, only between a <see cref="IRuntimeMacroAction.Step"/> that waits and the next one.</summary>
	void Cancel();
}
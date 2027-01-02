namespace SharpSticks.Profiles;

// What is in ModesMore.cs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		private IMacroAction ToPreviousLayer() => throw NotBuiltYet.Of("The step “Back to the mode before”");
		private IConfigurableRoute ToPreviousLayer(PreviousLayerDto control) => throw NotBuiltYet.Of("A button for the mode before");
		private Layer TakingOverNothing(Layer layer) => throw NotBuiltYet.Of("A mode that takes over nothing");

		/// <summary>What the whole profile says about its start, its pause and what runs with it.</summary>
		//TODO: each becomes a property of CompiledProfile. Until then, such a profile must not run without it.
		private void CheckModesMore()
		{
			if (_Document.StartsIn is not null)
			{
				throw NotBuiltYet.Of("A profile that starts in another mode");
			}

			if (_Document.PausedWhile is not null)
			{
				throw NotBuiltYet.Of("A profile that is paused while a button is on");
			}

			if (!_Document.Companions.OrEmpty().IsEmpty)
			{
				throw NotBuiltYet.Of("An extension that runs together with the profile");
			}
		}
	}
}

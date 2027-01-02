namespace SharpSticks.Profiles;

// Settings that are set once, see SharedSettingsDto.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		//TODO: find the value that counts for each setting, and give it to what needs it. Until then, a profile with its own must not run without them.
		private void CheckSharedSettings()
		{
			if (!_Document.Defaults.OrEmpty().IsEmpty || _Document.Layers.OrEmpty().Any(static layer => !layer.Defaults.OrEmpty().IsEmpty) || _Document.NamedSettings is { IsEmpty: false })
			{
				throw NotBuiltYet.Of("A default of a profile or a mode");
			}
		}
	}
}

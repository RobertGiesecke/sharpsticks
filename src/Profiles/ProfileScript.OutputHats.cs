namespace SharpSticks.Profiles;

// Hats as outputs, see OutputHatTargetDto.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private string OutputHat(string id, int hat, HatDirection direction)
		{
			var output = Output(id);
			return Shared(output, ScriptDevice.Hats, string.Create(Invariant, $"{output.Inner}.BindHat({hat}, HatDirection.{direction})"),
				NameOf(_Document.Outputs![id].HatNames, hat, direction));
		}

		/// <returns>The last argument of <c>DeclaredOutputDevices.Register</c>. Empty without hats.</returns>
		private static string HatCount(OutputDto output) => output.HatCount is > 0 and var count ? string.Create(Invariant, $", hatCount: {count}") : string.Empty;
	}
}

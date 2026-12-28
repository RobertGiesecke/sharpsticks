namespace SharpSticks.Profiles;

/// <summary>The code of a custom type refused its settings.</summary>
internal sealed class CustomTypeException(ICustomDto custom, string? setting, Exception cause)
	: ProfileException(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = "value.refused",
		Path = string.Empty,
		Message = $"'{custom.Type}' refuses its settings: {cause.Message}",
	})
{
	public ICustomDto Custom { get; } = custom;
	public string? Setting { get; } = setting;
	public Exception Cause { get; } = cause;
}

// Types written in C# outside the library.
public static partial class ProfileCompiler
{
	/// <summary>
	/// Makes the object just to have a look at it, to find out whether its code accepts the settings.
	/// Only for a profile without other errors.
	/// </summary>
	/// <exception cref="CustomTypeException">It doesn't, or one inside it doesn't.</exception>
	/// <exception cref="ProfileException">A device is not assigned.</exception>
	internal static object TryCreate(LoadedProfile profile, ICustomDto custom, CustomKinds customTypes)
	{
		var deviceIds = profile.Devices.Keys.Select(static (alias, index) => (alias, index))
			.ToDictionary(static device => device.alias, static device => device.index);
		return new Compiler(profile, deviceIds, customTypes).ToCustom(custom);
	}

	private sealed partial class Compiler : ICustomValueSource
	{
		public object ToCustom(ICustomDto custom)
		{
			if (customTypes.Find(custom.Type, custom.Package)?.Create is not { } create)
			{
				throw Unknown(custom);
			}

			var reader = new CustomReader(custom.Values, this);
			try
			{
				return create(reader);
			}
			catch (Exception exception) when (exception is not ProfileException)
			{
				throw new CustomTypeException(custom, reader.Current, exception);
			}
		}

		IAxisModifier ICustomValueSource.Modifier(ModifierDto modifier) => Modifier(modifier)!;
		IMacroAction ICustomValueSource.MacroAction(MacroActionDto action) => ToAction(action);

		// Like every axis inside a modifier: see AxisReading.InModifier.
		IAxisSource ICustomValueSource.AxisSource(AxisSourceDto source) =>
			source is DeviceAxisSourceDto ? ModifierAxis(source) : Source(source, hasRouteSettings: false);

		IButtonSource ICustomValueSource.ButtonSource(ButtonSourceDto source) => Source(source);
		ButtonTarget ICustomValueSource.ButtonTarget(ButtonTargetDto target) => Target(target);
		int ICustomValueSource.InputDevice(string alias) => DeviceId(alias);
		uint ICustomValueSource.OutputDevice(string id) => OutputId(id);

		// Only a name: whether the device has to be there is up to the type.
		string ICustomValueSource.InputDeviceName(string alias) =>
			DeviceMatching.FindIdentity(profile.Devices[alias], DeviceMatching.CurrentPlatform)?.ProductName
			?? throw NotAssigned(alias);
	}
}

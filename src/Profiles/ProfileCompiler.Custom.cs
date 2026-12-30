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
	/// Makes objects just to have a look at them, to find out whether their code accepts the settings. Only for a profile
	/// without other errors. One for all of them: it keeps the computed sources, which can read each other in a long row.
	/// </summary>
	internal sealed class Trial
	{
		private readonly Compiler _Compiler;

		public Trial(LoadedProfile profile, CustomKinds customTypes)
		{
			var deviceIds = profile.Devices.Keys.Select(static (alias, index) => (alias, index))
				.ToDictionary(static device => device.alias, static device => device.index);
			_Compiler = new(profile, deviceIds, customTypes);
		}

		/// <exception cref="CustomTypeException">Its code doesn't accept them, or that of one inside it doesn't.</exception>
		/// <exception cref="ProfileException">A device is not assigned.</exception>
		public object Create(ICustomDto custom) => _Compiler.ToCustomAlone(custom);
	}

	private sealed partial class Compiler : ICustomValueSource
	{
		/// <summary>For a look at one after the other, also after one that failed.</summary>
		public object ToCustomAlone(ICustomDto custom)
		{
			_ComputedPath.Clear();
			return ToCustom(custom);
		}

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

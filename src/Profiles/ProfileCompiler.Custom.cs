using System.Text.Json.Nodes;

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

		/// <summary>One of the values that an output shows. Throws whatever its code throws.</summary>
		public object Value(Func<CustomValue, object> read, JsonNode value) => _Compiler.ToShown(read, value);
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
			if (customTypes.Find(custom.Type, custom.Package) is not { Create: { } create, Schema: var schema })
			{
				// It may only be described so far, as long as its code is being built. Then whoever reads it isn't wrong.
				throw new ProfileException(new ProfileProblem
				{
					Severity = ProblemSeverity.Error, Code = "custom.unavailable", Path = string.Empty, Message = $"There is no code for '{custom.Type}' yet.",
				});
			}

			var reader = new CustomReader(custom.Values, this, schema);
			try
			{
				var made = create(reader);
				if (made is IFillDevices reads)
				{
					var ids = new HashSet<int>();
					reads.FillDevices(ids);
					_UsedDevices.UnionWith(deviceIds.Where(device => ids.Contains(device.Value)).Select(static device => device.Key));
				}

				return made;
			}
			catch (Exception exception) when (exception is not ProfileException)
			{
				throw new CustomTypeException(custom, reader.Current, exception);
			}
		}

		public object ToShown(Func<CustomValue, object> read, JsonNode value) => read(new(CustomValueJson.ToElement(value), this));

		private OutputRules ToOutput(ValueOutputDto output)
		{
			var read = customTypes.Find(output, CustomCategories.ValueOutput)?.ReadShown ?? throw Unknown(output);
			var target = (OutputTarget)ToCustom(output);
			_ValueOutputs.TryAdd(target, output.Id);
			return target.WithRules(output.Rules.OrEmpty().Select(rule =>
			{
				var when = rule.When is { } condition ? ToCondition(condition) : default;
				var axis = rule.Along is { } along ? Compared(along) : null;
				if (axis is null || rule.Zones.OrEmpty() is not { IsEmpty: false } zones)
				{
					return new AnyOutputRule(when, ToShown(read, rule.Value!), axis, axis is not null && rule.HighEnd is { } high ? ToShown(read, high) : null);
				}

				var shown = zones.Select(zone => new AnyOutputZone(zone.From, zone.To, ToShown(read, zone.Value), zone.FadeTo is { } to ? ToShown(read, to) : null)).ToImmutableArray();
				return new AnyOutputRule(when, shown[0].Value, axis) { Zones = shown };
			}));
		}

		public OutputRules Test(ValueOutputDto output, JsonNode value)
		{
			var read = customTypes.Find(output, CustomCategories.ValueOutput)?.ReadShown ?? throw Unknown(output);
			return ((OutputTarget)ToCustom(output)).WithRules([new(Layer.Main, ToShown(read, value))]);
		}

		private OutputCondition ToCondition(OutputConditionDto condition)
		{
			switch (condition)
			{
				case InputConditionDto input:
					return new(Source(input.Source));
				case LayerConditionDto mode:
					// It is found by its name, whatever else it has.
					return new(ProfileIds.IsMain(mode.Layer) ? Layer.Main : new Layer(mode.Layer));
				default:
					throw Unknown(condition);
			}
		}

		private readonly Dictionary<(Type Type, string? Name), object> _Connections = [];
		private readonly Dictionary<Connection, string> _ConnectionKeys = [];
		private StoredConnections? _StoredConnections = profile.Connections;

		object ICustomValueSource.Connection(Type type, string? name)
		{
			if (_Connections.TryGetValue((type, name), out var known))
			{
				return known;
			}

			if (customTypes.Find(type) is not { Create: { } create, Schema: var schema })
			{
				throw new FormatException($"'{type.Name}' is not a connection that this program has.");
			}

			_StoredConnections ??= ConnectionFile.Read();
			var stored = _StoredConnections.Find(schema.Type, schema.Package, name, profile.Document.Id);
			if (stored is null && name is not null)
			{
				throw new FormatException($"There is no connection '{name}' on this PC.");
			}

			// Without one, the defaults of its type count.
			var reader = new CustomReader(stored is null ? [] : ConnectionFile.WholeSettings(stored), this);
			object connection;
			try
			{
				connection = create(reader);
			}
			// Only the name of the setting: the text could have a secret in it.
			catch (Exception)
			{
				throw new FormatException($"The connection '{stored?.Name ?? schema.Label ?? schema.Type}' refuses its setting '{reader.Current}'.");
			}

			_Connections.Add((type, name), connection);
			_ConnectionKeys.TryAdd((Connection)connection, stored is null ? ConnectionKeys.OfDefault(schema.Type, schema.Package) : ConnectionKeys.Of(stored));
			return connection;
		}

		IAxisModifier ICustomValueSource.Modifier(ModifierDto modifier) => Modifier(modifier)!;
		IMacroAction ICustomValueSource.MacroAction(MacroActionDto action) => ToAction(action);

		// Like every axis inside a modifier: see AxisReading.InModifier.
		IAxisSource ICustomValueSource.AxisSource(AxisSourceDto source) => ModifierAxis(source);
		INumberSource ICustomValueSource.NumberSource(AxisSourceDto source) => Compared(source);

		IButtonSource ICustomValueSource.ButtonSource(ButtonSourceDto source) => Source(source);
		ButtonTarget ICustomValueSource.ButtonTarget(ButtonTargetDto target) => Target(target);

		// Whether its controls are read is up to the type, see IFillDevices. A light of the device needs none of them.
		InputDeviceRef ICustomValueSource.InputDevice(string alias) => deviceIds.TryGetValue(alias, out var id)
			? new(id) { Identity = DeviceMatching.FindIdentity(profile.Devices[alias], DeviceMatching.CurrentPlatform), Name = profile.Devices[alias].Name! }
			: throw NotAssigned(alias);
		uint ICustomValueSource.OutputDevice(string id) => OutputId(id);

		// Only a name: whether the device has to be there is up to the type.
		string ICustomValueSource.InputDeviceName(string alias) =>
			DeviceMatching.FindIdentity(profile.Devices[alias], DeviceMatching.CurrentPlatform)?.ProductName
			?? throw NotAssigned(alias);
	}
}

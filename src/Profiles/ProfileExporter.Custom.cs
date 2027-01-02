using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// Types written in C# outside the library.
public static partial class ProfileExporter
{
	private sealed partial class Exporter : ICustomValueTarget
	{
		private readonly SortedDictionary<string, PackageDto> _Packages = new(ProfileIds.Comparer);

		/// <summary>The types whose code is only in the script, so the profile can't run without it.</summary>
		private readonly SortedSet<string> _OwnCode = new(StringComparer.Ordinal);

		/// <summary>Devices that the script names only by their product name, so they have no id to use as a key.</summary>
		private int _NextNamedDevice = -1;

		private ImmutableArray<OriginNoteDto>? Notes()
		{
			ImmutableArray<OriginNoteDto> notes =
			[
				..source.Notes.OrEmpty(),
				.._OwnNotes,
				.._OwnCode.Select(static type => new OriginNoteDto { Code = "type.custom", Text = $"the code of '{type}'" }),
			];
			return notes.IsEmpty ? null : notes;
		}

		private ModifierDto CustomDefinition(IAxisModifier modifier)
		{
			if (KindOf(modifier, CustomCategories.Modifier) is not { } kind)
			{
				return new UnsupportedModifierDto { Description = Describe(modifier), Reason = CustomModifier };
			}

			return Values(kind, modifier) is { } values
				? new CustomModifierDto { Type = kind.Schema.Type, Package = kind.Schema.Package, Values = values }
				: new UnsupportedModifierDto { Description = Describe(modifier), Reason = NotWritten };
		}

		private MacroActionDto CustomAction(IMacroAction action)
		{
			if (KindOf(action, CustomCategories.MacroAction) is not { } kind)
			{
				return new UnsupportedActionDto { Description = Describe(action), Reason = Unsupported };
			}

			if (Values(kind, action) is not { } values)
			{
				return new UnsupportedActionDto { Description = Describe(action), Reason = NotWritten };
			}

			// The profile has to list every button it presses, also those that no setting names.
			var buttons = new HashSet<OutputButtonBinding>();
			action.FillOutputs(buttons);
			foreach (var button in buttons)
			{
				Output(button);
			}

			var targets = new HashSet<ButtonTarget>();
			action.FillTargets(targets);
			foreach (var hat in targets.OfType<OutputHatBinding>())
			{
				Output(hat);
			}

			return new CustomActionDto { Type = kind.Schema.Type, Package = kind.Schema.Package, Values = values };
		}

		private ButtonTargetDto CustomOutput(ButtonTarget target)
		{
			if (KindOf(target, CustomCategories.Output) is not { } kind)
			{
				return new UnsupportedButtonTargetDto { Description = Describe(target), Reason = Unsupported };
			}

			return Values(kind, target) is { } values
				? new CustomButtonTargetDto { Type = kind.Schema.Type, Package = kind.Schema.Package, Values = values }
				: new UnsupportedButtonTargetDto { Description = Describe(target), Reason = NotWritten };
		}

		/// <returns>Null if it can't be stored. There is a note about it then, because nothing in the profile has its place.</returns>
		private ValueOutputDto? ToValueOutput(OutputRules output)
		{
			if (KindOf(output.Of, CustomCategories.ValueOutput) is not { WriteShown: { } write } kind || Values(kind, output.Of) is not { } values)
			{
				return NotStored();
			}

			var id = UniqueId("o-" + Hash($"{kind.Schema.Type}|{values.ToJsonString()}"), _Ids);
			var rules = ImmutableArray.CreateBuilder<OutputRuleDto>();
			for (var index = 0; index < output.Count; index++)
			{
				JsonNode? value, highEnd;
				ImmutableArray<OutputZoneDto>? zones = null;
				try
				{
					var rule = output[index];
					if (!rule.Zones.IsDefaultOrEmpty)
					{
						(value, highEnd) = (null, null);
						zones = [..rule.Zones.Select(zone => new OutputZoneDto { From = zone.From, To = zone.To, Value = write(zone.Value, new(kind.Schema, this))!, FadeTo = zone.FadeTo is { } to ? write(to, new(kind.Schema, this)) : null })];
					}
					else
					{
						value = write(rule.Value, new(kind.Schema, this));
						highEnd = rule.HighEnd is { } high ? write(high, new(kind.Schema, this)) : null;
					}
				}
				catch (Exception)
				{
					// As with its settings, this is the code of somebody else.
					return NotStored();
				}

				var when = output[index].When.Value is null ? null : ToCondition(output[index].When);
				var along = output[index].Along is { } axis ? Source(axis) : null;
				rules.Add(new()
				{
					Id = UniqueId("w-" + Hash($"{id}|{(when is null ? null : JsonSerializer.Serialize(when, ProfileJsonContext.Default.OutputConditionDto))}"
						+ (along is null ? null : $"|{JsonSerializer.Serialize(along, ProfileJsonContext.Default.AxisSourceDto)}")), _Ids),
					When = when,
					Along = along,
					Value = value,
					HighEnd = highEnd,
					Zones = zones,
				});
			}

			return new() { Id = id, Name = DeclaredNames.Find(output), Type = kind.Schema.Type, Package = kind.Schema.Package, Values = values, Rules = rules.ToImmutable() };

			ValueOutputDto? NotStored()
			{
				_OwnNotes.Add(new() { Code = "output.not-exported", Text = $"what the output '{Describe(output.Of)}' shows" });
				return null;
			}
		}

		private OutputConditionDto ToCondition(OutputCondition condition) => condition switch
		{
			IButtonSource button => new InputConditionDto { Source = Condition(button) },
			Layer layer => new LayerConditionDto { Layer = LayerId(layer) },
		};

		/// <summary>A step that presses or releases a target of any kind. Those of the library have steps of their own.</summary>
		private MacroActionDto OutputStep(Macros.TargetAction step) => Target(step.Target) switch
		{
			CustomButtonTargetDto own when step.Down => new PressCustomDto { Type = own.Type, Package = own.Package, Values = own.Values },
			CustomButtonTargetDto own => new ReleaseCustomDto { Type = own.Type, Package = own.Package, Values = own.Values },
			OutputButtonTargetDto button when step.Down => new PressDto { Output = button.Output, Button = button.Button },
			OutputButtonTargetDto button => new ReleaseDto { Output = button.Output, Button = button.Button },
			KeyTargetDto key when step.Down => new PressKeyDto { Key = key.Key },
			KeyTargetDto key => new ReleaseKeyDto { Key = key.Key },
			MouseButtonTargetDto mouse when step.Down => new PressMouseButtonDto { Button = mouse.Button },
			MouseButtonTargetDto mouse => new ReleaseMouseButtonDto { Button = mouse.Button },
			ScrollTargetDto scroll when step.Down => new ScrollDto { Direction = scroll.Direction, Amount = scroll.Amount, Unit = scroll.Unit },
			UnsupportedButtonTargetDto unsupported => new UnsupportedActionDto { Description = unsupported.Description, Reason = unsupported.Reason },
			_ => new UnsupportedActionDto { Description = Describe(step), Reason = Unsupported },
		};

		private CustomKind? KindOf(object value, string category) =>
			(BuiltInSources.FindFor(value) ?? (source.CustomTypes ?? CustomKinds.Empty).FindFor(value)) is { Write: not null } kind && kind.Schema.Category == category ? kind : null;

		private JsonObject? Values(CustomKind kind, object value)
		{
			var writer = new CustomWriter(kind.Schema, this);
			try
			{
				kind.Write!(value, writer);
			}
			catch (Exception)
			{
				// The properties are the user's code and can throw anything. The placeholder says which type it was.
				return null;
			}

			if (kind.Schema.Package is not { } package)
			{
				if (BuiltInSources.Find(kind.Schema.Type) is null && BuiltInSharedSettings.Find(kind.Schema.Type) is null)
				{
					_OwnCode.Add(kind.Schema.Type);
				}

				return writer.Values;
			}

			if (kind.PackageVersion is not { } version)
			{
				return null;
			}

			_Packages.TryAdd(package, new() { Id = package, Version = version });
			return writer.Values;
		}

		/// <summary>The modifiers among the settings of a custom one.</summary>
		private ImmutableArray<IAxisModifier> CustomParts(IAxisModifier modifier)
		{
			if (KindOf(modifier, CustomCategories.Modifier) is not { } kind)
			{
				return [];
			}

			var parts = new PartsTarget();
			try
			{
				kind.Write!(modifier, new(kind.Schema, parts));
			}
			catch (Exception)
			{
				// It becomes a placeholder, which has no parts.
				return [];
			}

			return parts.Modifiers.ToImmutable();
		}

		JsonNode? ICustomValueTarget.Modifier(IAxisModifier modifier) =>
			JsonSerializer.SerializeToNode(Modifier(modifier), ProfileJsonContext.Default.ModifierDto);

		JsonNode? ICustomValueTarget.MacroAction(IMacroAction action) =>
			JsonSerializer.SerializeToNode(ToAction(action), ProfileJsonContext.Default.MacroActionDto);

		JsonNode? ICustomValueTarget.AxisSource(IAxisSource axisSource) =>
			JsonSerializer.SerializeToNode(Source(axisSource), ProfileJsonContext.Default.AxisSourceDto);

		JsonNode? ICustomValueTarget.NumberSource(INumberSource number) =>
			JsonSerializer.SerializeToNode(Source(number), ProfileJsonContext.Default.AxisSourceDto);

		JsonNode? ICustomValueTarget.ButtonSource(IButtonSource buttonSource) =>
			JsonSerializer.SerializeToNode(Source(buttonSource), ProfileJsonContext.Default.ButtonSourceDto);

		JsonNode? ICustomValueTarget.Expression(IButtonSource buttonSource) =>
			JsonSerializer.SerializeToNode(Tree(buttonSource), ProfileJsonContext.Default.ButtonSourceDto);

		JsonNode? ICustomValueTarget.ButtonTarget(ButtonTarget target) =>
			JsonSerializer.SerializeToNode(Target(target), ProfileJsonContext.Default.ButtonTargetDto);

		string ICustomValueTarget.InputDevice(int deviceId) => Device(deviceId).Alias;
		string ICustomValueTarget.OutputDevice(uint deviceId) => Output(deviceId);
		string ICustomValueTarget.Layer(string name) => LayerId(name);

		/// <summary>
		/// A profile has no settings of a connection, so it gets the default of the PC. What the code says otherwise is only named, without the values:
		/// one of them can be a secret.
		/// </summary>
		string? ICustomValueTarget.Connection(Connection connection)
		{
			if (KindOf(connection, CustomCategories.Connection) is not { } kind)
			{
				return null;
			}

			var writer = new CustomWriter(kind.Schema, this);
			string[] names;
			try
			{
				kind.Write!(connection, writer);
				names = [..writer.Values.Select(value => kind.Schema.Find(value.Key)?.Label ?? value.Key)];
			}
			catch (Exception)
			{
				// The properties are the user's code and can throw anything.
				names = ["its settings"];
			}

			var note = new OriginNoteDto { Code = "connection.not-exported", Text = $"what the connection '{kind.Schema.Label ?? kind.Schema.Type}' has: {string.Join(", ", names)}" };
			if (names.Length > 0 && !_OwnNotes.Contains(note))
			{
				_OwnNotes.Add(note);
			}

			return null;
		}

		string ICustomValueTarget.OutputDeviceById(string id)
		{
			foreach (var deviceId in DeclaredOutputDevices.Ids.Concat(source.ConnectedOutputs.OrEmpty().Select(static device => device.DeviceId)))
			{
				if (!_Outputs.ContainsKey(deviceId) && ProfileIds.Comparer.Equals(OutputId(deviceId, DeclaredControlNames.FindOutput(deviceId)), id))
				{
					return Output(deviceId);
				}
			}

			// One that nothing here knows is kept, so that the profile says so at its setting.
			return id;
		}

		string ICustomValueTarget.InputDeviceByName(string productName)
		{
			foreach (var known in _Devices.Values)
			{
				if (known.Dto.Identities?.Values.Any(identity => identity.ProductName == productName) == true)
				{
					return known.Alias;
				}
			}

			if (DeclaredInputDevices.FindId(productName) is { } declared)
			{
				return Device(declared).Alias;
			}

			foreach (var (deviceId, connected) in _Connected)
			{
				if (connected.ProductName == productName)
				{
					return Device(deviceId).Alias;
				}
			}

			var alias = UniqueId(Alias(productName, "device"), _DeviceAliases);
			_Devices.Add(_NextNamedDevice--, (alias, new DeviceDto
			{
				Name = productName,
				Identities = DeviceMatching.CurrentPlatform is { } platform
					? ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(platform, new() { ProductName = productName })
					: null,
			}, null));
			return alias;
		}

		/// <summary>Only looks for modifiers. What it returns is thrown away.</summary>
		private sealed class PartsTarget : ICustomValueTarget
		{
			public ImmutableArray<IAxisModifier>.Builder Modifiers { get; } = ImmutableArray.CreateBuilder<IAxisModifier>();

			public JsonNode? Modifier(IAxisModifier modifier)
			{
				Modifiers.Add(modifier);
				return null;
			}

			public JsonNode? MacroAction(IMacroAction action) => null;
			public JsonNode? AxisSource(IAxisSource source) => null;
			public JsonNode? ButtonSource(IButtonSource source) => null;
			public JsonNode? ButtonTarget(ButtonTarget target) => null;
			public string InputDevice(int deviceId) => string.Empty;
			public string InputDeviceByName(string productName) => string.Empty;
			public string OutputDevice(uint deviceId) => string.Empty;
			public string OutputDeviceById(string id) => string.Empty;
			public string Layer(string name) => string.Empty;
			public string? Connection(Connection connection) => null;
			public string SharedSettings(SharedSettings settings) => string.Empty;
		}
	}
}

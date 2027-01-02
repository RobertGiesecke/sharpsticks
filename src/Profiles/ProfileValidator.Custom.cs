using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace SharpSticks.Profiles;

// The settings of types written in C# outside the library, checked against their description.
public static partial class ProfileValidator
{
	internal const string UnknownPackage = "package.unknown";

	/// <summary>What the message about a package says before what needs it. Up to here it is the same at every place.</summary>
	internal const string IsMissing = " is missing.";

	/// <summary>Its package is there, or it is in none, but not the type.</summary>
	internal static bool IsUnknownType(ProfileProblem problem) => problem.Code is "modifier.custom.unknown" or "action.custom.unknown" or "source.custom.unknown" or "target.custom.unknown" or "output.custom.unknown" or "companion.custom.unknown";

	/// <summary>Whether all that is wrong is that the code of this package isn't here.</summary>
	internal static bool IsUnknownTypeOf(ProfileProblem problem, string package) => IsUnknownType(problem)
		&& (problem.Message.EndsWith(FromPackage(package), StringComparison.OrdinalIgnoreCase) || string.Equals(problem.Message, MissingCompanion(package), StringComparison.OrdinalIgnoreCase));

	/// <param name="extension">The package, or the type if it names none.</param>
	private static string MissingCompanion(string extension) => $"Needs the extension {extension}, which isn't on this PC. Its settings are kept.";

	private static string FromPackage(string package) => $" from the package '{package}'.";

	private sealed partial class Walker
	{
		/// <summary>Null in the browser as long as nobody has said what the PC has.</summary>
		private StoredConnections? Connections => field ??= profile.Connections ?? (OperatingSystem.IsBrowser() ? null : ConnectionFile.Read());

		public List<UsedConnection> UsedConnections { get; } = [];

		/// <summary>Those whose code is here too.</summary>
		private readonly List<(ICustomDto Custom, string Path)> _WithCode = [];

		private void CheckCustom(ICustomDto custom, string category, string path)
		{
			var kind = customTypes.Find(custom, category);
			if (kind is null && category == CustomCategories.Companion)
			{
				// A profile of somebody else runs without it, so it is no error. Nobody can know whether it is needed.
				Warning("companion.custom.unknown", path, MissingCompanion(custom.Package ?? custom.Type));
				return;
			}

			if (kind is null)
			{
				var (code, what, name) = category switch
				{
					CustomCategories.Modifier => ("modifier.custom.unknown", "custom modifier", "modifier"),
					CustomCategories.Source => ("source.custom.unknown", "computed source", "input"),
					CustomCategories.Output => ("target.custom.unknown", "custom output", "output"),
					CustomCategories.ValueOutput => ("output.custom.unknown", "custom output", "output"),
					_ => ("action.custom.unknown", "custom macro step", "step"),
				};

				// Without its package nothing of it can be there, so that is all there is to say.
				if (custom.Package is { } id && !_Document.Packages.OrEmpty().Any(package => ProfileIds.Comparer.Equals(package.Id, id)))
				{
					Error(UnknownPackage, $"{path}.package", $"The package '{id}'{IsMissing} This {name} needs it.");
				}
				else
				{
					Error(code, path, custom.Package is null
						? $"This needs the {what} '{custom.Type}'."
						: $"This needs the {what} '{custom.Type}'{FromPackage(custom.Package)}");
				}

				return;
			}

			if (kind.Create is not null)
			{
				_WithCode.Add((custom, path));
			}

			CheckValues(kind.Schema, custom.Values, $"{path}.{custom.ValuesName}");
		}

		private void CheckValues(CustomSchema schema, JsonObject stored, string path)
		{
			var values = CustomValueJson.ToElement(stored);
			foreach (var value in values.EnumerateObject())
			{
				if (schema.Find(value.Name) is null)
				{
					// Leaving it out would do something else than the file says.
					Error("value.unknown", $"{path}.{value.Name}", $"'{schema.Type}' has no setting '{value.Name}'.");
				}
			}

			foreach (var setting in schema.Properties.OrEmpty())
			{
				var settingPath = $"{path}.{setting.Name}";
				if (setting.Value == CustomValueKinds.Connection)
				{
					CheckConnection(schema, setting, values.TryGetProperty(setting.Name, out var name) ? name : default, settingPath);
				}
				else if (values.TryGetProperty(setting.Name, out var value))
				{
					CheckSetting(schema, setting, value, values, settingPath);
				}
				else if (setting.Required)
				{
					Error("value.missing", settingPath, $"'{schema.Type}' needs a value for '{setting.Name}'.");
				}
			}
		}

		/// <param name="schema">The type that uses it.</param>
		/// <param name="setting">Its setting for the connection.</param>
		/// <param name="stored">Undefined if the profile names none.</param>
		/// <param name="path">Of the setting.</param>
		private void CheckConnection(CustomSchema schema, CustomSettingSchema setting, JsonElement stored, string path)
		{
			string? name = null;
			if (stored.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) && (name = TextOf(stored, path)) is null
			    || customTypes.FindConnection(schema, setting)?.Schema is not { } shared)
			{
				return;
			}

			UsedConnections.Add(new(shared.Type, shared.Package, name));
			if (Connections is not { } connections)
			{
				return;
			}

			var found = connections.Find(shared.Type, shared.Package, name, _Document.Id);
			if (found is null && name is not null)
			{
				// Another one could lead to the wrong place without a word.
				Error("connection.missing", path, $"There is no connection '{name}' on this PC.");
				return;
			}

			foreach (var needed in shared.Properties.OrEmpty())
			{
				if (needed is { Required: true, DefaultJson: null } && found?.Settings?.ContainsKey(needed.Name) != true && found?.Secrets?.ContainsKey(needed.Name) != true)
				{
					Error("connection.value", path, $"'{shared.Type}' needs a value for '{needed.Name}'.");
				}
			}
		}

		private void CheckSetting(CustomSchema schema, CustomSettingSchema setting, JsonElement value, JsonElement all, string path)
		{
			if (value.ValueKind == JsonValueKind.Null)
			{
				if (!setting.Nullable)
				{
					Error("value.missing", path, "This needs a value.");
				}

				return;
			}

			if (!setting.List)
			{
				CheckCustomValue(schema, setting, value, all, path);
				return;
			}

			if (value.ValueKind != JsonValueKind.Array)
			{
				Error("value.type", path, "This needs a list.");
				return;
			}

			var index = 0;
			foreach (var item in value.EnumerateArray())
			{
				var itemPath = $"{path}[{index++}]";
				if (item.ValueKind == JsonValueKind.Null)
				{
					Error("value.missing", itemPath, "This needs a value.");
				}
				else
				{
					CheckCustomValue(schema, setting, item, all, itemPath);
				}
			}
		}

		private void CheckCustomValue(CustomSchema schema, CustomSettingSchema setting, JsonElement value, JsonElement all, string path)
		{
			switch (setting.Value)
			{
				case CustomValueKinds.Ratio:
				case CustomValueKinds.AxisPosition:
				case CustomValueKinds.Exponent:
				case CustomValueKinds.Factor:
				case CustomValueKinds.MouseCounts:
				case CustomValueKinds.PerSecond:
				case CustomValueKinds.Number:
				case CustomValueKinds.Integer:
					CheckCustomNumber(setting, value, path);
					break;
				case CustomValueKinds.Duration:
					// TimeSpan throws far above this, and no setting needs more than a day.
					const double day = 24 * 60 * 60 * 1000;
					CheckCustomNumber(setting with { Min = Math.Max(setting.Min ?? -day, -day), Max = Math.Min(setting.Max ?? day, day) },
						value, path);
					break;
				case CustomValueKinds.ButtonNumber:
					if (CheckCustomNumber(setting, value, path) is { } button)
					{
						CheckCustomButton(schema, setting, (int)button, all, path);
					}

					break;
				case CustomValueKinds.Boolean:
					if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
					{
						Error("value.type", path, "This needs true or false.");
					}

					break;
				case CustomValueKinds.Text:
					TextOf(value, path);
					break;
				case CustomValueKinds.Enum:
					if (TextOf(value, path) is { } option && !setting.Options.OrEmpty().Contains(option))
					{
						Error("value.option", path, $"There is no choice '{option}'. Use {string.Join(", ", setting.Options.OrEmpty())}.");
					}

					break;
				case CustomValueKinds.InputDevice:
					if (TextOf(value, path) is { } alias)
					{
						CheckDevice(alias, path);
					}

					break;
				case CustomValueKinds.OutputDevice:
					if (TextOf(value, path) is { } output)
					{
						CheckOutput(output, path);
					}

					break;
				case CustomValueKinds.SharedSettings:
					if (TextOf(value, path) is { } settings && customTypes.FindSharedSettings(schema, setting)?.Schema is { } shared)
					{
						CheckNamed(settings, shared.Type, path, shared.Package);
					}

					break;
				case CustomValueKinds.Layer:
					if (TextOf(value, path) is { } layer)
					{
						CheckLayer(layer, path);
					}

					break;
				case CustomValueKinds.Process:
					if (TextOf(value, path) is { } program)
					{
						CheckProgram(program, path);
					}

					break;
				case CustomValueKinds.Key:
					Parse(value, ProfileJsonContext.Default.Key, path, out _);
					break;
				case CustomValueKinds.MouseButton:
					Parse(value, ProfileJsonContext.Default.MouseButton, path, out _);
					break;
				case CustomValueKinds.Modifier:
					if (Parse(value, ProfileJsonContext.Default.ModifierDto, path, out var modifier))
					{
						CheckModifier(modifier, path);
						CheckAccepts(setting, KindOf(modifier, new(ProfileIds.Comparer)), path);
					}

					break;
				case CustomValueKinds.MacroAction:
					if (Parse(value, ProfileJsonContext.Default.MacroActionDto, path, out var action))
					{
						CheckAction(action, path);
					}

					break;
				case CustomValueKinds.ValueSource:
					if (Parse(value, ProfileJsonContext.Default.AxisSourceDto, path, out var number))
					{
						CheckValue(number, path);
					}

					break;
				case CustomValueKinds.AxisSource:
					if (Parse(value, ProfileJsonContext.Default.AxisSourceDto, path, out var axis))
					{
						CheckSource(axis, path);
						CheckReading(axis, false, path, "setting");
						CheckAccepts(setting, DiscriminatorOf(value), path);
						if (setting.MouseMode is { } mode && axis is MouseAxisSourceDto mouse && (mouse.Mode ?? MouseAxisMode.VirtualStick) != mode)
						{
							Error("value.kind", $"{path}.mode", mode == MouseAxisMode.Delta
								? "This needs the movement of the mouse, not a stick position."
								: "This needs a stick position, not the movement of the mouse.");
						}
					}

					break;
				case CustomValueKinds.ButtonSource:
					if (Parse(value, ProfileJsonContext.Default.ButtonSourceDto, path, out var source))
					{
						if (schema is { Type: BuiltInSources.Expression, Package: null })
						{
							CheckCondition(source, path);
							break;
						}

						CheckSource(source, path);
						CheckAccepts(setting, DiscriminatorOf(value), path);
					}

					break;
				case CustomValueKinds.Parts:
					CheckParts(schema, setting, value, path);
					break;
				case CustomValueKinds.ButtonTarget:
					if (Parse(value, ProfileJsonContext.Default.ButtonTargetDto, path, out var target))
					{
						CheckTarget(target, path);
						CheckAccepts(setting, DiscriminatorOf(value), path);
					}

					break;

				// Anything else is from a newer library than this one. Its own program checks it.
			}
		}

		private string? TextOf(JsonElement value, string path)
		{
			if (value.ValueKind == JsonValueKind.String)
			{
				return value.GetString();
			}

			Error("value.type", path, "This needs a text.");
			return null;
		}

		private double? CheckCustomNumber(CustomSettingSchema setting, JsonElement value, string path)
		{
			if (value.ValueKind != JsonValueKind.Number)
			{
				Error("value.type", path, "This needs a number.");
				return null;
			}

			var number = value.GetDouble();
			if (!double.IsFinite(number))
			{
				Error("value.finite", path, "This is not a usable number.");
				return null;
			}

			if (number < setting.Min || number > setting.Max)
			{
				Error("value.range", path, (setting.Min, setting.Max) switch
				{
					({ } min, { } max) => $"{Text(number)} is not between {Text(min)} and {Text(max)}.",
					({ } min, null) => $"{Text(number)} is below {Text(min)}.",
					var (_, max) => $"{Text(number)} is above {Text(max ?? 0)}.",
				});
				return null;
			}

			if (number <= setting.MinExclusive)
			{
				Error("value.range", path, $"{Text(number)} is not above {Text(setting.MinExclusive.Value)}.");
				return null;
			}

			// An unsigned number goes higher, and has a minimum in its description.
			if (setting.Integer && !value.TryGetInt32(out _) && !(setting.Max > int.MaxValue && value.TryGetUInt32(out _)))
			{
				Error("value.type", path, "This needs a whole number.");
				return null;
			}

			if (setting.Choices is { IsDefaultOrEmpty: false } choices && !choices.Contains(number))
			{
				const int most = 12;
				Error("value.option", path, $"{Text(number)} is not one of the choices. Use {string.Join(", ", choices.Take(most).Select(static choice => Text(choice)))}{(choices.Length > most ? " …" : null)}.");
				return null;
			}

			return number;
		}

		private void CheckCustomButton(CustomSchema schema, CustomSettingSchema setting, int button, JsonElement all, string path)
		{
			if (setting.Device is not { } deviceSetting
			    || !all.TryGetProperty(deviceSetting, out var device)
			    || device.ValueKind != JsonValueKind.String)
			{
				return;
			}

			// An unknown device is already reported at its own setting.
			var id = device.GetString()!;
			if (schema.Find(deviceSetting)?.Value == CustomValueKinds.OutputDevice)
			{
				if (_Outputs.TryGetValue(id, out var output) && output.ButtonCount is >= 0 and var buttons && button > buttons)
				{
					Error("output.button", path, $"'{output.Name ?? id}' has {Only(buttons, "button")}.");
				}
			}
			else if (profile.Devices.TryGetValue(id, out var input) && Identity(input)?.ButtonCount is { } count && button > count)
			{
				Warning("button.missing", path, $"'{input.Name ?? id}' has {Only(count, "button")} on this system.");
			}
		}

		private void CheckAccepts(CustomSettingSchema setting, string? kind, string path)
		{
			// Something that is no more than a placeholder, or refers to nothing, is reported as that.
			if (kind is not (null or UnsupportedKind.Discriminator) && !setting.Accepts.IsDefaultOrEmpty && !setting.Accepts.Contains(kind))
			{
				Error("value.kind", path, $"'{kind}' doesn't work here, only {string.Join(" or ", setting.Accepts)}.");
			}
		}

		private static string? DiscriminatorOf(JsonElement value) =>
			value.TryGetProperty(ProfileJson.Discriminator, out var kind) ? kind.GetString() : null;

		/// <summary>The kind of the modifier itself, or of the one that a reference leads to.</summary>
		private string? KindOf(ModifierDto? modifier, HashSet<string> visited) => modifier switch
		{
			CurveReferenceDto reference => visited.Add(reference.Curve) ? KindOf(_Curves.GetValueOrDefault(reference.Curve), visited) : null,
			null => null,
			_ => DiscriminatorOf(JsonSerializer.SerializeToElement(modifier, ProfileJsonContext.Default.ModifierDto)),
		};

		private bool Parse<T>(JsonElement value, JsonTypeInfo<T> type, string path, [NotNullWhen(true)] out T? result)
		{
			try
			{
				result = CustomValueJson.Read(value, type)!;
				return true;
			}
			catch (JsonException exception)
			{
				Error("value.type", Join(path, exception.Path?.TrimStart('$', '.')), exception.Message);
			}
			catch (ProfileException exception)
			{
				foreach (var problem in exception.Problems)
				{
					Error(problem.Code, Join(path, problem.Path), problem.Message);
				}
			}

			result = default;
			return false;

			static string Join(string path, string? inner) =>
				string.IsNullOrEmpty(inner) ? path : inner[0] == '[' ? path + inner : $"{path}.{inner}";
		}

		/// <summary>The modifiers among the settings. Leaves out what can't be read, which is reported elsewhere.</summary>
		private IEnumerable<ModifierDto> ModifiersIn(ICustomDto custom)
		{
			if (customTypes.Find(custom.Type, custom.Package) is not { } kind)
			{
				yield break;
			}

			var values = CustomValueJson.ToElement(custom.Values);
			foreach (var setting in kind.Schema.Properties.OrEmpty())
			{
				if (setting.Value is not (CustomValueKinds.Modifier or CustomValueKinds.MacroAction)
				    || !values.TryGetProperty(setting.Name, out var value))
				{
					continue;
				}

				foreach (var item in value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value])
				{
					if (setting.Value == CustomValueKinds.Modifier)
					{
						if (TryRead(item, ProfileJsonContext.Default.ModifierDto) is { } modifier)
						{
							yield return modifier;
						}
					}
					else if (TryRead(item, ProfileJsonContext.Default.MacroActionDto) is CustomActionDto action)
					{
						foreach (var modifier in ModifiersIn(action))
						{
							yield return modifier;
						}
					}
				}
			}

			static T? TryRead<T>(JsonElement value, JsonTypeInfo<T> type) where T : class
			{
				try
				{
					return CustomValueJson.Read(value, type);
				}
				catch (Exception exception) when (exception is JsonException or ProfileException)
				{
					return null;
				}
			}
		}

		/// <summary>
		/// Lets the code itself have a look, because a property can refuse what its description allows.
		/// Only if everything else is right: the parts it is made of have to work first.
		/// </summary>
		private void CheckCustomCode()
		{
			if (_WithCode.Count == 0 || _Problems.Any(static problem => problem.Severity == ProblemSeverity.Error))
			{
				return;
			}

			var trial = new ProfileCompiler.Trial(profile, customTypes);
			foreach (var (custom, path) in _WithCode)
			{
				try
				{
					var made = trial.Create(custom);
					if (made is IMacroAction action)
					{
						CheckPressedOutputs(custom, action, path);
					}

					AddOutside(custom, made);
				}
				catch (CustomTypeException exception)
				{
					// One inside this one has its own entry in the list.
					if (ReferenceEquals(exception.Custom, custom))
					{
						Error("value.refused", exception.Setting is { } setting ? $"{path}.{custom.ValuesName}.{setting}" : path,
							$"'{custom.Type}' refuses this: {exception.Cause.Message}");
					}
				}
				catch (ProfileException)
				{
					// A device that isn't assigned. The profile can still be edited, and running it reports this.
				}
			}

			CheckValueOutputCode(trial);
			CheckOutside();
		}

		/// <summary>A macro step can press buttons that none of its settings names.</summary>
		private void CheckPressedOutputs(ICustomDto custom, IMacroAction action, string path)
		{
			var buttons = new HashSet<OutputButtonBinding>();
			action.FillOutputs(buttons);
			var targets = new HashSet<ButtonTarget>();
			action.FillTargets(targets);
			buttons.UnionWith(targets.OfType<OutputButtonBinding>());
			foreach (var hat in targets.OfType<OutputHatBinding>().DistinctBy(static hat => (hat.OutputDeviceId, hat.HatNumber)))
			{
				if (_Outputs.Values.FirstOrDefault(output => output.DeviceId == hat.OutputDeviceId) is not { } output)
				{
					Error("output.unknown", path, $"'{custom.Type}' pushes a hat of output device {hat.OutputDeviceId}, which the profile doesn't have.");
				}
				else if (hat.HatNumber is < 1 or > OutputHatTargetDto.MaxHats || output.HatCount is >= 0 and var count && hat.HatNumber > count)
				{
					Error("output.hat", path, $"'{custom.Type}' pushes hat {hat.HatNumber}, which '{output.Name ?? $"output device {output.DeviceId}"}' doesn't have.");
				}
			}

			foreach (var button in buttons)
			{
				if (_Outputs.Values.FirstOrDefault(output => output.DeviceId == button.OutputDeviceId) is not { } output)
				{
					Error("output.unknown", path,
						$"'{custom.Type}' presses a button of output device {button.OutputDeviceId}, which the profile doesn't have.");
				}
				else if (output.ButtonCount is not < 0 && (button.ButtonNumber < 1 || button.ButtonNumber > output.ButtonCount))
				{
					Error("output.button", path,
						$"'{custom.Type}' presses button {button.ButtonNumber}, which '{output.Name ?? $"output device {output.DeviceId}"}' doesn't have.");
				}
			}
		}
	}
}

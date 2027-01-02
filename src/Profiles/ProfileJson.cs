using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Reads and writes profiles and device files.</summary>
public static class ProfileJson
{
	internal const string Discriminator = "kind";

	/// <exception cref="ProfileException">The text is not a profile this version can read.</exception>
	public static ProfileDocument Parse(string json)
	{
		// Only a profile with a library can have removed something, and only that is written as null.
		var canHaveRemoved = json.Contains("\"deviceFile\"", StringComparison.Ordinal);
		var removed = canHaveRemoved || json.Contains($"\"{DirectSources.Kind}\"", StringComparison.Ordinal) ? Prepare(ref json, canHaveRemoved) : null;
		var document = Read(json, ProfileJsonContext.Default.ProfileDocument, "profile");
		return removed is null ? document : DeviceThings.WithRemoved(document, removed);
	}

	/// <summary>Takes out what the types have no place for.</summary>
	private static Dictionary<string, ImmutableSortedSet<string>>? Prepare(ref string json, bool canHaveRemoved)
	{
		try
		{
			if (JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }) is not JsonObject root)
			{
				return null;
			}

			var removed = canHaveRemoved ? DeviceThings.TakeRemoved(root) : null;
			if (DirectSources.Lift(root) || removed is { Count: > 0 })
			{
				json = root.ToJsonString();
			}

			return removed is { Count: > 0 } ? removed : null;
		}
		catch (JsonException)
		{
			// Reading it says what is wrong.
			return null;
		}
	}

	/// <exception cref="ProfileException">The text is not a device file this version can read.</exception>
	public static DeviceFileDocument ParseDevices(string json)
	{
		var document = Read(json, ProfileJsonContext.Default.DeviceFileDocument, "device file");
		return document.FileKind == DeviceFileDocument.DevicesFileKind
			? document
			: throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "format.file-kind",
				Path = "fileKind",
				Message = $"A device file needs \"fileKind\": \"{DeviceFileDocument.DevicesFileKind}\".",
			});
	}

	public static string Write(ProfileDocument document)
	{
		document = Stored(document);
		return DeviceThings.HasRemoved(document) || DirectSources.IsIn(document)
			? ToNode(document, null).ToJsonString(ProfileJsonContext.Default.Options)
			: JsonSerializer.Serialize(document, ProfileJsonContext.Default.ProfileDocument);
	}

	private static ProfileDocument Stored(ProfileDocument document) => FollowedDevices.Stored(document) with
	{
		FormatVersion = FormatGaps.IsIn(document) ? ProfileDocument.GapsFormatVersion
			: document.Routes.OrEmpty().Any(static route => route is SplitAxisRouteDto) ? ProfileDocument.SplitFormatVersion
			: Smoothings.IsIn(document) ? ProfileDocument.SmoothingFormatVersion
			: document.Computed?.Values.Any(BuiltInSources.IsAxis) == true ? ProfileDocument.ValueAxisFormatVersion
			: document.Computed?.Values.Any(static source => source is { Type: BuiltInSources.ValueZone, Package: null } or { IsListed: not null }) == true ? ProfileDocument.ValueZoneFormatVersion
			: Expressions.HasRange(document) ? ProfileDocument.RangeFormatVersion
			: document.ValueOutputs.OrEmpty().Any(static output => output.Rules.OrEmpty().Any(static rule => rule.Zones is not null)) ? ProfileDocument.RuleZoneFormatVersion
			: Expressions.IsIn(document) ? ProfileDocument.ExpressionFormatVersion
			: document.ValueOutputs.OrEmpty().Any(static output => output.Rules.OrEmpty().Any(static rule => rule.Along is not null)) ? ProfileDocument.AxisRuleFormatVersion
			: document.ReadBack.OrEmpty().Any(static mark => mark is ReadBackOutsideDto) ? ProfileDocument.OutsideMarkFormatVersion
			: !document.ValueOutputs.OrEmpty().IsEmpty ? ProfileDocument.ValueOutputFormatVersion
			: CustomOutputUses.IsIn(document) ? ProfileDocument.OutputFormatVersion
			: ModifierChains.IsIn(document) ? ProfileDocument.ChainFormatVersion
			: document.Routes.OrEmpty().OfType<ZonesRouteDto>().Any(static route => route.Zones.OrEmpty().Any(static zone => zone.Target is null || zone.State is not null))
				? ProfileDocument.ZoneFormatVersion
			: ProfileDocument.CurrentFormatVersion,
	};

	/// <summary>The profile as it is written, for whoever compares or changes parts of it. <see cref="Parse"/> reads its text again.</summary>
	/// <param name="removed">Stands for what the profile has removed from a device of the library. Null for null.</param>
	internal static JsonObject ToNode(ProfileDocument document, string? removed)
	{
		document = Stored(document);
		var root = JsonSerializer.SerializeToNode(document, ProfileJsonContext.Default.ProfileDocument)!.AsObject();
		if (DeviceThings.HasRemoved(document))
		{
			DeviceThings.PutRemoved(root, document.Devices!, removed);
		}

		if (DirectSources.IsIn(document) && DirectSources.Lower(root))
		{
			root["formatVersion"] = Math.Max(ProfileDocument.DirectSourceFormatVersion, document.FormatVersion);
		}

		return root;
	}

	/// <exception cref="ProfileException">The text doesn't say how a profile starts.</exception>
	public static ActivationDto? ParseActivation(string json)
	{
		try
		{
			return JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ActivationDto);
		}
		catch (JsonException exception)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "activation.unreadable", Path = "activation", Message = exception.Message,
			});
		}
	}

	public static string Write(ActivationDto activation) => JsonSerializer.Serialize(activation, ProfileJsonContext.Default.ActivationDto);

	/// <exception cref="ProfileException">The text is no settings file.</exception>
	public static AppSettingsDocument ParseSettings(string json)
	{
		try
		{
			return JsonSerializer.Deserialize(json, ProfileJsonContext.Default.AppSettingsDocument)
			       ?? throw new JsonException("The settings are empty.");
		}
		catch (JsonException exception)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "settings.unreadable", Path = string.Empty, Message = exception.Message,
			});
		}
	}

	public static string Write(AppSettingsDocument document) =>
		JsonSerializer.Serialize(document, ProfileJsonContext.Default.AppSettingsDocument);

	public static string Write(DeviceFileDocument document) =>
		JsonSerializer.Serialize(FormatGaps.HasEnds(document.Devices) ? document with { FormatVersion = ProfileDocument.GapsFormatVersion } : document, ProfileJsonContext.Default.DeviceFileDocument);

	private static T Read<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, string what)
	{
		try
		{
			// The version decides whether the rest can be understood at all, so it comes first.
			using (var document = JsonDocument.Parse(json))
			{
				CheckVersion(document.RootElement, what);
				CheckNulls(document.RootElement, string.Empty);
			}

			return OrJsonException(() => JsonSerializer.Deserialize(json, typeInfo))
			       ?? throw new JsonException($"The {what} is empty.");
		}
		catch (JsonException exception)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "format.json",
				Path = exception.Path is { } path ? path.TrimStart('$', '.') : string.Empty,
				Message = exception.Path == $"$.{ProfileExport.PicturesKey}"
					? "This file was exported with its pictures. Import it in the editor instead of copying it here."
					: exception.Message,
			});
		}
		catch (NotSupportedException exception)
		{
			// Nothing says of which kind a part of it is, such as a route. Only a file from elsewhere is like that.
			throw new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "format.json", Path = string.Empty, Message = exception.Message });
		}
	}

	/// <summary>The serializer throws another exception for a part without its kind, and says only in the text where it is.</summary>
	/// <exception cref="JsonException">The text or the element is not a <typeparamref name="T"/>.</exception>
	internal static T? OrJsonException<T>(Func<T?> read)
	{
		try
		{
			return read();
		}
		catch (NotSupportedException exception)
		{
			const string start = "Path: ";
			var from = exception.Message.IndexOf(start, StringComparison.Ordinal);
			var path = from < 0 ? null : exception.Message[(from + start.Length)..].Split(" | ")[0];
			throw new JsonException($"There is something without \"{Discriminator}\", so nothing says what it is.", path, null, null, exception);
		}
	}

	/// <summary>
	/// The serializer lets null into lists and maps, whatever their type says. It is never written, so
	/// it is refused everywhere except in data that only the editor or a custom type knows.
	/// </summary>
	internal static void CheckNulls(JsonElement element, string path)
	{
		switch (element.ValueKind)
		{
			case JsonValueKind.Null:
				throw new ProfileException(new ProfileProblem
				{
					Severity = ProblemSeverity.Error,
					Code = "format.null",
					Path = path,
					Message = "There is null instead of a value. Leave the entry out instead.",
				});
			case JsonValueKind.Array:
				var index = 0;
				foreach (var item in element.EnumerateArray())
				{
					CheckNulls(item, $"{path}[{index++}]");
				}

				break;
			case JsonValueKind.Object:
				foreach (var property in element.EnumerateObject().Where(static property => property.Name is not ("ui" or "values")))
				{
					if (property.Name == "settings" && (path.StartsWith("computed.", StringComparison.Ordinal) || path.StartsWith("companions[", StringComparison.Ordinal)))
					{
						continue;
					}

					CheckNulls(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}");
				}

				break;
		}
	}

	private static void CheckVersion(JsonElement root, string what)
	{
		var version = root.ValueKind == JsonValueKind.Object
		              && root.TryGetProperty("formatVersion", out var element)
		              && element.ValueKind == JsonValueKind.Number
		              && element.TryGetInt32(out var number)
			? number
			: 0;
		var message = version switch
		{
			< 1 => $"This is not a SharpSticks {what}: \"formatVersion\" is missing.",
			> ProfileDocument.NewestFormatVersion =>
				$"This {what} was written by a newer SharpSticks (format {version}). Update SharpSticks to open it.",
			_ => null,
		};
		if (message is not null)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "format.version",
				// Without a version there is no such place: it is something else than a profile.
				Path = version < 1 ? string.Empty : "formatVersion",
				Message = message,
			});
		}
	}
}

/// <summary>Steps of a macro outside of a profile, in the form that they have in one.</summary>
public static class MacroActionJson
{
	public static JsonElement ToElement(ImmutableArray<MacroActionDto> actions) =>
		JsonSerializer.SerializeToElement(actions, ProfileJsonContext.Default.ImmutableArrayMacroActionDto);

	public static ImmutableArray<MacroActionDto> Parse(JsonElement actions) =>
		actions.Deserialize(ProfileJsonContext.Default.ImmutableArrayMacroActionDto);
}

// Metadata mode: the fast path can't read, and ignores polymorphism settings added by converters.
[JsonSourceGenerationOptions(
	WriteIndented = true,
	NewLine = "\n",
	GenerationMode = JsonSourceGenerationMode.Metadata,
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
	AllowOutOfOrderMetadataProperties = true,
	AllowDuplicateProperties = false,
	RespectNullableAnnotations = true,
	Converters =
	[
		typeof(KeyJsonConverter),
		typeof(MouseButtonJsonConverter),
		typeof(CamelCaseEnumConverter<Axis>),
		typeof(CamelCaseEnumConverter<AxisBase>),
		typeof(CamelCaseEnumConverter<AxisMode>),
		typeof(CamelCaseEnumConverter<AxisZoneTriggerMode>),
		typeof(CamelCaseEnumConverter<BlockedAxisBehavior>),
		typeof(CamelCaseEnumConverter<CombinationKind>),
		typeof(CamelCaseEnumConverter<CompareSign>),
		typeof(CamelCaseEnumConverter<DeviceGroupKind>),
		typeof(CamelCaseEnumConverter<DeviceOrigin>),
		typeof(CamelCaseEnumConverter<FineAxisOverflow>),
		typeof(CamelCaseEnumConverter<GroupShownAs>),
		typeof(CamelCaseEnumConverter<HatDirection>),
		typeof(CamelCaseEnumConverter<MacroReentry>),
		typeof(CamelCaseEnumConverter<MacroRepeatKind>),
		typeof(CamelCaseEnumConverter<MergeMode>),
		typeof(CamelCaseEnumConverter<MouseAxis>),
		typeof(CamelCaseEnumConverter<MouseAxisMode>),
		typeof(CamelCaseEnumConverter<MouseDirection>),
		typeof(CamelCaseEnumConverter<MouseScrollUnit>),
		typeof(CamelCaseEnumConverter<NeutralKind>),
		typeof(CamelCaseEnumConverter<OutputMouseButton>),
		typeof(CamelCaseEnumConverter<PressHow>),
		typeof(CamelCaseEnumConverter<ProcessConditionKind>),
		typeof(CamelCaseEnumConverter<ScrollAxis>),
		typeof(CamelCaseEnumConverter<ScrollDirection>),
		typeof(CamelCaseEnumConverter<SplitTravel>),
		typeof(CamelCaseEnumConverter<UnfocusedBehavior>),
		typeof(CamelCaseEnumConverter<WhenButtonPressedStateful>),
		typeof(CamelCaseEnumConverter<ComesFrom>),
	])]
[JsonSerializable(typeof(ProfileDocument))]
[JsonSerializable(typeof(DeviceFileDocument))]
[JsonSerializable(typeof(AppSettingsDocument))]
[JsonSerializable(typeof(ActivationDto))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(ImmutableArray<MacroActionDto>))]
[JsonSerializable(typeof(GridQuestion))]
[JsonSerializable(typeof(GridAnswer))]
[JsonSerializable(typeof(ImmutableSortedDictionary<string, DeviceDescription>))]
internal sealed partial class ProfileJsonContext : JsonSerializerContext;

internal sealed class CamelCaseEnumConverter<TEnum>()
	: JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
	where TEnum : struct, Enum;

/// <summary>A key by its <see cref="NamedKey"/> name, or <c>{ "page": 7, "usage": 4 }</c> without one.</summary>
internal sealed class KeyJsonConverter : JsonConverter<Key>
{
	public override Key Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		if (reader.TokenType == JsonTokenType.String)
		{
			var name = reader.GetString()!;
			return ByName.TryGetValue(name, out var key) ? key : throw new JsonException($"There is no key named '{name}'.");
		}

		if (reader.TokenType != JsonTokenType.StartObject)
		{
			throw new JsonException("A key is a name, or an object with page and usage.");
		}

		int? page = null, usage = null;
		while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
		{
			var property = reader.GetString();
			reader.Read();
			if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var value) || value is < 0 or > 0xFFFF)
			{
				throw new JsonException("Page and usage of a key are numbers from 0 to 65535.");
			}

			switch (property)
			{
				case "page": page = value; break;
				case "usage": usage = value; break;
				default: throw new JsonException($"A key has no property '{property}'.");
			}
		}

		return (page, usage) switch
		{
			(Key.KeyboardUsagePage, { } u) => Key.FromKeyboard(u),
			(Key.ConsumerUsagePage, { } u) => Key.FromConsumer(u),
			(_, null) or (null, _) => throw new JsonException("A key without a name needs page and usage."),
			_ => throw new JsonException($"Keys are on page {Key.KeyboardUsagePage} or {Key.ConsumerUsagePage}, not {page}."),
		};
	}

	public override void Write(Utf8JsonWriter writer, Key value, JsonSerializerOptions options)
	{
		if (((NamedKey)value.Code).TryGetEnumName() is { } name)
		{
			writer.WriteStringValue(name);
			return;
		}

		writer.WriteStartObject();
		writer.WriteNumber("page", value.UsagePage);
		writer.WriteNumber("usage", value.Usage);
		writer.WriteEndObject();
	}

	private static readonly ImmutableDictionary<string, Key> ByName = Enum.GetValues<NamedKey>()
		.Distinct()
		.Where(static key => key.TryGetEnumName() is not null)
		.ToImmutableDictionary(static key => key.TryGetEnumName()!, static key => (Key)key, StringComparer.OrdinalIgnoreCase);
}

/// <summary>A mouse button by name, or by its number if it has none.</summary>
internal sealed class MouseButtonJsonConverter : JsonConverter<MouseButton>
{
	public override MouseButton Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var index) && index is >= 1 and <= 64)
		{
			return new(index);
		}

		if (reader.TokenType == JsonTokenType.String)
		{
			var name = reader.GetString()!;
			foreach (var button in Enum.GetValues<NamedMouseButton>())
			{
				if (string.Equals(button.ToStringFast(), name, StringComparison.OrdinalIgnoreCase))
				{
					return button;
				}
			}
		}

		throw new JsonException("A mouse button is left, right, middle, x1, x2 or a number from 1 to 64.");
	}

	public override void Write(Utf8JsonWriter writer, MouseButton value, JsonSerializerOptions options)
	{
		if (((NamedMouseButton)value.Index).TryGetEnumName() is { } name)
		{
			writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(name));
		}
		else
		{
			writer.WriteNumberValue(value.Index);
		}
	}
}

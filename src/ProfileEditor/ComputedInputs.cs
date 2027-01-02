using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Axes and buttons that code works out from other inputs. The Inputs list has them in a group of
/// their own, where the id is what a physical control is elsewhere.
/// </summary>
public static class ComputedInputs
{
	/// <summary>The group in the lists. No device can have this id there, because those start with "device/".</summary>
	public const string Group = "computed";

	public const string GroupName = "Computed";

	private const string PathStart = Group + ".";

	/// <summary>What the lists have as <c>ControlLine.Origin</c> for it.</summary>
	public static string Origin(string id) => ProfileIds.Normalize(id);

	public static ComputedSourceDto? Find(ProfileDocument document, string? id) =>
		id is null ? null : document.Computed?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, id)).Value;

	/// <summary>The user's name, or that of the type. A state says what it is instead, see <see cref="States"/>.</summary>
	public static string Name(ProfileDocument document, ComputedSourceDto source) => source.Name is { Length: > 0 } name ? name
		: States.Is(source) ? States.Name(document, source)
		: BuiltInSources.IsAxis(source) ? ValueAxes.Name(document, source)
		: BuiltInSources.IsMoved(source) ? MovedAxes.Name(document, source)
		: CustomText.Name(source.Type);

	/// <summary>The same for one that may also be read directly: then it is what its extension calls it.</summary>
	public static string Name(Workspace work, string id, ComputedSourceDto source) => DirectSources.IsDirect(id) ? DirectOffers.NameOf(work.Document, work.Kinds, source).Name : Name(work.Document, source);

	/// <summary>The group that the lists have it in: the states have one of their own.</summary>
	public static string GroupOf(ProfileDocument document, string id) => States.Find(document, id) is null ? Group : States.Group;

	/// <summary>Whether it is one of the groups with entries of the profile instead of controls of a device.</summary>
	public static bool IsGroup(string? group) => group is Group or States.Group;

	public static CustomSchema? Schema(CustomKinds? kinds, ComputedSourceDto? source) =>
		source is not null && kinds?.Find(source.Type, source.Package) is { Schema: { Category: CustomCategories.Source } schema } ? schema : null;

	/// <summary>Whether it is on or off, as a state is.</summary>
	public static bool IsButton(CustomKinds? kinds, ComputedSourceDto? source) => Schema(kinds, source)?.Output == CustomOutputs.Button;

	/// <summary>What the number of a value is like. Null for everything else, such as an axis.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="input">Also one that an extension offers and the profile doesn't read yet.</param>
	internal static NumberFacts? NumberOf(Workspace work, object? input) => NumberOf(work.Document, work.Kinds, input)
		?? (input is ComputedAxisSourceDto { Source: var id } && Find(work.Document, id) is null && DirectSources.IsDirect(id) && DirectOffers.All(work).TryGetValue(id, out var offer)
			? NumberOf(offer.Schema, offer.NewValues(work.Document)) : null);

	/// <summary>The same for one that the profile has.</summary>
	internal static NumberFacts? NumberOf(ProfileDocument document, CustomKinds? kinds, object? input) =>
		input is ComputedAxisSourceDto { Source: var id } && Find(document, id) is { } source ? NumberOf(Schema(kinds, source), source.Settings) : null;

	/// <summary>The same for what a type offers with these settings.</summary>
	internal static NumberFacts? NumberOf(CustomSchema? schema, System.Text.Json.Nodes.JsonObject settings) =>
		schema is { Output: CustomOutputs.Value } ? OfferedEntries.NumberOf(schema, settings) ?? new() : null;

	/// <summary>Whether it goes from 0 to 1 and rests at 0. Assumed not to while its type isn't known.</summary>
	public static bool IsUncentered(ProfileDocument document, CustomKinds? kinds, string id) =>
		Schema(kinds, Find(document, id)) is { Output: CustomOutputs.Axis, Centered: false };

	/// <summary>The one a problem is about. Null if it is about something else.</summary>
	public static string? IdOf(ProfileProblem problem)
	{
		if (!problem.Path.StartsWith(PathStart, StringComparison.Ordinal))
		{
			return null;
		}

		// Ids have neither dots nor brackets.
		var rest = problem.Path.AsSpan(PathStart.Length);
		var end = rest.IndexOfAny('.', '[');
		return (end < 0 ? rest : rest[..end]).ToString();
	}

	/// <summary>
	/// The problems of one of them: those about itself, and those about another one that name it too. A circle
	/// is reported once, at one of its members, and is a problem of each.
	/// </summary>
	public static IEnumerable<ProfileProblem> ProblemsOf(ImmutableArray<ProfileProblem> problems, string id) => problems.IsDefaultOrEmpty ? [] : problems.Where(problem =>
		IdOf(problem) is { } own && (ProfileIds.Comparer.Equals(own, id) || !problem.Ids.IsDefaultOrEmpty && problem.Ids.Contains(id, ProfileIds.Comparer)));

	public static string Path(string id) => PathStart + id;

	/// <summary>The computed inputs that a route reads itself.</summary>
	public static IEnumerable<string> Of(RouteDto route)
	{
		object?[] sources = route switch
		{
			ButtonRouteDto button => [button.Source],
			MacroRouteDto macro => [macro.Source],
			MergedAxisRouteDto merged => [merged.First.Source, merged.Second.Source],
			_ => [RouteReading.InputAxis(route)],
		};
		return sources.Select(static source => IdIn(PressWays.Control(source))).OfType<string>();
	}

	public static string? IdIn(object? source) => source switch
	{
		ComputedAxisSourceDto axis => axis.Source,
		ComputedButtonSourceDto button => button.Source,
		_ => null,
	};

	/// <summary>The one that is just what an extension offers by name. Null if the profile has none.</summary>
	public static string? IdOf(ProfileDocument document, CustomOffer offer) => document.Computed?
		.FirstOrDefault(entry => entry.Value.Inverted != true && !DirectSources.IsDirect(entry.Key) && offer.IsLike(document, entry.Value.Type, entry.Value.Package, entry.Value.Settings)).Key;

	/// <summary>What its extension calls it, if the profile has another name for it: "CrimeStat" of one named "Crime". Else null.</summary>
	public static string? OfferedName(ProfileDocument document, CustomKinds kinds, ComputedSourceDto source) =>
		Schema(kinds, source) is { } schema && DirectSources.EntryOf(schema, source.Settings) is { Name: var name } && !name.Equals(Name(document, source), StringComparison.OrdinalIgnoreCase) ? name : null;

	/// <summary>The devices that its settings name, such as "Left stick". Two sticks can both have a "Zoom". Null for none.</summary>
	public static string? DevicesOf(ProfileDocument document, CustomSchema? schema, ComputedSourceDto source)
	{
		var names = schema?.Properties.OrEmpty().Where(static setting => setting is { Value: CustomValueKinds.InputDevice, List: false })
			.Select(setting => BuiltInSources.TextIn(source, setting.Name)).OfType<string>().Where(static alias => alias.Length > 0)
			.Select(alias => document.Devices?.GetValueOrDefault(alias)?.Name ?? alias).ToArray();
		return names is { Length: > 0 } ? string.Join(", ", names) : null;
	}

	/// <summary>A new one with what the offer sets. Its form then says what else it needs.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="offer">Its type. One with a name that the profile has already is not made a second time.</param>
	/// <param name="name">Empty: it is called like the offer.</param>
	public static Picked<object> New(ProfileDocument document, CustomOffer offer, string name)
	{
		var schema = offer.Schema;
		if (IdOf(document, offer) is { } there)
		{
			return new(Reference(there));
		}

		var id = ModeEdits.NewId(document, "cs");
		if (name.Length == 0)
		{
			name = Free(document, offer);
		}

		var entry = new ComputedSourceDto
		{
			// Without a name it is called like its type anyway.
			Name = name == CustomText.Name(schema.Type) ? null : name, Type = schema.Type, Package = schema.Package, Settings = offer.NewValues(document),
		};
		return new(Reference(id), changed => changed with { Computed = (changed.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).SetItem(id, entry) });

		object Reference(string source) => schema.Output == CustomOutputs.Button ? new ComputedButtonSourceDto { Source = source } : new ComputedAxisSourceDto { Source = source };
	}

	// Two of the same type must differ in the lists.
	private static string Free(ProfileDocument document, CustomOffer offer)
	{
		var used = document.Computed?.Where(static entry => !DirectSources.IsDirect(entry.Key)).Select(entry => Name(document, entry.Value)).ToHashSet(StringComparer.CurrentCultureIgnoreCase) ?? [];
		var name = offer.Text;
		if (used.Contains(name) && offer.Device is { } device)
		{
			// The same of another device: that says more than a number.
			name = $"{name}, {document.Devices?.GetValueOrDefault(device)?.Name ?? device}";
		}

		var free = name;
		for (var number = 2; used.Contains(free); number++)
		{
			free = $"{name} {number}";
		}

		return free;
	}

	public static ProfileDocument Change(ProfileDocument document, string id, Func<ComputedSourceDto, ComputedSourceDto> change)
	{
		if (document.Computed is not { } all || all.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, id)) is not { Key: { } key, Value: { } source })
		{
			return document;
		}

		var changed = change(source);
		return ReferenceEquals(changed, source) ? document : document with { Computed = all.SetItem(key, changed) };
	}

	public static ProfileDocument Remove(ProfileDocument document, string id)
	{
		var rest = document.Computed?.Where(entry => !ProfileIds.Comparer.Equals(entry.Key, id)).ToImmutableSortedDictionary();
		return document with { Computed = rest is { IsEmpty: false } ? rest : null };
	}

	/// <summary>
	/// Whether anything refers to it. The id can be anywhere, also in the settings of custom types, and the text has them all.
	/// Zones that follow a state don't count: they go on with their edges.
	/// </summary>
	public static bool IsReferred(ProfileDocument document, string id) =>
		ProfileJson.Write(ZoneLinks.Unlink(Remove(document, id), id) with { Devices = null, Outputs = null, Ui = null })
			.Contains($"\"{id}\"", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// The input as the formulas of the page take it. They know one kind of axis from 0 to 1: that of a
	/// device that rests at its low end. A computed one from 0 to 1 is the same to them.
	/// </summary>
	public static AxisSourceDto AsDevice(ProfileDocument document, AxisSourceDto source, CustomKinds? kinds) => source is ComputedAxisSourceDto computed
		? AsDevice(computed) with { Mode = IsUncentered(document, kinds, computed.Source) ? AxisMode.Unsigned : null }
		: source;

	internal static DeviceAxisSourceDto AsDevice(ComputedAxisSourceDto source) =>
		new() { Device = PathStart + source.Source, Axis = Axis.X, Invert = source.Invert, Deadzone = source.Deadzone };

	/// <summary>Whether it comes from <see cref="AsDevice(ProfileDocument, AxisSourceDto, CustomKinds?)"/>. No device has such an alias.</summary>
	internal static bool IsAsDevice(DeviceAxisSourceDto axis) => axis.Device.StartsWith(PathStart, StringComparison.Ordinal);

	/// <summary>The computed axis that a route reads, or null if it reads something else. Of two merged axes it is the first.</summary>
	/// <returns>See <see cref="AsDevice(ProfileDocument, AxisSourceDto, CustomKinds?)"/>.</returns>
	public static AxisSourceDto? AxisOf(ProfileDocument document, string routeId, CustomKinds kinds)
	{
		// Most profiles have none. This is asked for every live value, so the route is found without making anything.
		if (document.Computed is not { IsEmpty: false })
		{
			return null;
		}

		foreach (var route in document.Routes.OrEmpty())
		{
			if (route.Id == routeId)
			{
				var source = RouteReading.InputAxis(route);
				return source is ComputedAxisSourceDto ? AsDevice(document, source, kinds) : null;
			}
		}

		return null;
	}

	/// <summary>
	/// The inputs in the settings of a custom type, by the name of the setting. A setting can have them
	/// further in, such as the lever of a curve.
	/// </summary>
	/// <returns>Each is an <see cref="AxisSourceDto"/> or a <see cref="ButtonSourceDto"/>.</returns>
	public static IEnumerable<(string Setting, object Source)> Read(CustomKinds kinds, string type, string? package, JsonObject values) =>
		Read(kinds, type, package, CustomValueJson.ToElement(values));

	private static IEnumerable<(string Setting, object Source)> Read(CustomKinds kinds, string type, string? package, JsonElement values)
	{
		if (values.ValueKind != JsonValueKind.Object)
		{
			yield break;
		}

		var schema = kinds.Find(type, package)?.Schema;
		foreach (var value in values.EnumerateObject())
		{
			foreach (var source in In(kinds, value.Value, schema?.Find(value.Name)?.Value == CustomValueKinds.ButtonSource))
			{
				yield return (value.Name, source);
			}
		}
	}

	/// <summary>Those of <see cref="Read(CustomKinds, string, string?, JsonObject)"/> that the form of the settings doesn't show, such as the lever of a curve. All of them if there is no form, because the type isn't known.</summary>
	public static IEnumerable<object> ReadHidden(CustomKinds kinds, ComputedSourceDto source) =>
		ReadHidden(kinds, source.Type, source.Package, CustomValueJson.ToElement(source.Settings));

	private static IEnumerable<object> ReadHidden(CustomKinds kinds, string type, string? package, JsonElement values)
	{
		if (kinds.Find(type, package)?.Schema is not { } schema)
		{
			return Read(kinds, type, package, values).Select(static read => read.Source);
		}

		// A value without a setting isn't read anymore.
		return values.ValueKind != JsonValueKind.Object ? [] : values.EnumerateObject()
			.SelectMany(value => schema.Find(value.Name) is not { } setting ? []
				: (value.Value.ValueKind == JsonValueKind.Array ? value.Value.EnumerateArray() : Enumerable.Repeat(value.Value, 1)).SelectMany(item => Behind(setting, item)));

		IEnumerable<object> Behind(CustomSettingSchema setting, JsonElement value) => setting.Value switch
		{
			// The field shows the input itself.
			CustomValueKinds.AxisSource or CustomValueKinds.ButtonSource => In(kinds, value, true).Skip(1),
			// It has a form of its own in this one.
			CustomValueKinds.Modifier or CustomValueKinds.MacroAction when value.ValueKind == JsonValueKind.Object && Text(value, ProfileJson.Discriminator) == "custom" && Text(value, "type") is { } inner =>
				value.TryGetProperty("values", out var settings) ? ReadHidden(kinds, inner, Text(value, "package"), settings) : [],
			_ => In(kinds, value, false),
		};
	}

	/// <param name="isInput">A key or a mouse button here is one that is read. Otherwise it could be one that is pressed.</param>
	private static IEnumerable<object> In(CustomKinds kinds, JsonElement value, bool isInput)
	{
		switch (value.ValueKind)
		{
			case JsonValueKind.Array:
				return value.EnumerateArray().SelectMany(item => In(kinds, item, isInput));
			case JsonValueKind.Object:
				break;
			default:
				return [];
		}

		var kind = Text(value, ProfileJson.Discriminator);
		switch (kind)
		{
			case "axis" or "mouseAxis" or ComputedKind:
				object? axis = CustomText.Read(value, ProfileJsonContext.Default.AxisSourceDto);
				return [..axis is null ? [] : new[] { axis }, ..value.TryGetProperty("recenter", out var recenter) ? In(kinds, recenter, true) : []];
			// The parts of an expression. All of them are read.
			case "group" or "compare" or "range" or "not":
				return value.EnumerateObject().SelectMany(property => In(kinds, property.Value, true));
			case "button" or "hat" or "process":
			case "key" or "mouseButton" when isInput:
				return CustomText.Read(value, ProfileJsonContext.Default.ButtonSourceDto) is { } button ? [button] : [];
			case "custom":
				return Text(value, "type") is { } type && value.TryGetProperty("values", out var inner)
					? Read(kinds, type, Text(value, "package"), inner).Select(static entry => entry.Source)
					: [];
			default:
				return value.EnumerateObject().SelectMany(property => In(kinds, property.Value, kind == "whenPressed" && property.Name == "buttons"));
		}
	}

	private const string ComputedKind = "computed";

	private static string? Text(JsonElement value, string name) =>
		value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}

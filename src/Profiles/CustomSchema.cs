using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>Where a custom type can be used in a profile. A newer library can have more of them.</summary>
public static class CustomCategories
{
	/// <summary>An <see cref="IAxisModifier"/>, stored as <see cref="CustomModifierDto"/>.</summary>
	public const string Modifier = "modifier";

	/// <summary>An <see cref="IMacroAction"/>, stored as <see cref="CustomActionDto"/>.</summary>
	public const string MacroAction = "macroAction";

	/// <summary>
	/// An <see cref="IComputedAxisSource"/>, <see cref="IComputedValueSource"/> or <see cref="IComputedButtonSource"/>, or one of
	/// <see cref="BuiltInSources"/>, stored as <see cref="ComputedSourceDto"/>. <see cref="CustomSchema.Output"/>
	/// says which.
	/// </summary>
	public const string Source = "source";

	/// <summary>
	/// A <see cref="ButtonTarget"/>, stored as <see cref="CustomButtonTargetDto"/>, and in a macro as
	/// <see cref="PressCustomDto"/> and <see cref="ReleaseCustomDto"/>.
	/// </summary>
	public const string Output = "output";

	/// <summary>
	/// An <see cref="OutputTarget{T}"/>, stored as <see cref="ValueOutputDto"/>. <see cref="CustomSchema.Shown"/> says what it shows.
	/// </summary>
	public const string ValueOutput = "valueOutput";

	/// <summary>
	/// A <see cref="Connection{TClient}"/>. Its settings aren't in a profile but in <see cref="ConnectionFile"/>, and a profile only has the name.
	/// </summary>
	public const string Connection = "connection";

	/// <summary>An <see cref="IProfileImporter"/>. Nothing of it is in a profile. <see cref="CustomSchema.Files"/> says what it reads.</summary>
	public const string Importer = "importer";

	/// <summary>An <see cref="IProfileCompanion"/>, stored as <see cref="CompanionDto"/>. <see cref="CustomSchema.Switch"/> is what its switch in the profile says.</summary>
	public const string Companion = "companion";

	/// <summary>Settings that are set once, stored as <see cref="DefaultSettingsDto"/> and <see cref="NamedSettingsDto"/>.</summary>
	public const string SharedSettings = "sharedSettings";
}

/// <summary>What a custom source gives.</summary>
public static class CustomOutputs
{
	public const string Axis = "axis";
	public const string Button = "button";

	/// <summary>A number in its own unit, see <see cref="IComputedValueSource"/>.</summary>
	public const string Value = "value";
}

/// <summary>What the value of a setting means. A newer library can have more of them.</summary>
public static class CustomValueKinds
{
	public const string Ratio = "ratio";
	public const string AxisPosition = "axisPosition";
	public const string Exponent = "exponent";
	public const string Factor = "factor";
	public const string MouseCounts = "mouseCounts";
	public const string PerSecond = "perSecond";

	/// <summary>In milliseconds.</summary>
	public const string Duration = "duration";

	/// <summary>A number that nothing more is known about.</summary>
	public const string Number = "number";

	/// <inheritdoc cref="Number"/>
	public const string Integer = "integer";

	public const string Boolean = "bool";
	public const string Text = "text";

	/// <summary>One of <see cref="CustomSettingSchema.Options"/>.</summary>
	public const string Enum = "enum";

	public const string Key = "key";
	public const string MouseButton = "mouseButton";

	/// <summary>An alias under <c>devices</c>.</summary>
	public const string InputDevice = "inputDevice";

	/// <summary>An id under <c>outputs</c>.</summary>
	public const string OutputDevice = "outputDevice";

	public const string ButtonNumber = "buttonNumber";

	/// <summary>The id of a layer.</summary>
	public const string Layer = "layer";

	/// <summary>The file name of a program.</summary>
	public const string Process = "process";

	/// <summary>A <see cref="ModifierDto"/>.</summary>
	public const string Modifier = "modifier";

	/// <summary>A <see cref="MacroActionDto"/>.</summary>
	public const string MacroAction = "macroAction";

	/// <summary>An <see cref="AxisSourceDto"/>.</summary>
	public const string AxisSource = "axisSource";

	/// <summary>The same, for something that gives a number in its own unit.</summary>
	public const string ValueSource = "valueSource";

	/// <summary>A <see cref="ButtonSourceDto"/>.</summary>
	public const string ButtonSource = "buttonSource";

	/// <summary>A <see cref="ButtonTargetDto"/>: a button, key or scroll step to press.</summary>
	public const string ButtonTarget = "buttonTarget";

	/// <summary>
	/// The name of a connection of this PC. It is only stored if the profile doesn't use the default. See <see cref="CustomSettingSchema.Connection"/>.
	/// </summary>
	public const string Connection = "connection";

	/// <summary>The id of an entry of <see cref="ProfileDocument.NamedSettings"/>. Without it, what the mode and the profile say counts.</summary>
	public const string SharedSettings = "sharedSettings";

	/// <summary>An object with <see cref="CustomSettingSchema.Parts"/>.</summary>
	public const string Parts = "parts";
}

/// <summary>What <see cref="CustomSchema.Preview"/> is. A newer library can have more of them.</summary>
public static class CustomPreviews
{
	public const string Text = "text";

	/// <summary><c>#RRGGBB</c>.</summary>
	public const string Color = "color";
}

/// <summary>What a property with <see cref="InputDeviceAttribute"/> or <see cref="OutputDeviceAttribute"/> has in the code.</summary>
public static class CustomHeldValues
{
	/// <summary>The number of the device.</summary>
	public const string Number = "number";

	/// <summary>The product name of an input device, or the id of an output device.</summary>
	public const string Text = "text";
}

/// <summary>
/// Describes the settings of a custom type: enough for a form and for checking values, without the
/// type's code.
/// </summary>
public sealed record CustomSchema
{
	/// <summary>The name from <see cref="DeriveConfigAttribute"/>.</summary>
	public required string Type { get; init; }

	/// <summary>One of <see cref="CustomCategories"/>.</summary>
	public required string Category { get; init; }

	/// <summary>The id of the NuGet package it is in, or null if it comes from the custom projects or the script.</summary>
	public string? Package { get; init; }

	/// <summary>What to call it, from <see cref="System.ComponentModel.DisplayNameAttribute"/>.</summary>
	public string? Label { get; init; }

	/// <summary>
	/// From <see cref="System.ComponentModel.DescriptionAttribute"/>, or else the doc comment as plain text.
	/// There is an empty line between its paragraphs.
	/// </summary>
	public string? Description { get; init; }

	/// <summary>One of <see cref="CustomOutputs"/>. Only for <see cref="CustomCategories.Source"/>.</summary>
	public string? Output { get; init; }

	/// <summary>Only for an axis: it goes from -1 to 1 and rests in the middle. Otherwise from 0 to 1.</summary>
	public bool Centered { get; init; }

	/// <summary>
	/// What its number is like, only for <see cref="CustomOutputs.Value"/>. An entry can say something else, see <see cref="OfferedEntries.NumberOf"/>.
	/// Only the program with the code knows it, so null if nobody has asked yet.
	/// </summary>
	public NumberFacts? Number { get; init; }

	/// <summary>What the code calls the class, with its namespace. Null from an older package.</summary>
	public string? Code { get; init; }

	/// <summary>From <see cref="ChoosesOnlyAttribute"/>. Not written if it isn't, so an older package has none.</summary>
	public bool ChoosesOnly { get; init; }

	/// <summary>Why, from <see cref="ChoosesOnlyAttribute.Reason"/>. Null if the extension doesn't say it.</summary>
	public string? ChoosesOnlyReason { get; init; }

	/// <summary>From <see cref="ProfileSwitchAttribute"/>. Only for <see cref="CustomCategories.Companion"/>.</summary>
	public string? Switch { get; init; }

	/// <summary>
	/// <see cref="IProfileCompanion.IsNeeded"/>. Only the program with the code can tell, so false until somebody has asked.
	/// </summary>
	public bool IsNeeded { get; init; }

	/// <summary>From <see cref="ImportsFilesAttribute"/>. Only for <see cref="CustomCategories.Importer"/>.</summary>
	public ImmutableArray<ImportedFileKind> Files { get; init; } = [];

	public required ImmutableArray<CustomSettingSchema> Properties { get; init; }

	/// <summary>What it shows, only for <see cref="CustomCategories.ValueOutput"/>.</summary>
	public CustomSettingSchema? Shown { get; init; }

	/// <summary>How the settings look together: one of <see cref="CustomPreviews"/>, from <see cref="PreviewAttribute"/>.</summary>
	public string? Preview { get; init; }

	/// <summary>
	/// By <see cref="PreviewKeys.Of"/>. Only the program with the code can work them out, so they are missing in a package that was never built
	/// into one.
	/// </summary>
	public ImmutableSortedDictionary<string, string>? Previews { get; init; }

	/// <summary>How the page lets the user choose several settings at once. Null: only with their fields.</summary>
	public CustomGridSchema? Grid { get; init; }

	/// <summary>
	/// From <see cref="OfferedEntriesAttribute"/>. Only the program with the code can work them out, as with <see cref="Previews"/>. For
	/// <see cref="OfferEachValueAttribute"/>, see <see cref="CustomSettingSchema.OffersEach"/>.
	/// </summary>
	public ImmutableArray<CustomEntry> Entries { get; init; } = [];

	/// <summary>It has a method with <see cref="OfferedForAttribute"/>, which says more about each single device.</summary>
	public bool OffersForDevice { get; init; }

	/// <summary>
	/// What that method has answered, by the alias of the device. Each profile has other devices, so it isn't written with the rest.
	/// Null until somebody has asked.
	/// </summary>
	internal ImmutableSortedDictionary<string, DeviceEntries>? DeviceEntries { get; init; }

	/// <summary>
	/// What "Hold to test" shows while there is no rule, as JSON. From <see cref="TestValueAttribute"/>, and worked out together with
	/// <see cref="Entries"/>.
	/// </summary>
	public string? TestJson { get; init; }

	public CustomSettingSchema? Find(string name)
	{
		foreach (var property in Properties.OrEmpty())
		{
			if (property.Name == name)
			{
				return property;
			}
		}

		return null;
	}

	public void Write(Utf8JsonWriter writer)
	{
		writer.WriteStartObject();
		writer.WriteString("type", Type);
		writer.WriteString("category", Category);
		WriteOptional(writer, "package", Package);
		WriteOptional(writer, "label", Label);
		WriteOptional(writer, "description", Description);
		WriteOptional(writer, "output", Output);
		if (Output == CustomOutputs.Axis)
		{
			writer.WriteBoolean("centered", Centered);
		}

		Number?.Write(writer);
		WriteOptional(writer, "code", Code);

		if (ChoosesOnly)
		{
			writer.WriteBoolean("choosesOnly", true);
			WriteOptional(writer, "choosesOnlyReason", ChoosesOnlyReason);
		}

		WriteOptional(writer, "switch", Switch);
		if (IsNeeded)
		{
			writer.WriteBoolean("needed", true);
		}

		ImportedFileKind.Write(writer, Files);
		WriteOptional(writer, "preview", Preview);
		WritePreviews(writer, Previews);
		CustomGridSchema.Write(writer, Grid);
		if (!Entries.IsDefaultOrEmpty)
		{
			writer.WriteStartArray("entries");
			foreach (var entry in Entries)
			{
				entry.Write(writer);
			}

			writer.WriteEndArray();
		}

		if (OffersForDevice)
		{
			writer.WriteBoolean("offersForDevice", true);
		}

		if (Shown is not null)
		{
			writer.WritePropertyName("shown");
			Shown.Write(writer);
		}

		if (TestJson is not null)
		{
			writer.WritePropertyName("test");
			writer.WriteRawValue(TestJson);
		}

		writer.WriteStartArray("properties");
		foreach (var property in Properties.OrEmpty())
		{
			property.Write(writer);
		}

		writer.WriteEndArray();
		writer.WriteEndObject();
	}

	/// <summary>Reads what <see cref="Write"/> has written. Ignores what a newer library added.</summary>
	/// <exception cref="JsonException">A name is missing, or a value has the wrong type.</exception>
	public static CustomSchema Read(JsonElement json)
	{
		try
		{
			return new()
			{
				Type = json.GetProperty("type").GetString() ?? throw new JsonException("A custom type needs a name."),
				Category = json.GetProperty("category").GetString() ?? throw new JsonException("A custom type needs a category."),
				Package = Text(json, "package"),
				Label = Text(json, "label"),
				Description = Text(json, "description"),
				Output = Text(json, "output"),
				Centered = json.TryGetProperty("centered", out var centered) && centered.GetBoolean(),
				Number = NumberFacts.Read(json),
				Code = Text(json, "code"),
				ChoosesOnly = json.TryGetProperty("choosesOnly", out var choosesOnly) && choosesOnly.GetBoolean(),
				ChoosesOnlyReason = Text(json, "choosesOnlyReason"),
				Switch = Text(json, "switch"),
				IsNeeded = json.TryGetProperty("needed", out var needed) && needed.GetBoolean(),
				Files = ImportedFileKind.ReadAll(json),
				Preview = Text(json, "preview"),
				Previews = ReadPreviews(json),
				Grid = CustomGridSchema.Read(json),
				Entries = json.TryGetProperty("entries", out var entries) ? [..entries.EnumerateArray().Select(CustomEntry.Read)] : [],
				OffersForDevice = json.TryGetProperty("offersForDevice", out var offers) && offers.GetBoolean(),
				Shown = json.TryGetProperty("shown", out var shown) ? CustomSettingSchema.Read(shown) : null,
				TestJson = json.TryGetProperty("test", out var test) ? test.GetRawText() : null,
				Properties = [..json.GetProperty("properties").EnumerateArray().Select(CustomSettingSchema.Read)],
			};
		}
		catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
		{
			throw new JsonException("This is not the description of a custom type.", exception);
		}
	}

	internal static void WritePreviews(Utf8JsonWriter writer, ImmutableSortedDictionary<string, string>? previews)
	{
		if (previews is not { IsEmpty: false })
		{
			return;
		}

		writer.WriteStartObject("previews");
		foreach (var (key, preview) in previews)
		{
			writer.WriteString(key, preview);
		}

		writer.WriteEndObject();
	}

	internal static ImmutableSortedDictionary<string, string>? ReadPreviews(JsonElement json) => json.TryGetProperty("previews", out var previews)
		? previews.EnumerateObject().ToImmutableSortedDictionary(static entry => entry.Name, static entry => entry.Value.GetString() ?? string.Empty, StringComparer.Ordinal)
		: null;

	internal static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
	{
		if (value is not null)
		{
			writer.WriteString(name, value);
		}
	}

	internal static string? Text(JsonElement json, string name) =>
		json.TryGetProperty(name, out var value) ? value.GetString() : null;
}

/// <summary>What the number of an <see cref="IComputedValueSource"/> is like.</summary>
public sealed record NumberFacts
{
	/// <inheritdoc cref="IComputedValueSource.Unit"/>
	public string? Unit { get; init; }

	/// <inheritdoc cref="IComputedValueSource.IsWhole"/>
	public bool IsWhole { get; init; }

	/// <inheritdoc cref="IComputedValueSource.UsualRange"/>
	public NumberRange? UsualRange { get; init; }

	internal static NumberFacts Of(IComputedValueSource value) => new()
	{
		Unit = string.IsNullOrWhiteSpace(value.Unit) ? null : value.Unit.Trim(), IsWhole = value.IsWhole,
		// A bar with no length shows nothing.
		UsualRange = value.UsualRange is { } range && double.IsFinite(range.From) && double.IsFinite(range.To) && range.From < range.To ? range : null,
	};

	internal void Write(Utf8JsonWriter writer)
	{
		writer.WriteStartObject("number");
		CustomSchema.WriteOptional(writer, "unit", Unit);
		if (IsWhole)
		{
			writer.WriteBoolean("whole", true);
		}

		if (UsualRange is var (from, to))
		{
			writer.WriteNumber("from", from);
			writer.WriteNumber("to", to);
		}

		writer.WriteEndObject();
	}

	internal static NumberFacts? Read(JsonElement json) => !json.TryGetProperty("number", out var number) ? null : new()
	{
		Unit = CustomSchema.Text(number, "unit"), IsWhole = number.TryGetProperty("whole", out var whole) && whole.GetBoolean(),
		UsualRange = number.TryGetProperty("from", out var from) && number.TryGetProperty("to", out var to) ? new(from.GetDouble(), to.GetDouble()) : null,
	};
}

/// <summary>One setting of a custom type.</summary>
public sealed record CustomSettingSchema
{
	/// <summary>Its name among the stored values.</summary>
	public required string Name { get; init; }

	/// <summary>One of <see cref="CustomValueKinds"/>. Show one that you don't know as a plain field.</summary>
	public required string Value { get; init; }

	public bool Required { get; init; }

	/// <summary>The value can be null.</summary>
	public bool Nullable { get; init; }

	/// <summary>The setting is an array, and everything else here is about its entries.</summary>
	public bool List { get; init; }

	/// <summary>A number without decimals.</summary>
	public bool Integer { get; init; }

	/// <summary>From <see cref="AdvancedSettingAttribute"/>. Not written if it isn't, so an older package has none.</summary>
	public bool Advanced { get; init; }

	/// <summary>From <see cref="OfferEachValueAttribute"/>: each of <see cref="Options"/> is offered by itself.</summary>
	public bool OffersEach { get; init; }

	/// <summary>From <see cref="InputDeviceAttribute.Vendor"/>: only devices of this maker will do. Null: any.</summary>
	public int? Vendor { get; init; }

	/// <summary>From <see cref="InputDeviceAttribute.Products"/>: only these of <see cref="Vendor"/> will do. Empty: all of them.</summary>
	public ImmutableArray<int> Products { get; init; } = [];

	/// <summary>Whether a device will do for it.</summary>
	/// <param name="vendor">Its maker. Null if nobody knows.</param>
	/// <param name="products">Its numbers. One of them is enough, and with none nobody knows.</param>
	internal bool Takes(int? vendor, ImmutableArray<int> products) =>
		Vendor is null || Vendor == vendor && (Products.IsDefaultOrEmpty || products.IsDefaultOrEmpty || products.Any(Products.Contains));

	/// <inheritdoc cref="Takes(int?, ImmutableArray{int})"/>
	internal bool Takes(Guid? device) => Vendor is null
		|| device is { } guid && ProductGuidEncoder.TryDecode(guid, out var vendor, out var product) && Takes(vendor, [product]);

	/// <summary>From <see cref="ShownWithoutRuleAttribute"/>: what the output shows while none of its rules counts.</summary>
	public bool ShownWithoutRule { get; init; }

	/// <summary>From <see cref="FollowsAxisAttribute"/>: it can be different at the two ends of an axis. Only for what an output shows, or a part of it.</summary>
	public bool FollowsAxis { get; init; }

	/// <summary>From <see cref="SecretAttribute"/>. Only for a setting of a connection.</summary>
	public bool Secret { get; init; }

	/// <summary>The <see cref="CustomSchema.Type"/> of the connection, only for <see cref="CustomValueKinds.Connection"/>.</summary>
	public string? Connection { get; init; }

	/// <summary>The <see cref="CustomSchema.Type"/> of the settings, only for <see cref="CustomValueKinds.SharedSettings"/>.</summary>
	public string? SharedSettings { get; init; }

	/// <summary>From <see cref="InPlaceOfAttribute"/>: the setting that says which shared settings count without this one.</summary>
	public string? SettingsFrom { get; init; }

	/// <summary>The value of those that counts without this one. See <see cref="SettingsFrom"/>.</summary>
	public string? InPlaceOf { get; init; }

	/// <summary>
	/// The value it has when it is left out, as JSON, so <c>"null"</c> means null. Null itself means
	/// that it can't be told without running the code.
	/// </summary>
	public string? DefaultJson { get; init; }

	public double? Min { get; init; }
	public double? MinExclusive { get; init; }
	public double? Max { get; init; }
	public double? Step { get; init; }

	/// <summary>From <see cref="InRangeAttribute"/>: it has a slider.</summary>
	public bool Ranged { get; init; }

	/// <summary>
	/// The only numbers it can be, from <see cref="ChooseFromAttribute"/>. Null: any. Empty: nobody has asked the code yet, as with
	/// <see cref="Previews"/>.
	/// </summary>
	public ImmutableArray<double>? Choices { get; init; }

	/// <summary>The names an enum has.</summary>
	public ImmutableArray<string> Options { get; init; } = [];

	/// <summary>What the code calls the enum, with its namespace. Null from an older package.</summary>
	public string? Code { get; init; }

	/// <summary>What the code calls <see cref="Options"/>, in their order. Empty if they only begin with a capital letter there.</summary>
	public ImmutableArray<string> OptionCodes { get; init; } = [];

	/// <summary>What the code calls the property. Null if it only begins with a capital letter there.</summary>
	public string? PropertyCode { get; init; }

	/// <summary>The only values of <c>kind</c> that an object can have here. Empty: all.</summary>
	public ImmutableArray<string> Accepts { get; init; } = [];

	/// <summary>If the source is an axis of the mouse, the mode it needs.</summary>
	public MouseAxisMode? MouseMode { get; init; }

	/// <summary>The setting with the device that has the button.</summary>
	public string? Device { get; init; }

	/// <summary>
	/// What the property of a device has in the code: one of <see cref="CustomHeldValues"/>, or null for an
	/// <see cref="InputDeviceRef"/> or <see cref="OutputDeviceRef"/>. For a duration, <see cref="CustomHeldValues.Number"/> is milliseconds, and null a <see cref="TimeSpan"/>.
	/// </summary>
	public string? Holds { get; init; }

	/// <summary>What the value is made of, only for <see cref="CustomValueKinds.Parts"/>.</summary>
	public ImmutableArray<CustomSettingSchema> Parts { get; init; } = [];

	/// <inheritdoc cref="CustomSchema.Preview"/>
	public string? Preview { get; init; }

	/// <inheritdoc cref="CustomSchema.Previews"/>
	public ImmutableSortedDictionary<string, string>? Previews { get; init; }

	/// <inheritdoc cref="CustomSchema.Grid"/>
	public CustomGridSchema? Grid { get; init; }

	/// <inheritdoc cref="CustomSchema.Label"/>
	public string? Label { get; init; }

	/// <inheritdoc cref="CustomSchema.Description"/>
	public string? Description { get; init; }

	internal void Write(Utf8JsonWriter writer)
	{
		writer.WriteStartObject();
		writer.WriteString("name", Name);
		writer.WriteString("value", Value);
		writer.WriteBoolean("required", Required);
		WriteFlag("nullable", Nullable);
		WriteFlag("list", List);
		WriteFlag("integer", Integer);
		WriteFlag("advanced", Advanced);
		WriteFlag("offersEach", OffersEach);
		WriteNumber("vendor", Vendor);
		if (!Products.IsDefaultOrEmpty)
		{
			writer.WriteStartArray("products");
			foreach (var product in Products)
			{
				writer.WriteNumberValue(product);
			}

			writer.WriteEndArray();
		}

		WriteFlag("shownWithoutRule", ShownWithoutRule);
		WriteFlag("followsAxis", FollowsAxis);
		WriteFlag("secret", Secret);
		CustomSchema.WriteOptional(writer, "connection", Connection);
		CustomSchema.WriteOptional(writer, "sharedSettings", SharedSettings);
		CustomSchema.WriteOptional(writer, "settingsFrom", SettingsFrom);
		CustomSchema.WriteOptional(writer, "inPlaceOf", InPlaceOf);
		if (DefaultJson is not null)
		{
			writer.WritePropertyName("default");
			writer.WriteRawValue(DefaultJson);
		}

		WriteNumber("min", Min);
		WriteNumber("minExclusive", MinExclusive);
		WriteNumber("max", Max);
		WriteNumber("step", Step);
		WriteFlag("ranged", Ranged);
		if (Choices is { } choices)
		{
			writer.WriteStartArray("choices");
			foreach (var choice in choices.OrEmpty())
			{
				writer.WriteNumberValue(choice);
			}

			writer.WriteEndArray();
		}

		WriteList("options", Options);
		CustomSchema.WriteOptional(writer, "code", Code);
		WriteList("optionCodes", OptionCodes);
		CustomSchema.WriteOptional(writer, "propertyCode", PropertyCode);
		WriteList("accepts", Accepts);
		if (MouseMode is { } mode)
		{
			writer.WriteString("mouseMode", JsonNamingPolicy.CamelCase.ConvertName(mode.ToString()));
		}

		CustomSchema.WriteOptional(writer, "device", Device);
		CustomSchema.WriteOptional(writer, "holds", Holds);
		if (!Parts.IsDefaultOrEmpty)
		{
			writer.WriteStartArray("parts");
			foreach (var part in Parts)
			{
				part.Write(writer);
			}

			writer.WriteEndArray();
		}

		CustomSchema.WriteOptional(writer, "preview", Preview);
		CustomSchema.WritePreviews(writer, Previews);
		CustomGridSchema.Write(writer, Grid);
		CustomSchema.WriteOptional(writer, "label", Label);
		CustomSchema.WriteOptional(writer, "description", Description);
		writer.WriteEndObject();
		return;

		void WriteFlag(string name, bool value)
		{
			if (value)
			{
				writer.WriteBoolean(name, value);
			}
		}

		void WriteNumber(string name, double? value)
		{
			if (value is { } number)
			{
				writer.WriteNumber(name, number);
			}
		}

		void WriteList(string name, ImmutableArray<string> values)
		{
			if (values.IsDefaultOrEmpty)
			{
				return;
			}

			writer.WriteStartArray(name);
			foreach (var value in values)
			{
				writer.WriteStringValue(value);
			}

			writer.WriteEndArray();
		}
	}

	internal static CustomSettingSchema Read(JsonElement json)
	{
		return new()
		{
			Name = json.GetProperty("name").GetString() ?? throw new JsonException("A setting needs a name."),
			Value = json.GetProperty("value").GetString() ?? throw new JsonException("A setting needs a kind of value."),
			Required = Flag("required"),
			Nullable = Flag("nullable"),
			List = Flag("list"),
			Integer = Flag("integer"),
			Advanced = Flag("advanced"),
			OffersEach = Flag("offersEach"),
			Vendor = (int?)Number("vendor"),
			Products = json.TryGetProperty("products", out var products) ? [..products.EnumerateArray().Select(static product => product.GetInt32())] : [],
			ShownWithoutRule = Flag("shownWithoutRule"),
			FollowsAxis = Flag("followsAxis"),
			Secret = Flag("secret"),
			Connection = CustomSchema.Text(json, "connection"),
			SharedSettings = CustomSchema.Text(json, "sharedSettings"),
			SettingsFrom = CustomSchema.Text(json, "settingsFrom"),
			InPlaceOf = CustomSchema.Text(json, "inPlaceOf"),
			DefaultJson = json.TryGetProperty("default", out var defaultValue) ? defaultValue.GetRawText() : null,
			Min = Number("min"),
			MinExclusive = Number("minExclusive"),
			Max = Number("max"),
			Step = Number("step"),
			Ranged = Flag("ranged"),
			Choices = json.TryGetProperty("choices", out var choices) ? [..choices.EnumerateArray().Select(static choice => choice.GetDouble())] : null,
			Options = Texts("options"),
			Code = CustomSchema.Text(json, "code"),
			OptionCodes = Texts("optionCodes"),
			PropertyCode = CustomSchema.Text(json, "propertyCode"),
			Accepts = Texts("accepts"),
			MouseMode = Enum.TryParse<MouseAxisMode>(CustomSchema.Text(json, "mouseMode"), ignoreCase: true, out var mode) ? mode : null,
			Device = CustomSchema.Text(json, "device"),
			Holds = CustomSchema.Text(json, "holds"),
			Parts = json.TryGetProperty("parts", out var parts) ? [..parts.EnumerateArray().Select(Read)] : [],
			Preview = CustomSchema.Text(json, "preview"),
			Previews = CustomSchema.ReadPreviews(json),
			Grid = CustomGridSchema.Read(json),
			Label = CustomSchema.Text(json, "label"),
			Description = CustomSchema.Text(json, "description"),
		};

		bool Flag(string name) => json.TryGetProperty(name, out var value) && value.GetBoolean();
		double? Number(string name) => json.TryGetProperty(name, out var value) ? value.GetDouble() : null;

		ImmutableArray<string> Texts(string name) =>
			json.TryGetProperty(name, out var value) ? [..value.EnumerateArray().Select(static item => item.GetString()!)] : [];
	}
}

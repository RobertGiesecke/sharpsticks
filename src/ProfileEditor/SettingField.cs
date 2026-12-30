using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace SharpSticks.ProfileEditor;

/// <summary>What a setting is called, what its choices are called and what it is while the profile says nothing. The field on the page and the comparison of versions both read it here.</summary>
public abstract record SettingField(string Label)
{
	/// <summary>A value in the words of the field.</summary>
	/// <param name="value">As the profile has it. Null if it says nothing.</param>
	/// <returns>Null if there are no words for it.</returns>
	public abstract string? Say(JsonNode? value);
}

/// <param name="Label">Above the field.</param>
/// <param name="Usual">What the library uses while the profile says nothing. Null if that isn't a number.</param>
public sealed record NumberField(string Label, double? Usual) : SettingField(Label)
{
	/// <summary>What an empty field means, if <see cref="Usual"/> can't say it.</summary>
	public string? Empty { get; init; }

	public override string? Say(JsonNode? value) => value switch
	{
		null => Usual is { } usual ? DetailsText.Short(usual) : Empty,
		JsonValue known when known.TryGetValue<double>(out var number) => DetailsText.Short(number),
		_ => null,
	};
}

/// <summary>A checkbox.</summary>
public sealed record FlagField(string Label, bool Usual) : SettingField(Label)
{
	public override string? Say(JsonNode? value) => value switch
	{
		null => Usual ? "on" : "off",
		JsonValue known when known.TryGetValue<bool>(out var isOn) => isOn ? "on" : "off",
		_ => null,
	};
}

/// <summary>A select.</summary>
/// <param name="Choices">In the order of the select.</param>
public sealed record ChoiceField<T>(string Label, T Usual, ImmutableArray<(T Value, string Text)> Choices) : SettingField(Label)
	where T : struct, Enum
{
	/// <param name="value">Null for the usual one.</param>
	public string? Text(T? value) => Choices.FirstOrDefault(choice => EqualityComparer<T>.Default.Equals(choice.Value, value ?? Usual)).Text;

	public override string? Say(JsonNode? value) => value switch
	{
		null => Text(null),
		JsonValue known when known.TryGetValue<string>(out var name) && Enum.TryParse<T>(name, ignoreCase: true, out var choice) => Text(choice),
		_ => null,
	};
}

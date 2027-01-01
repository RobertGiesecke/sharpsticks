using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// An output of an extension that isn't just on or off, such as a light with a color, and all that it shows. See <see cref="OutputTarget{T}"/>.
/// It belongs to the whole profile and not to a mode: a mode can be a condition. The same output is only there once.
/// </summary>
public sealed record ValueOutputDto : ICustomDto
{
	public required string Id { get; init; }

	/// <summary>Shown in lists.</summary>
	public string? Name { get; init; }

	/// <summary>The name from <see cref="DeriveConfigAttribute"/>.</summary>
	public required string Type { get; init; }

	/// <inheritdoc cref="CustomModifierDto.Package"/>
	public string? Package { get; init; }

	/// <summary>Its settings. See <see cref="CustomSchema.Properties"/>.</summary>
	public required JsonObject Values { get; init; }

	/// <summary>The first one that holds counts. If none does, the device decides, or it shows what <see cref="CustomSettingSchema.ShownWithoutRule"/> says.</summary>
	public ImmutableArray<OutputRuleDto>? Rules { get; init; }
}

/// <summary>What an output shows as long as its condition holds.</summary>
public sealed record OutputRuleDto
{
	public required string Id { get; init; }

	/// <summary>
	/// One condition. Several together would be a kind of their own, so that needs no other form of file, only a newer version of it.
	/// Only a rule along an axis can do without one, and then it always holds.
	/// </summary>
	public OutputConditionDto? When { get; init; }

	/// <summary>The axis that it follows, from <see cref="Value"/> at its low end to <see cref="HighEnd"/>. It doesn't hold while the axis has no data.</summary>
	public AxisSourceDto? Along { get; init; }

	/// <summary>
	/// What <see cref="CustomSchema.Shown"/> describes: an option, a number, or an object with parts. As <c>values</c>, because only the
	/// extension knows what is in there. Null only with <see cref="Zones"/>.
	/// </summary>
	public JsonNode? Value { get; init; }

	/// <summary>Only with <see cref="Along"/>: what it shows at the high end of the axis. What doesn't follow an axis is the same as in <see cref="Value"/>.</summary>
	public JsonNode? HighEnd { get; init; }

	/// <summary>
	/// Only with <see cref="Along"/>, in place of <see cref="Value"/> and <see cref="HighEnd"/>: parts of the axis with values of their own, from
	/// the lowest to the highest. Where there is none, the rule doesn't hold. A profile with them has the version
	/// <see cref="ProfileDocument.RuleZoneFormatVersion"/>.
	/// </summary>
	public ImmutableArray<OutputZoneDto>? Zones { get; init; }

	/// <summary>All the values that are written in it, each with its path below the rule.</summary>
	[JsonIgnore]
	public IEnumerable<(string Path, JsonNode Value)> Written => Zones.OrEmpty()
		.SelectMany(static (zone, index) => new[] { ($"zones[{index}].value", zone.Value), ($"zones[{index}].fadeTo", zone.FadeTo) })
		.Prepend(("highEnd", HighEnd)).Prepend(("value", Value))
		.Where(static one => one.Item2 is not null)!;
}

/// <summary>What an output shows while its axis is in a part of its travel.</summary>
public sealed record OutputZoneDto
{
	/// <summary>The lower edge, in the range that the axis reads.</summary>
	public required double From { get; init; }

	/// <summary>The upper edge.</summary>
	public required double To { get; init; }

	/// <summary>As in a rule. With <see cref="FadeTo"/>, what it shows at the lower edge.</summary>
	public required JsonNode Value { get; init; }

	/// <summary>It goes over into this one, up to the upper edge. What doesn't follow an axis is the same as in <see cref="Value"/>.</summary>
	public JsonNode? FadeTo { get; init; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(InputConditionDto), "input")]
[JsonDerivedType(typeof(LayerConditionDto), "mode")]
public abstract record OutputConditionDto;

/// <summary>Holds while a button is held or a state is on.</summary>
public sealed record InputConditionDto : OutputConditionDto
{
	public required ButtonSourceDto Source { get; init; }
}

/// <summary>Holds while a mode is active, or one that is based on it.</summary>
public sealed record LayerConditionDto : OutputConditionDto
{
	public required string Layer { get; init; }
}


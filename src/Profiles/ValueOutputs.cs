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
	/// </summary>
	public required OutputConditionDto When { get; init; }

	/// <summary>
	/// What <see cref="CustomSchema.Shown"/> describes: an option, a number, or an object with parts. As <c>values</c>, because only the
	/// extension knows what is in there.
	/// </summary>
	public required JsonNode Value { get; init; }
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


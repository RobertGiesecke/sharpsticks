using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(CurveReferenceDto), "ref")]
[JsonDerivedType(typeof(CurveDto), "curve")]
[JsonDerivedType(typeof(BlendedCurveDto), "blended")]
[JsonDerivedType(typeof(PointCurveDto), PointCurveDto.Kind)]
[JsonDerivedType(typeof(RoundDeadzoneDto), RoundDeadzoneDto.Kind)]
[JsonDerivedType(typeof(TrimDto), TrimDto.Kind)]
[JsonDerivedType(typeof(SmoothingDto), SmoothingDto.Kind)]
[JsonDerivedType(typeof(WhenPressedDto), "whenPressed")]
[JsonDerivedType(typeof(AxisValueDto), "axisValue")]
[JsonDerivedType(typeof(ModifierChainDto), ModifierChainDto.Kind)]
[JsonDerivedType(typeof(CustomModifierDto), "custom")]
[JsonDerivedType(typeof(UnsupportedModifierDto), UnsupportedKind.Discriminator)]
public abstract record ModifierDto
{
	/// <summary>Shown in lists; used for entries of <see cref="ProfileDocument.Curves"/>.</summary>
	public string? Name { get; init; }

	/// <summary>The name was made up by the script export and not chosen by the user.</summary>
	public bool? AutoName { get; init; }
}

/// <summary>Uses an entry of <see cref="ProfileDocument.Curves"/>.</summary>
public sealed record CurveReferenceDto : ModifierDto
{
	public required string Curve { get; init; }
}

/// <inheritdoc cref="AxisCurve"/>
public sealed record CurveDto : ModifierDto
{
	public double? Max { get; init; }
	public double? Exponent { get; init; }
	public double? LinearShare { get; init; }
	public double? Saturation { get; init; }
}

/// <inheritdoc cref="BlendedAxisCurve"/>
[SettingsOf(typeof(BlendedAxisCurve))]
public sealed record BlendedCurveDto : ModifierDto
{
	public required ModifierDto Normal { get; init; }
	public required ModifierDto Precision { get; init; }

	/// <summary>What moves the blend from normal to precision, usually one lever.</summary>
	public required ImmutableArray<ModifierDto> Factors { get; init; }

	public ModifierDto? FactorCurve { get; init; }
	public double? FactorLow { get; init; }
	public double? FactorHigh { get; init; }
	public bool? Stateful { get; init; }
	public double? RestThreshold { get; init; }
	public double? OffsetDecayMs { get; init; }
	public double? OffsetFadeStart { get; init; }
	public double? OffsetFadeEnd { get; init; }
	public double? LeverSmoothingMs { get; init; }
}

/// <summary>
/// A <see cref="Smoothing"/>: a step of a route, or what an output axis has (<see cref="OutputDto.Smoothed"/>), or an axis that is made from a value
/// (<see cref="BuiltInSources.Settings.Smoothing"/>). A profile with one has <see cref="ProfileDocument.SmoothingFormatVersion"/>.
/// </summary>
[SettingsOf(typeof(Smoothing))]
public sealed record SmoothingDto : ModifierDto
{
	internal const string Kind = "smoothing";

	public double? IgnoreSpikesMs { get; init; }
	public double? OverMs { get; init; }

	/// <summary>From 0 to 1.</summary>
	public double? FollowFastMoves { get; init; }

	public double? FallingMs { get; init; }
	public double? FullTravelMs { get; init; }

	internal Smoothing ToSmoothing(string? id)
	{
		var usual = new Smoothing();
		return new()
		{
			Id = id,
			IgnoreSpikes = Time(IgnoreSpikesMs) ?? usual.IgnoreSpikes,
			Over = Time(OverMs) ?? usual.Over,
			FollowFastMoves = FollowFastMoves ?? usual.FollowFastMoves,
			Falling = Time(FallingMs),
			// 0 is how the page says that there is no limit.
			FullTravel = FullTravelMs is 0.0 ? null : Time(FullTravelMs),
		};

		static TimeSpan? Time(double? milliseconds) => milliseconds is { } value ? TimeSpan.FromMilliseconds(value) : null;
	}

	/// <summary>Only what is not as usual.</summary>
	internal static SmoothingDto Of(Smoothing smoothing)
	{
		var usual = new Smoothing();
		return new()
		{
			IgnoreSpikesMs = Time(smoothing.IgnoreSpikes, usual.IgnoreSpikes),
			OverMs = Time(smoothing.Over, usual.Over),
			FollowFastMoves = smoothing.FollowFastMoves == usual.FollowFastMoves ? null : smoothing.FollowFastMoves,
			FallingMs = smoothing.Falling == smoothing.Over ? null : smoothing.Falling?.TotalMilliseconds,
			FullTravelMs = Time(smoothing.FullTravel ?? TimeSpan.Zero, TimeSpan.Zero),
		};

		static double? Time(TimeSpan value, TimeSpan usual) => value == usual ? null : value.TotalMilliseconds;
	}
}

/// <inheritdoc cref="WhenButtonPressedAxisModifier"/>
public sealed record WhenPressedDto : ModifierDto
{
	public required ImmutableArray<ButtonSourceDto> Buttons { get; init; }
	public ModifierDto? Pressed { get; init; }
	public ModifierDto? NotPressed { get; init; }
	public WhenButtonPressedStateful? Stateful { get; init; }
}

/// <summary>Ignores its input and reads another axis instead.</summary>
public sealed record AxisValueDto : ModifierDto
{
	public required AxisSourceDto Source { get; init; }
	public ModifierDto? Modifier { get; init; }
}

/// <summary>
/// Several modifiers one after the other: each one gets what the one before it gives. A profile with one has
/// <see cref="ProfileDocument.ChainFormatVersion"/>.
/// </summary>
public sealed record ModifierChainDto : ModifierDto
{
	internal const string Kind = "chain";

	/// <summary>In the order in which they apply. One alone is written without the list, see <see cref="Of"/>.</summary>
	public required ImmutableArray<ModifierDto> Steps { get; init; }

	/// <summary>The modifier for these steps: null for none, a single one as it is, and a list only for several.</summary>
	public static ModifierDto? Of(ImmutableArray<ModifierDto> steps) => steps.OrEmpty() switch
	{
		[] => null,
		[var only] => only,
		var several => new ModifierChainDto { Steps = several },
	};
}

/// <summary>
/// A modifier written in C# outside the library. Kept when saving, but only a program that contains
/// the type can run it.
/// </summary>
public sealed record CustomModifierDto : ModifierDto, ICustomDto
{
	public required string Type { get; init; }

	/// <summary>
	/// The id of an entry in <see cref="ProfileDocument.Packages"/>. Not set: the type comes from the
	/// custom projects.
	/// </summary>
	public string? Package { get; init; }
	public required JsonObject Values { get; init; }
}

/// <summary>A modifier that could not be written when a script was exported. Shown, but never run.</summary>
public sealed record UnsupportedModifierDto : ModifierDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }
}

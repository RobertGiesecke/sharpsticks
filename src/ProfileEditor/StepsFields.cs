using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The steps of an axis, as the page and the comparison of versions call them and their settings.</summary>
public static class StepsFields
{
	public const string MoreLabel = "For each step up";
	public const string LessLabel = "For each step down";

	private static readonly AxisStepsOptions _Usual = new();

	public static readonly ItemField<StepsRouteDto> Every = new("Every", static (_, steps) => AxisModifierFields.Percent(EveryOf(steps)));
	public static readonly NumberField Margin = new("Margin", new ZoneSettings().Margin);
	public static readonly NumberField Pulse = new("Press for, ms", new ZoneSettings().PulseMs);
	public static readonly ItemField<StepsRouteDto> More = new(MoreLabel, static (document, steps) => Name(document, steps.More));
	public static readonly ItemField<StepsRouteDto> Less = new(LessLabel, static (document, steps) => Name(document, steps.Less));

	public static double EveryOf(StepsRouteDto steps) => steps.Every ?? _Usual.Every;

	/// <summary>How many steps the whole travel has.</summary>
	public static int CountOf(StepsRouteDto steps) => (int)Math.Round(1.0 / Math.Clamp(EveryOf(steps), 0.001, 1.0));

	/// <summary>In a few words, for lists.</summary>
	public static string Say(StepsRouteDto steps) => $"every {AxisModifierFields.Percent(EveryOf(steps))}";

	/// <summary>The field of a setting, as the profile calls it. Null for what has none of its own.</summary>
	internal static string? IdOf(string setting) => setting switch
	{
		"every" => "steps-every",
		"margin" => "steps-margin",
		"pulseMs" => "steps-pulse",
		StepsRouteDto.MorePath => "steps-more",
		StepsRouteDto.LessPath => "steps-less",
		_ => null,
	};

	internal static IEnumerable<ButtonTargetDto> Targets(StepsRouteDto steps) => new[] { steps.More, steps.Less }.OfType<ButtonTargetDto>();

	private static string Name(ProfileDocument document, ButtonTargetDto? target) => target is null ? RouteText.NoOutput : new RouteText(document).Target(target).Full;
}

using SharpSticks.Config;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The settings of a blend, and that of "only while a button is held", as the page and the comparison of versions call them.</summary>
public static class BlendFields
{
	private static readonly BlendedAxisCurve _Usual = new() { NormalCurve = new AxisCurve(), PrecisionCurve = new AxisCurve(), ModifierAxes = [] };

	public static readonly FlagField Holds = new("Hold the value while the lever moves", _Usual.Stateful);
	public static readonly NumberField FadesFrom = new("Fades from", _Usual.OffsetFadeStart);
	public static readonly NumberField FadesTo = new("Fades to", _Usual.OffsetFadeEnd);
	public static readonly NumberField Smoothing = new("Smooth lever, ms", _Usual.LeverSmoothingTimeConstant.TotalMilliseconds);

	/// <summary>The two sides are called as their tabs are.</summary>
	public static readonly ChoiceField<WhenButtonPressedStateful> HoldsOnButton = new("Hold the value", WhenButtonPressedStateful.None,
	[
		(WhenButtonPressedStateful.None, "No"),
		(WhenButtonPressedStateful.WhenPressed, "While held"),
		(WhenButtonPressedStateful.WhenNotPressed, "While not held"),
		(WhenButtonPressedStateful.Both, "Both"),
	]);

	/// <summary>A setting and the start of the id of its field. The end says which part of the modifier it is in.</summary>
	/// <param name="modifier">What has the setting.</param>
	/// <param name="setting">Its name in a profile.</param>
	/// <returns>Null if it isn't one of these.</returns>
	public static (SettingField Field, string Id)? Find(ModifierDto? modifier, string setting) => (modifier, setting) switch
	{
		(BlendedCurveDto, "stateful") => (Holds, "blend-holds"),
		(BlendedCurveDto, "offsetFadeStart") => (FadesFrom, "blend-fades-from"),
		(BlendedCurveDto, "offsetFadeEnd") => (FadesTo, "blend-fades-to"),
		(BlendedCurveDto, "leverSmoothingMs") => (Smoothing, "blend-smooth"),
		(BlendedCurveDto, "factorLow") => (SettingFields.ShareAtRest, "blend-share-rest"),
		(BlendedCurveDto, "factorHigh") => (SettingFields.ShareWhenPulled, "blend-share-pulled"),
		(BlendedCurveDto, "restThreshold") => (SettingFields.AtRestUpTo, "blend-rest"),
		(BlendedCurveDto, "offsetDecayMs") => (SettingFields.FadeTime, "blend-fade-time"),
		(WhenPressedDto, "stateful") => (HoldsOnButton, "stage-hold"),
		(SmoothingDto, _) => SmoothingFields.Find(setting),
		_ => AxisModifierFields.Find(modifier, setting),
	};

	/// <summary>Whether a setting can be one of these, without looking for what has it.</summary>
	internal static bool IsName(string setting) => setting is "stateful" or "offsetFadeStart" or "offsetFadeEnd" or "leverSmoothingMs" or "factorLow" or "factorHigh" or "restThreshold" or "offsetDecayMs"
		|| SmoothingFields.Find(setting) is not null || AxisModifierFields.IsName(setting);
}
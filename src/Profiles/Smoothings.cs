namespace SharpSticks.Profiles;

/// <summary>What there is to know about what a profile smooths.</summary>
public static class Smoothings
{
	/// <summary>Finds out whether there is any, because an app from before can't read that.</summary>
	internal static bool IsIn(ProfileDocument document) =>
		document.Outputs?.Values.Any(static output => output.Smoothed is { IsEmpty: false }) == true
		|| document.Computed?.Values.Any(static source => BuiltInSources.IsAxis(source) && source.Settings.ContainsKey(BuiltInSources.Settings.Smoothing)) == true
		|| new ModifierSearch(SmoothingDto.Kind, static modifier => modifier is SmoothingDto).IsIn(document);

	/// <summary>That of an output axis.</summary>
	public static SmoothingDto? Of(ProfileDocument document, AxisTargetDto target) => document.Outputs?.GetValueOrDefault(target.Output)?.SmoothingOf(target.Axis);

	/// <summary>The same numbers, whatever is written down of them.</summary>
	public static bool AreSame(SmoothingDto? one, SmoothingDto? other) =>
		one is null || other is null ? one is null && other is null : SmoothingDto.Of(one.ToSmoothing(null)) == SmoothingDto.Of(other.ToSmoothing(null));

	/// <summary>The two output axes of a fine axis, if they aren't smoothed in the same way: then the two don't add up while they move.</summary>
	internal static bool Differ(ProfileDocument document, FineAxisRouteDto fine) => !AreSame(Of(document, fine.Coarse), Of(document, fine.Fine));
}

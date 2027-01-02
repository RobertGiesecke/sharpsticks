using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where an output axis is when the profile starts, until something moves it.</summary>
public static class AtStart
{
	public const string Label = "At the start";
	private const string NotSet = "not set";

	public static string Of(double? position) => position is { } at ? DetailsText.Short(at) : NotSet;

	public static double? Of(OutputDto? output, Axis axis) =>
		output?.AtStart?.Where(entry => ControlNames.TryParseAxis(entry.Key, out var known) && known == axis).Select(static entry => (double?)entry.Value).FirstOrDefault();

	/// <summary>Null takes it back. Nothing stays in the file then.</summary>
	public static ProfileDocument With(ProfileDocument document, AxisTargetDto target, double? position)
	{
		if (document.Outputs?.GetValueOrDefault(target.Output) is not { } output)
		{
			return document;
		}

		var all = output.AtStart ?? ImmutableSortedDictionary<string, double>.Empty;
		var name = target.Axis.ToString();
		var key = all.Keys.FirstOrDefault(key => ControlNames.TryParseAxis(key, out var known) && known == target.Axis) ?? char.ToLowerInvariant(name[0]) + name[1..];
		all = position is { } at ? all.SetItem(key, Math.Clamp(at, -1.0, 1.0)) : all.Remove(key);
		return document with { Outputs = document.Outputs.SetItem(target.Output, output with { AtStart = all.IsEmpty ? null : all }) };
	}
}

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

	/// <summary>All output axes that have to be smoothed in the same way as this one, with itself as the first: those of a fine axis belong together.</summary>
	public static ImmutableArray<AxisTargetDto> Together(ProfileDocument document, AxisTargetDto target)
	{
		var found = ImmutableArray.CreateBuilder<AxisTargetDto>();
		found.Add(target);
		// One of the two can be an output of another fine axis as well, such as in another mode.
		for (var index = 0; index < found.Count; index++)
		{
			foreach (var fine in document.Routes.OrEmpty().OfType<FineAxisRouteDto>())
			{
				if (fine.Coarse == found[index] || fine.Fine == found[index])
				{
					var other = fine.Coarse == found[index] ? fine.Fine : fine.Coarse;
					if (!found.Contains(other))
					{
						found.Add(other);
					}
				}
			}
		}

		return found.DrainToImmutable();
	}

	/// <summary>The profile with another smoothing for some output axes.</summary>
	/// <param name="smoothing">Null for none.</param>
	public static ProfileDocument With(ProfileDocument document, ImmutableArray<AxisTargetDto> targets, SmoothingDto? smoothing)
	{
		foreach (var target in targets)
		{
			if (document.Outputs?.GetValueOrDefault(target.Output) is not { } output)
			{
				continue;
			}

			var all = output.Smoothed ?? ImmutableSortedDictionary<string, SmoothingDto>.Empty;
			var key = all.Keys.FirstOrDefault(name => ControlNames.TryParseAxis(name, out var axis) && axis == target.Axis) ?? ControlNames.Of(target.Axis);
			all = smoothing is null ? all.Remove(key) : all.SetItem(key, smoothing);
			document = document with { Outputs = document.Outputs.SetItem(target.Output, output with { Smoothed = all.IsEmpty ? null : all }) };
		}

		return document;
	}

	/// <summary>The two output axes of a fine axis, if they aren't smoothed in the same way: then the two don't add up while they move.</summary>
	internal static bool Differ(ProfileDocument document, FineAxisRouteDto fine) => !AreSame(Of(document, fine.Coarse), Of(document, fine.Fine));
}

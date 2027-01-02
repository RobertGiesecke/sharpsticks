using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which modifier of a route is meant: the whole one, or one side of its blend.</summary>
public enum ModifierPart
{
	Whole,
	Normal,
	Precision,
}

/// <summary>An entry of the profile's shared modifiers, as the lists show it.</summary>
public sealed record SharedModifier
{
	public required string Id { get; init; }
	public required string Name { get; init; }
	public required ModifierDto Modifier { get; init; }

	/// <summary>How many routes use it, also through another shared one.</summary>
	public required int Uses { get; init; }

	/// <summary>What has it itself.</summary>
	public required SharedUses Used { get; init; }

	/// <summary>Nothing refers to it, also no other shared modifier and no setting of a custom type.</summary>
	public bool IsUnused => Used.IsNone;

	/// <summary>Only a plain curve can be one side of a blend here.</summary>
	public bool IsCurve => Modifier is CurveDto;

	public string UsesText => IsUnused ? "Not used."
		: Uses == 0 ? "Not used by a route, but by another shared modifier or a setting."
		: Uses == 1 ? "Used by 1 route."
		: $"Used by {Uses} routes.";
}

/// <summary>Gives modifiers of routes a name, so that several routes can use the same one, and takes that back.</summary>
public static class SharedModifiers
{
	/// <summary>All shared modifiers by name.</summary>
	public static ImmutableArray<SharedModifier> Of(ProfileDocument document)
	{
		if (document.Curves is not { IsEmpty: false } curves)
		{
			return [];
		}

		return [..curves.Select(entry => new SharedModifier
		{
			Id = entry.Key,
			Name = Name(document, entry.Value),
			Modifier = entry.Value,
			Uses = DetailsCurves.Uses(document, entry.Key),
			Used = SharedReferences.Of(document, entry.Key),
		}).OrderBy(static entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)];
	}

	public static string Name(ProfileDocument document, ModifierDto modifier) => modifier.Name ?? RouteModifier.Shape(document, modifier);

	/// <summary>Why a shared modifier can't have this name. Null if it can.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="name">What the user typed.</param>
	/// <param name="id">The entry to rename. Null for a new one.</param>
	public static string? NameProblem(ProfileDocument document, string name, string? id = null)
	{
		name = name.Trim();
		return name.Length == 0 ? "Enter a name."
			: IsTaken(document, name, id) ? $"Another shared modifier is named “{name}”."
			: null;
	}

	/// <summary>The name itself, or with a number after it if another shared modifier has it.</summary>
	public static string FreeName(ProfileDocument document, string name)
	{
		var free = name;
		for (var number = 2; IsTaken(document, free, null); number++)
		{
			free = $"{name} {number}";
		}

		return free;
	}

	/// <summary>One more shared modifier, which nothing uses yet.</summary>
	public static ProfileDocument With(ProfileDocument document, string id, ModifierDto modifier, string name) => document with
	{
		Curves = (document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty).Add(id, modifier with { Name = name.Trim(), AutoName = null }),
	};

	public static ProfileDocument Rename(ProfileDocument document, string id, string name) =>
		document.Curves?.GetValueOrDefault(id) is { } modifier && modifier.Name != name.Trim()
			? DetailsCurves.WithShared(document, id, modifier with { Name = name.Trim(), AutoName = null })
			: document;

	/// <summary>A copy of a shared modifier for one place alone. Shared ones inside of it stay shared.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="modifier">What is in that place now.</param>
	/// <param name="name">Tells the copy from the shared one, such as the name of the route's input.</param>
	/// <returns>The same modifier if it is no shared one.</returns>
	public static ModifierDto? Copy(ProfileDocument document, ModifierDto? modifier, string name) => modifier is CurveReferenceDto && Resolve(document, modifier) is { } shared
		? shared with { Name = shared.Name is { } before ? $"{before} ({name})" : null, AutoName = null }
		: modifier;

	/// <summary>Removes a shared modifier. One that something still refers to stays.</summary>
	public static ProfileDocument Remove(ProfileDocument document, string id)
	{
		if (document.Curves?.ContainsKey(id) != true || !SharedReferences.Of(document, id).IsNone)
		{
			return document;
		}

		var left = document.Curves.Remove(id);
		return document with { Curves = left.IsEmpty ? null : left };
	}

	/// <summary>What a reference leads to. Null if it is missing.</summary>
	public static ModifierDto? Resolve(ProfileDocument document, ModifierDto? modifier)
	{
		// Entries that refer to each other in a circle are a problem the validator reports.
		for (var depth = 0; modifier is CurveReferenceDto reference; depth++)
		{
			modifier = depth > 8 ? null : document.Curves?.GetValueOrDefault(reference.Curve);
		}

		return modifier;
	}

	private static bool IsTaken(ProfileDocument document, string name, string? id) => document.Curves?.Any(entry =>
		!ProfileIds.Comparer.Equals(entry.Key, id) && string.Equals(Name(document, entry.Value), name, StringComparison.CurrentCultureIgnoreCase)) == true;

	/// <summary>A copy with the same values, which nothing uses yet.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="id">The one to copy.</param>
	/// <param name="copyId">The id of the copy.</param>
	public static ProfileDocument Duplicate(ProfileDocument document, string id, string copyId) =>
		document.Curves?.GetValueOrDefault(id) is { } modifier ? With(document, copyId, modifier, FreeName(document, Name(document, modifier))) : document;

	/// <summary>Exchanges what a shared modifier is, for everything that uses it. Its name stays.</summary>
	/// <param name="modifier">Null is a straight line.</param>
	public static ProfileDocument Put(ProfileDocument document, string id, ModifierDto? modifier)
	{
		if (document.Curves?.GetValueOrDefault(id) is not { } before)
		{
			return document;
		}

		// A name for another one would be no modifier of its own, so it gets a copy.
		var own = Resolve(document, modifier) ?? new CurveDto();
		return DetailsCurves.WithShared(document, id, own with { Name = before.Name, AutoName = before.AutoName });
	}
}
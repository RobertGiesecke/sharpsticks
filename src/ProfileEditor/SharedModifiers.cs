using System.Collections.Immutable;
using System.Text.Json;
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

	/// <summary>How many routes use it.</summary>
	public required int Uses { get; init; }

	/// <summary>Nothing refers to it, also no other shared modifier and no setting of a custom type.</summary>
	public required bool IsUnused { get; init; }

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

		var found = curves.Select(entry => new SharedModifier
		{
			Id = entry.Key,
			Name = Name(document, entry.Value),
			Modifier = entry.Value,
			Uses = DetailsCurves.Uses(document, entry.Key),
			IsUnused = false,
		}).ToList();
		if (found.Exists(static entry => entry.Uses == 0))
		{
			var referred = Referred(document);
			found = found.ConvertAll(entry => entry with { IsUnused = entry.Uses == 0 && !referred.Contains(entry.Id) });
		}

		return [..found.OrderBy(static entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)];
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

	/// <summary>The modifier a part of the route has of its own. Null if it is shared already, or can't be shared.</summary>
	public static ModifierDto? Own(ProfileDocument document, RouteDto route, ModifierPart part)
	{
		if (!RouteModifier.Has(route))
		{
			return null;
		}

		var modifier = RouteModifier.Get(route);
		if (part != ModifierPart.Whole)
		{
			if (Resolve(document, modifier) is not BlendedCurveDto blend)
			{
				return null;
			}

			modifier = part == ModifierPart.Precision ? blend.Precision : blend.Normal;
		}

		return modifier is CurveReferenceDto or IUnsupportedDto ? null : modifier ?? new CurveDto();
	}

	/// <summary>Moves a modifier of the route to the shared ones. What the route does stays the same.</summary>
	public static ProfileDocument Share(ProfileDocument document, string routeId, ModifierPart part, string id, string name)
	{
		if (document.Routes.OrEmpty().FirstOrDefault(route => route.Id == routeId) is not { } route || Own(document, route, part) is not { } own)
		{
			return document;
		}

		document = With(document, id, own, name);
		var reference = new CurveReferenceDto { Curve = id };
		if (part == ModifierPart.Whole)
		{
			return WithModifier(document, routeId, reference);
		}

		var modifier = RouteModifier.Get(route);
		return WithBlend(document, routeId, modifier, DetailsCurves.WithSide((BlendedCurveDto)Resolve(document, modifier)!, part == ModifierPart.Precision, reference));
	}

	/// <summary>One more shared modifier, which nothing uses yet.</summary>
	public static ProfileDocument With(ProfileDocument document, string id, ModifierDto modifier, string name) => document with
	{
		Curves = (document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty).Add(id, modifier with { Name = name.Trim(), AutoName = null }),
	};

	// The blend can be a shared one itself. Then it changes for all of its routes.
	private static ProfileDocument WithBlend(ProfileDocument document, string routeId, ModifierDto? before, BlendedCurveDto changed) =>
		before is CurveReferenceDto shared ? DetailsCurves.WithShared(document, shared.Curve, changed) : WithModifier(document, routeId, changed);

	public static ProfileDocument Rename(ProfileDocument document, string id, string name) =>
		document.Curves?.GetValueOrDefault(id) is { } modifier && modifier.Name != name.Trim()
			? DetailsCurves.WithShared(document, id, modifier with { Name = name.Trim(), AutoName = null })
			: document;

	/// <summary>
	/// Gives the route its own copy of what it shares, or the blend its own copy of a shared curve. A blend
	/// that is shared itself stays shared then, so the copy counts for all of its routes, like every other
	/// change inside it.
	/// </summary>
	/// <param name="document">The profile.</param>
	/// <param name="routeId">The route.</param>
	/// <param name="part">What is copied. Shared curves inside a copied blend stay shared.</param>
	/// <param name="input">The name of the route's input. It tells the copy from the shared one.</param>
	public static ProfileDocument MakeUnique(ProfileDocument document, string routeId, ModifierPart part, string input)
	{
		if (document.Routes.OrEmpty().FirstOrDefault(route => route.Id == routeId) is not { } route)
		{
			return document;
		}

		var modifier = RouteModifier.Get(route);
		if (part == ModifierPart.Whole)
		{
			return Copy(modifier) is { } copy ? WithModifier(document, routeId, copy) : document;
		}

		if (Resolve(document, modifier) is not BlendedCurveDto blend)
		{
			return document;
		}

		var isPrecision = part == ModifierPart.Precision;
		return WithBlend(document, routeId, modifier, DetailsCurves.WithSide(blend, isPrecision, Copy(isPrecision ? blend.Precision : blend.Normal)));

		ModifierDto? Copy(ModifierDto? modifier) => modifier is CurveReferenceDto && Resolve(document, modifier) is { } shared
			? shared with { Name = shared.Name is { } name ? $"{name} ({input})" : null, AutoName = null }
			: modifier;
	}

	/// <summary>Removes a shared modifier. One that something still refers to stays.</summary>
	public static ProfileDocument Remove(ProfileDocument document, string id)
	{
		if (document.Curves?.ContainsKey(id) != true || Referred(document).Contains(id))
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

	private static ProfileDocument WithModifier(ProfileDocument document, string routeId, ModifierDto modifier) =>
		RouteModifier.Replace(document, routeId, route => RouteModifier.Set(route, modifier));

	private static bool IsTaken(ProfileDocument document, string name, string? id) => document.Curves?.Any(entry =>
		!ProfileIds.Comparer.Equals(entry.Key, id) && string.Equals(Name(document, entry.Value), name, StringComparison.CurrentCultureIgnoreCase)) == true;

	/// <summary>Everything a reference names. They can be anywhere, also in the settings of custom types, and the text has them all.</summary>
	private static HashSet<string> Referred(ProfileDocument document)
	{
		var found = new HashSet<string>(ProfileIds.Comparer);
		using var json = JsonDocument.Parse(ProfileJson.Write(document with { Devices = null, Outputs = null, Ui = null }));
		Collect(json.RootElement);
		return found;

		void Collect(JsonElement element)
		{
			if (element.ValueKind == JsonValueKind.Array)
			{
				foreach (var item in element.EnumerateArray())
				{
					Collect(item);
				}
			}
			else if (element.ValueKind == JsonValueKind.Object)
			{
				foreach (var property in element.EnumerateObject())
				{
					if (property.Value.ValueKind == JsonValueKind.String && property.NameEquals("curve"))
					{
						found.Add(property.Value.GetString()!);
					}
					else
					{
						Collect(property.Value);
					}
				}
			}
		}
	}
}

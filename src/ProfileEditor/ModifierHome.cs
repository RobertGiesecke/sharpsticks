using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the modifier is that the details show: in a route, or under its own name in the tab Modifiers. The parts that change it know no more than this.</summary>
public sealed record ModifierHome
{
	/// <summary>The id of the route or of the shared modifier. Changes of one field one after the other are one step to undo as long as it is the same.</summary>
	public required string Owner { get; init; }

	/// <summary>Null for a shared modifier by itself.</summary>
	public string? RouteId { get; init; }

	/// <summary>Where it is in the file, such as <c>routes[0].modifier</c>.</summary>
	public required string Path { get; init; }

	/// <summary>What a copy of a shared modifier that is made here gets behind its name, and what one is called that is shared from here.</summary>
	public required string Name { get; init; }

	/// <summary>What is there in a profile: a reference for a shared one.</summary>
	public required Func<ProfileDocument, ModifierDto?> Get { get; init; }

	/// <summary>Puts another modifier there. Null is a straight line.</summary>
	public required Func<ProfileDocument, ModifierDto?, ProfileDocument> Put { get; init; }

	/// <summary>What is there as a part of something that is put in its place, such as the normal side of a new blend. A shared one can't have itself inside, so it goes on without its name.</summary>
	public ModifierDto? GetAsPart(ProfileDocument document) => Get(document) is var modifier && RouteId is not null ? modifier
		: SharedModifiers.Resolve(document, modifier) is { } own ? own with { Name = null, AutoName = null } : null;

	/// <param name="input">The name of its input.</param>
	public static ModifierHome OfRoute(ProfileDocument document, RouteDto route, string input) => new()
	{
		Owner = route.Id,
		RouteId = route.Id,
		Path = $"routes[{document.Routes.OrEmpty().IndexOf(route).ToString(CultureInfo.InvariantCulture)}].modifier",
		Name = input,
		Get = now => now.Routes.OrEmpty().FirstOrDefault(other => other.Id == route.Id) is { } current ? RouteModifier.Get(current) : null,
		Put = (now, modifier) => RouteModifier.Replace(now, route.Id, current => RouteModifier.Set(current, modifier)),
	};

	/// <summary>What is put there gets the name of the shared one, so everything that uses it has it.</summary>
	public static ModifierHome OfShared(ProfileDocument document, string id)
	{
		var reference = new CurveReferenceDto { Curve = id };
		return new()
		{
			Owner = id,
			Path = $"curves.{id}",
			Name = SharedModifiers.Name(document, document.Curves![id]),
			Get = now => now.Curves?.ContainsKey(id) == true ? reference : null,
			Put = (now, modifier) => SharedModifiers.Put(now, id, modifier),
		};
	}

	/// <summary>Puts another modifier into one side of a blend that is here. In a shared blend it changes for everything that uses that.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="shape">What is here now.</param>
	/// <param name="precision">The precision side, and not the normal one. Without a blend there is only one.</param>
	/// <param name="modifier">Null is a straight line.</param>
	public ProfileDocument WithSide(ProfileDocument document, DetailsShape shape, bool precision, ModifierDto? modifier) =>
		shape.Blend is { } blend ? WithBlend(document, shape, DetailsCurves.WithSide(blend, precision, modifier)) : Put(document, modifier);

	/// <summary>The blend that is here with other settings.</summary>
	public ProfileDocument WithBlend(ProfileDocument document, DetailsShape shape, BlendedCurveDto changed) =>
		shape.BlendId is { } id ? DetailsCurves.WithShared(document, id, changed) : Put(document, changed);
}
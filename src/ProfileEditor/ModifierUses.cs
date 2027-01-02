using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What uses a shared modifier, as lines that go there.</summary>
public static class ModifierUses
{
	/// <summary>The routes first, then other shared modifiers, then settings of extensions. Only what has it itself.</summary>
	public static List<ControlUse> Of(Workspace work, string id)
	{
		var document = work.Document;
		var text = new RouteText(document);
		var used = SharedReferences.Of(document, id);
		var counted = used.Routes.ToHashSet(ProfileIds.Comparer);
		return
		[
			..document.Routes.OrEmpty().Where(route => used.Routes.Contains(route.Id)).Select(route => new ControlUse(route.Id, text.Title(route), PlaceOf(work, route, id))
			{
				Route = route,
				End = text.Outputs(route) is { IsEmpty: false } outputs ? Endpoint.Join([text.Line(route).Input, ..outputs], ", ") : text.Line(route).Input,
			}),
			..used.Modifiers.Select(other => new ControlUse(other, $"Modifier {SharedModifiers.Name(document, document.Curves![other])} ({Through(other)})", PlaceText.OfModifier(work, other))),
			..used.Settings.Select(path => PlaceText.OfPath(work, path) is ({ } name, { } place) ? new ControlUse(path, name, place) { Detail = TypeOf(work, path) } : null).OfType<ControlUse>(),
		];

		// Every route counts once, so that the lines add up to what a change here changes.
		string Through(string other)
		{
			var routes = document.Routes.OrEmpty().Where(route => DetailsCurves.IsUsedBy(document, route, other)).ToList();
			var more = routes.Count(route => counted.Add(route.Id));
			return more > 0 ? SharedUses.Count(more, "route") : routes.Count > 0 ? "no other route" : "no route";
		}
	}

	/// <summary>Where the route has it, with that part opened.</summary>
	public static Place PlaceOf(Workspace work, RouteDto route, string id) => new()
	{
		Profile = work.ProfileId, Mode = route.Layer, Route = route.Id, Stage = DetailsCurves.StageOf(work.Document, route, id),
	};

	/// <summary>The one that a menu goes to: in the selected mode if it is used there.</summary>
	public static RouteDto? RouteOf(Workspace work, string id)
	{
		var routes = work.Document.Routes.OrEmpty().Where(route => DetailsCurves.IsUsedBy(work.Document, route, id)).ToList();
		return routes.FirstOrDefault(route => route.Layer == work.Layer.Id) ?? routes.FirstOrDefault();
	}

	/// <summary>The extension type whose setting it is. Null for the steps of a mode.</summary>
	private static string? TypeOf(Workspace work, string path)
	{
		var document = work.Document;
		var parts = path.Split('.', '[', ']');
		var (type, package) = parts[0] switch
		{
			ComputedInputs.Group when document.Computed?.GetValueOrDefault(path[(path.IndexOf('.') + 1)..]) is { } source => (source.Type, source.Package),
			ValueOutputEdits.Part when int.TryParse(parts[1], out var index) && ValueOutputEdits.All(document).ElementAtOrDefault(index) is { } output => (output.Type, output.Package),
			_ => (null, null),
		};
		return type is null ? null : CustomText.Name(work, type, package);
	}
}
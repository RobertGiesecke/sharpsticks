namespace SharpSticks.Profiles;

/// <summary>Something from a file of another program that a profile doesn't have, and where it belongs.</summary>
public sealed record NotImportedPart
{
	/// <summary>What the other program calls it.</summary>
	public required string Name { get; init; }

	/// <summary>The reason, as a sentence.</summary>
	public required string Why { get; init; }

	/// <summary>Where it is in the profile, as in a <see cref="ProfileProblem"/>.</summary>
	public required string Path { get; init; }

	/// <summary>The mode that it belongs to. Null: to the whole profile.</summary>
	public string? Layer { get; init; }
}

/// <summary>
/// What an importer of another program's files couldn't take over. It is kept where it belongs until the user removes it: a route or a step as
/// <see cref="UnsupportedRouteDto"/> or <see cref="UnsupportedActionDto"/>, and everything else as an <see cref="OriginNoteDto"/>.
/// What a script had and a profile can't do is no part of this, because the profile wouldn't do the same without it.
/// </summary>
public static class NotImported
{
	/// <summary>The problem of each, a warning.</summary>
	public const string Code = "not-imported";

	public static ImmutableArray<NotImportedPart> In(ProfileDocument document)
	{
		var found = ImmutableArray.CreateBuilder<NotImportedPart>();
		var notes = document.Origin?.Notes.OrEmpty() ?? [];
		for (var index = 0; index < notes.Length; index++)
		{
			// An importer can also only say what it is.
			if ((notes[index].Name ?? (document.Origin?.Program is null ? null : notes[index].Text ?? notes[index].Code)) is { } name)
			{
				found.Add(new() { Name = name, Why = notes[index].Name is null ? string.Empty : notes[index].Text ?? string.Empty, Path = $"origin.notes[{index}]", Layer = notes[index].Layer });
			}
		}

		var layers = document.Layers.OrEmpty();
		for (var index = 0; index < layers.Length; index++)
		{
			Add(layers[index].OnActivated, $"layers[{index}].onActivated", layers[index].Id);
			Add(layers[index].OnDeactivated, $"layers[{index}].onDeactivated", layers[index].Id);
		}

		var routes = document.Routes.OrEmpty();
		for (var index = 0; index < routes.Length; index++)
		{
			switch (routes[index])
			{
				case UnsupportedRouteDto { Why: { } why } route:
					found.Add(new() { Name = route.Description, Why = why, Path = $"routes[{index}]", Layer = route.Layer });
					break;
				case MacroRouteDto macro:
					Add(macro.OnPress, $"routes[{index}].onPress", macro.Layer);
					Add(macro.OnRelease, $"routes[{index}].onRelease", macro.Layer);
					break;
			}
		}

		return found.ToImmutable();

		void Add(ImmutableArray<MacroActionDto>? steps, string path, string layer)
		{
			for (var index = 0; index < steps.OrEmpty().Length; index++)
			{
				if (steps.OrEmpty()[index] is UnsupportedActionDto { Why: { } why } step)
				{
					found.Add(new() { Name = step.Description, Why = why, Path = $"{path}[{index}]", Layer = layer });
				}
			}
		}
	}

	/// <summary>"'Tempo' of Joystick Gremlin was not imported. The reason."</summary>
	public static string Text(ProfileDocument document, NotImportedPart part) =>
		$"'{part.Name}'{(document.Origin?.Program is { Length: > 0 } program ? $" of {program}" : null)} was not imported. {part.Why}".TrimEnd();
}

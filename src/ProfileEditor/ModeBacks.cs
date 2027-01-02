using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The buttons that go back to the mode before. They belong to no mode, as they lead somewhere else each time, so the setup of
/// every mode shows them.
/// </summary>
public static class ModeBacks
{
	public static ImmutableArray<PreviousLayerDto> Of(ProfileDocument document) => [..document.LayerControls.OrEmpty().OfType<PreviousLayerDto>()];

	public static string FieldId(int index) => string.Create(CultureInfo.InvariantCulture, $"mode-back-{index}");

	/// <summary>The id of the field of anything that switches modes, in the setup of a mode. Null if it isn't there.</summary>
	public static string? FieldOf(ProfileDocument document, string modeId, LayerControlDto control) => control is PreviousLayerDto back
		? Of(document).IndexOf(back) is >= 0 and var number ? FieldId(number) : null
		: ModeTree.Controls(document, modeId).IndexOf(control) is >= 0 and var at ? string.Create(CultureInfo.InvariantCulture, $"mode-button-{at}") : null;

	/// <summary>A button that goes back, or another one for such an entry. A button goes back only once.</summary>
	/// <param name="controlId">The entry whose button changes. Null adds one.</param>
	public static ProfileDocument SetButton(ProfileDocument document, string? controlId, ButtonSourceDto source)
	{
		var controls = document.LayerControls.OrEmpty();
		if (Of(document).FirstOrDefault(back => back.Source == source) is { } same)
		{
			return controlId is null || ProfileIds.Comparer.Equals(same.Id, controlId) ? document : ModeEdits.RemoveButton(document, string.Empty, controlId);
		}

		var index = controls.IndexOf(controls.FirstOrDefault(control => control is PreviousLayerDto && ProfileIds.Comparer.Equals(control.Id, controlId))!);
		return document with
		{
			LayerControls = index < 0
				? controls.Add(new PreviousLayerDto { Id = ModeEdits.NewId(document, "lc"), Source = source })
				: controls.SetItem(index, controls[index] with { Source = source }),
		};
	}

	/// <summary>A button that has switched to a mode goes back instead.</summary>
	public static ProfileDocument GoBack(ProfileDocument document, string id, string controlId) =>
		document.LayerControls.OrEmpty().FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, controlId)) is { Source: not ExpressionSourceDto } control and not PreviousLayerDto
			? SetButton(ModeEdits.RemoveButton(document, id, controlId), null, control.Source)
			: document;

	/// <summary>A button that has gone back switches to a mode instead.</summary>
	public static ProfileDocument GoTo(ProfileDocument document, string id, PreviousLayerDto back, bool cycle)
	{
		var hold = new HoldLayerDto { Id = back.Id, Source = back.Source, Layer = id };
		var changed = document with { LayerControls = document.LayerControls.OrEmpty().Replace(back, hold) };
		return cycle ? ModeEdits.SetHow(changed, id, hold.Id, cycle: true) : changed;
	}
}
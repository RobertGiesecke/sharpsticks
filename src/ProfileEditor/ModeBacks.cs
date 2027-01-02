using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The buttons that go back to the mode before. They belong to no mode, as they lead somewhere else each time and work in every one.
/// So they have one place: the setup of Main.
/// </summary>
public static class ModeBacks
{
	public static ImmutableArray<PreviousLayerDto> Of(ProfileDocument document) => [..document.LayerControls.OrEmpty().OfType<PreviousLayerDto>()];

	public static string FieldId(int index) => string.Create(CultureInfo.InvariantCulture, $"mode-back-{index}");

	/// <summary>The list that says when such a button counts.</summary>
	public static string WhenId(int index) => string.Create(CultureInfo.InvariantCulture, $"mode-back-when-{index}");

	/// <summary>The id of the field of anything that switches modes, in the setup of a mode. Null if it isn't there.</summary>
	public static string? FieldOf(ProfileDocument document, string modeId, LayerControlDto control) => control is PreviousLayerDto back
		? ProfileIds.IsMain(modeId) && Of(document).IndexOf(back) is >= 0 and var number ? FieldId(number) : null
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
}

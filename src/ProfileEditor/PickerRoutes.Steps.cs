using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// A route that presses something for each part of the travel of an axis: volume up and down from a lever.
public static partial class PickerRoutes
{
	public const string StepsText = "Steps…";

	/// <summary>Asks for what is pressed for each step up and each step down.</summary>
	public static PickerPage Steps(Workspace work, AxisSourceDto axis, Action? added = null) => AskSteps(work, new Picked<object>(axis), added);

	private static PickerItem Steps(Workspace work, Picked<object> source, Action? added) => new()
	{
		Text = StepsText, Reason = "a press for each part of the travel, such as volume up and down", Words = ["relative", "every", "volume", "encoder"],
		Group = SeveralHeading, KeepsHeading = true, IsAside = true, Choose = () => AskSteps(work, source, added),
		// The steps are parts of a travel, and a mouse has none.
		Refusal = source.Value is MouseAxisSourceDto ? new("needs a position") : source.Value is IUnsupportedDto ? new("input not imported") : null,
	};

	private static PickerPage AskSteps(Workspace work, Picked<object> source, Action? added)
	{
		return Ask("What is pressed for each step up?", "only steps down press something", more =>
			Ask("What is pressed for each step down?", more is null ? "for now, nothing is pressed" : "only steps up press something", less => Add(work, less ?? more ?? source, document => new StepsRouteDto
			{
				Id = "new", Layer = work.Layer.Id, Source = WithRange(document, (AxisSourceDto)source.Value), More = more?.Value as ButtonTargetDto, Less = less?.Value as ButtonTargetDto,
			}, added, source, more)));

		PickerPage Ask(string title, string without, Func<Picked<object>?, PickerPage?> done)
		{
			var page = PickerControls.Output(work, title, PickerControls.IsButton, done);
			return page with { Items = page.Items.Insert(0, WithoutOutput(without, () => done(null))) };
		}
	}
}

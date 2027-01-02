using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A steady movement of the mouse as the output of a button.</summary>
public static class MouseMoves
{
	/// <summary>In pixels per second: across a usual screen in about four seconds.</summary>
	public const double UsualSpeed = 500.0;

	private static readonly ImmutableArray<(double Direction, string Text)> _Ways =
	[
		(0.0, "up"), (90.0, "right"), (180.0, "down"), (270.0, "left"), (45.0, "up and right"), (135.0, "down and right"), (225.0, "down and left"), (315.0, "up and left"),
	];

	public static string Way(double direction) => _Ways.FirstOrDefault(way => way.Direction == direction).Text ?? string.Create(CultureInfo.InvariantCulture, $"towards {direction:0.#}°");

	/// <summary>The line among the outputs that leads to the question for the direction.</summary>
	/// <param name="current">The output that is replaced. Another direction keeps its speed.</param>
	/// <param name="done">Gets the output.</param>
	public static PickerItem Item(ButtonTargetDto? current, Func<Picked<object>, PickerPage?> done) => new()
	{
		Text = "Move the mouse", Sub = "steadily, for as long as the input is held", Group = "Mouse movement", Words = ["cursor", "pointer", "mouse speed"],
		Choose = () => Ask(current as MouseMoveTargetDto, done),
	};

	private static PickerPage Ask(MouseMoveTargetDto? current, Func<Picked<object>, PickerPage?> done) => new()
	{
		Title = "Move the mouse which way?",
		Items =
		[
			.._Ways.Select(way => new PickerItem
			{
				Text = $"{char.ToUpperInvariant(way.Text[0])}{way.Text[1..]}",
				Choose = () => done(new(new MouseMoveTargetDto { Direction = way.Direction, Speed = current?.Speed ?? UsualSpeed })),
			}),
		],
		InUse = current is null ? null : item => item.Text.Equals(Way(current.Direction), StringComparison.OrdinalIgnoreCase),
	};
}

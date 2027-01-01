using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>Marks what a possible circle goes through as read back on purpose, and takes the mark away again.</summary>
public static class ReadBackMarks
{
	/// <summary>What the page calls the marks.</summary>
	public const string Title = "Read back on purpose";

	internal const string UnusedCode = "readback.unused";
	private const string NumberedKey = "key:Key(0x";

	/// <summary>The control to mark, so that the warning about a possible circle goes away. Null for every other problem.</summary>
	public static ReadBackDto? Of(ProfileDocument document, ProfileProblem problem)
	{
		if (problem is { Code: FoundCircle.OutsideShown, Ids.IsDefault: false })
		{
			return problem.Ids.FirstOrDefault(static id => id.StartsWith(CircleControl.OutsideStart, StringComparison.Ordinal)) is { } state
				? new ReadBackOutsideDto { State = state[CircleControl.OutsideStart.Length..] }
				: null;
		}

		if (problem.Code != FoundCircle.Possible || problem.Ids.IsDefaultOrEmpty)
		{
			return null;
		}

		// A circle starts at a control. Its id is made from the control and has no way back, so this compares.
		var id = problem.Ids[0];
		foreach (var control in Inputs().Concat((document.Outputs?.Keys ?? []).SelectMany(output => OfOutput(output, id))))
		{
			if (ProfileIds.Comparer.Equals(IdOf(control), id))
			{
				return control;
			}
		}

		// A key without a name has its number there.
		return id.StartsWith(NumberedKey, StringComparison.Ordinal)
		       && int.TryParse(id.AsSpan(NumberedKey.Length).TrimEnd(')'), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)
			? new ReadBackKeyDto { Key = new(code) }
			: null;
	}

	/// <summary>The mark that a problem says is for nothing. Null for every other problem.</summary>
	public static ReadBackDto? Unused(ProfileDocument document, ProfileProblem problem) =>
		problem.Code == UnusedCode && document.ReadBack.OrEmpty() is var marks
		&& int.TryParse(problem.Path.AsSpan(problem.Path.IndexOf('[') + 1).TrimEnd(']'), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < marks.Length
			? marks[index]
			: null;

	/// <summary>The mark that a control has or would have.</summary>
	/// <param name="control">The source or target that a route has for it. Null, or one that can't be read back, gives null.</param>
	public static ReadBackDto? OfControl(object? control) => control switch
	{
		KeySourceDto key => new ReadBackKeyDto { Key = key.Key },
		KeyTargetDto key => new ReadBackKeyDto { Key = key.Key },
		MouseButtonSourceDto button => new ReadBackMouseButtonDto { Button = (OutputMouseButton)button.Button.Index },
		MouseButtonTargetDto button => new ReadBackMouseButtonDto { Button = button.Button },
		MouseAxisSourceDto mouse => new ReadBackMouseAxisDto { Axis = mouse.Axis },
		MouseDirection direction => new ReadBackMouseAxisDto { Axis = direction == MouseDirection.X ? MouseAxis.X : MouseAxis.Y },
		ScrollAxis.Vertical => new ReadBackMouseAxisDto { Axis = MouseAxis.Wheel },
		OutputButtonTargetDto button => new ReadBackOutputButtonDto { Output = button.Output, Button = button.Button },
		AxisTargetDto axis => new ReadBackOutputAxisDto { Output = axis.Output, Axis = axis.Axis },
		_ => null,
	};

	private static IEnumerable<ReadBackDto> Inputs() =>
	[
		..Enum.GetValues<NamedKey>().Select(static key => new ReadBackKeyDto { Key = key }),
		..Enum.GetValues<OutputMouseButton>().Select(static button => new ReadBackMouseButtonDto { Button = button }),
		..Enum.GetValues<MouseAxis>().Select(static axis => new ReadBackMouseAxisDto { Axis = axis }),
	];

	private static IEnumerable<ReadBackDto> OfOutput(string output, string id)
	{
		foreach (var axis in Enum.GetValues<Axis>())
		{
			yield return new ReadBackOutputAxisDto { Output = output, Axis = axis };
		}

		if (int.TryParse(id.AsSpan(id.LastIndexOf('.') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var button))
		{
			yield return new ReadBackOutputButtonDto { Output = output, Button = button };
		}
	}

	private static string? IdOf(ReadBackDto control) => control switch
	{
		ReadBackKeyDto key => CircleControl.Of(key.Key).Id,
		ReadBackMouseButtonDto button => CircleControl.Of(button.Button).Id,
		ReadBackMouseAxisDto mouse => CircleControl.Of(mouse.Axis).Id,
		ReadBackOutputButtonDto button => CircleControl.OfOutput(button.Output, button.Output, button.Button).Id,
		ReadBackOutputAxisDto axis => CircleControl.OfOutput(axis.Output, axis.Output, axis.Axis).Id,
		_ => null,
	};

	public static ProfileDocument Add(ProfileDocument document, ReadBackDto control) =>
		document.ReadBack.OrEmpty().Contains(control) ? document : document with { ReadBack = document.ReadBack.OrEmpty().Add(control) };

	public static ProfileDocument Remove(ProfileDocument document, ReadBackDto control)
	{
		var rest = document.ReadBack.OrEmpty().Remove(control);
		return document with { ReadBack = rest.IsEmpty ? null : rest };
	}
}

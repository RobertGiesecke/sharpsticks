using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>An output that nothing uses yet and that has no name, so that a new route can have it without anybody looking for its number.</summary>
/// <param name="Line">Null if the device has none left.</param>
/// <param name="Reason">Why it is offered, for its row.</param>
public sealed record FreeOutput(ControlGroup Group, ControlLine? Line, FreeKind Kind, string Reason);

/// <summary>The outputs of a virtual stick that are counted.</summary>
public enum FreeKind
{
	Axis,
	Button,

	/// <summary>A direction of a hat.</summary>
	Hat,
}

/// <summary>The group "Next free" of every list where an output is chosen.</summary>
public static class PickerFree
{
	internal const string Heading = "Next free";

	/// <param name="work">The profile.</param>
	/// <param name="lines">The outputs that can be chosen.</param>
	/// <param name="kind">Which of them. A stick without hats has no line about hats.</param>
	internal static ImmutableArray<FreeOutput> Of(Workspace work, ImmutableArray<(ControlGroup Group, ControlLine Line)> lines, FreeKind kind)
	{
		// In the order of the device, because a list may have those in use first.
		(ControlGroup Group, ImmutableArray<ControlLine> Lines)[] devices =
		[
			..lines.Where(entry => KindOf(entry.Line.Control) == kind
					// The two directions beside a diagonal push it too, so nobody means it by "the next one".
					&& (entry.Line.Control is not OutputHatTargetDto hat || HatRows.IsMain(hat.Direction)))
				.GroupBy(static entry => entry.Group.Id)
				.Select(static device => (device.First().Group, device.Select(static entry => entry.Line).OrderBy(static line => Number(line.Control)).ToImmutableArray())),
		];
		if (devices.Length == 0)
		{
			return [];
		}

		// One that isn't used any more, such as after undo, says nothing about what comes next.
		var last = new[] { work.LastOutput(kind) }.Concat(ControlsModel.OutputsFromLast(work, kind))
			.Select(control => devices.SelectMany(static device => device.Lines).FirstOrDefault(line => line.InProfile && Equals(line.Control, control)))
			.FirstOrDefault(static line => line is not null);
		var found = ImmutableArray.CreateBuilder<FreeOutput>();
		foreach (var (group, all) in devices.OrderBy(device => last is null || !device.Lines.Contains(last)))
		{
			ImmutableArray<ControlLine> free = [..all.Where(static line => !IsMeantForSomething(line))];
			if (free.IsEmpty)
			{
				found.Add(new(group, null, kind, string.Empty));
				continue;
			}

			var next = last is not null && all.Contains(last) ? free.FirstOrDefault(line => Number(line.Control) > Number(last.Control)) : null;
			if (next is not null)
			{
				found.Add(new(group, next, kind, $"after {last!.Label}, the last one you used"));
			}

			if (next != free[0])
			{
				found.Add(new(group, free[0], kind, "the lowest free one"));
			}
		}

		return found.ToImmutable();
	}

	/// <summary>One with a name has a purpose, even without a route.</summary>
	internal static bool IsMeantForSomething(ControlLine line) => line.InProfile || line.End is { IsNamed: true, Rename: not null };

	/// <summary>Null for everything that isn't counted.</summary>
	internal static FreeKind? KindOf(object? control) => control switch
	{
		AxisTargetDto => FreeKind.Axis,
		OutputButtonTargetDto => FreeKind.Button,
		OutputHatTargetDto => FreeKind.Hat,
		_ => null,
	};

	private static int Number(object? control) => control switch
	{
		AxisTargetDto axis => (int)axis.Axis,
		OutputButtonTargetDto button => button.Button,
		OutputHatTargetDto hat => hat.Hat * 8 + (int)hat.Direction,
		_ => 0,
	};
}

using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Inputs of extensions whose data comes from outside, such as from a game, and those that may not press anything.</summary>
public static class OutsideInputs
{
	/// <summary>What a row says of one without data. That is nothing to fix: most of the time, the game just isn't running.</summary>
	public const string NoData = "no data";

	private static readonly PickerRefusal _IsNumber = new("A number. A route needs a button or an axis.") { IsSentence = true };

	private const string PressesNothing = "can’t press anything";

	/// <summary>What the picker says of one that is marked with <see cref="CustomSchema.ChoosesOnly"/>.</summary>
	public static PickerRefusal WhyNotInput(CustomSchema schema) =>
		schema.ChoosesOnlyReason is { } reason ? new(reason) { IsSentence = true } : new(PressesNothing);

	/// <summary>The same for one that the profile doesn't have yet. Null if it can work a route.</summary>
	public static PickerRefusal? WhyNotNew(CustomSchema schema) => schema.ChoosesOnly ? WhyNotInput(schema) : schema.Output == CustomOutputs.Value ? _IsNumber : null;

	/// <summary>
	/// The id of the input from outside that this one is or is made from. Null if there is none. One that reads other inputs has
	/// its data from those, and the states of the page itself always know what they are.
	/// </summary>
	public static string? Of(Workspace work, object? control) =>
		Behind(work, control).FirstOrDefault(static found => found.Schema is not null && !found.Reads && !States.Is(found.Source)).Id;

	/// <summary>
	/// Why an input can't work a route or a macro, for its line in the picker, see <see cref="CustomSchema.ChoosesOnly"/>. Null if it can.
	/// The validator says the same of a profile that has it anyway.
	/// </summary>
	public static PickerRefusal? WhyNotInput(Workspace work, object control) => WhyNotChoosing(work, control) ?? (ComputedInputs.NumberOf(work, control) is not null ? _IsNumber : null);

	/// <summary>The same for a part of an expression that works a route. A number can be one: it is compared there.</summary>
	public static PickerRefusal? WhyNotChoosing(Workspace work, object control) => Chooser(work, control) switch
	{
		null => null,
		(null, var schema) => WhyNotInput(schema),
		(var from, { ChoosesOnlyReason: { } reason }) => new($"Comes from {from}. {reason}") { IsSentence = true },
		var (from, _) => new($"comes from {from}, which {PressesNothing}"),
	};

	/// <summary>The same for its details, with what it can be used for. Null if that is everything.</summary>
	public static string? WhatFor(Workspace work, object? control) => Chooser(work, control) switch
	{
		null => null,
		(null, { ChoosesOnlyReason: { } reason }) => $"{reason} You can use this for modes, curves and lights.",
		(null, _) => $"This {PressesNothing}. You can use it for modes, curves and lights.",
		(var from, { ChoosesOnlyReason: { } reason }) => $"This comes from {from}. {reason} You can use this for modes, curves and lights.",
		var (from, _) => $"This comes from {from}, which {PressesNothing}. You can use it for modes, curves and lights.",
	};

	/// <summary>The input that keeps this one from pressing anything. It has no name if it is this one itself.</summary>
	private static (string? From, CustomSchema Schema)? Chooser(Workspace work, object? control) =>
		Behind(work, control).FirstOrDefault(static found => found.Schema?.ChoosesOnly == true) is not { Id: { } id, Source: var source, Schema: { } schema } ? null
		: (ProfileIds.Comparer.Equals(id, ComputedInputs.IdIn(control)) ? null : ComputedInputs.Name(work, id, source), schema);

	/// <summary>The computed input and all that it reads, also through others.</summary>
	private static IEnumerable<(string Id, ComputedSourceDto Source, CustomSchema? Schema, bool Reads)> Behind(Workspace work, object? control)
	{
		// Nearly all inputs end here.
		if (ComputedInputs.IdIn(control) is not { } first)
		{
			yield break;
		}

		var seen = new HashSet<string>(ProfileIds.Comparer) { first };
		var open = new Queue<string>([first]);
		while (open.TryDequeue(out var id))
		{
			if (ComputedInputs.Find(work.Document, id) is not { } source)
			{
				continue;
			}

			var reads = ComputedInputs.Read(work.Kinds, source.Type, source.Package, source.Settings).Select(static read => read.Source).ToList();
			yield return (id, source, ComputedInputs.Schema(work.Kinds, source), reads.Count > 0);
			foreach (var next in reads.Select(ComputedInputs.IdIn).OfType<string>().Where(seen.Add))
			{
				open.Enqueue(next);
			}
		}
	}
}

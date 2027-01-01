using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Inputs of extensions whose data comes from outside, such as from a game, and those that may not press anything.</summary>
public static class OutsideInputs
{
	/// <summary>What a row says of one without data. That is nothing to fix: most of the time, the game just isn't running.</summary>
	public const string NoData = "no data";

	/// <summary>The line in the picker of one that is marked with <see cref="CustomSchema.ChoosesOnly"/>.</summary>
	public static string WhyNotInput(CustomSchema schema) => schema.ChoosesOnlyReason ?? "can’t press anything";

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
	public static string? WhyNotInput(Workspace work, object control) => Behind(work, control).FirstOrDefault(static found => found.Schema?.ChoosesOnly == true) switch
	{
		{ Id: null } => null,
		var found when ProfileIds.Comparer.Equals(found.Id, ComputedInputs.IdIn(control)) => WhyNotInput(found.Schema!),
		{ Schema.ChoosesOnlyReason: { } reason } found => $"comes from {ComputedInputs.Name(work.Document, found.Source)}. {reason}",
		var found => $"comes from {ComputedInputs.Name(work.Document, found.Source)}, which can’t press anything",
	};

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

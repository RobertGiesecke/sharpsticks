using System.Collections.Immutable;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// Modes that are held by something that depends on which mode is active. One that keeps itself on is fine. One that takes away what
/// holds it goes on and off with each frame.
/// </summary>
internal static class HeldModes
{
	// Each more doubles the work. Nobody writes that many by hand.
	private const int MostVariables = 10;

	/// <param name="Id">Another mode, or the same one.</param>
	/// <param name="Name">What a text calls it.</param>
	/// <param name="StaysOn">Whether it is active while the held one is: it is the same one, or the held one is based on it.</param>
	public readonly record struct Read(string Id, string Name, bool StaysOn);

	/// <summary>What holds a mode, as far as it matters here: a mode, something that can be on or off, or several of these.</summary>
	public sealed class Part
	{
		/// <summary>The main mode is always active.</summary>
		public static readonly Part Always = new();

		public Read? Mode { get; private init; }

		/// <summary>A button or anything else that no mode changes. Two that are equal are on together.</summary>
		public object? Control { get; private init; }

		public CombinationKind Kind { get; private init; }
		public ImmutableArray<Part> Parts { get; private init; } = [];

		public static Part Of(Read mode) => new() { Mode = mode };
		public static Part Of(object control) => new() { Control = control };
		public static Part Of(CombinationKind kind, IEnumerable<Part> parts) => new() { Kind = kind, Parts = [..parts] };
		public static Part Not(Part part) => Of(CombinationKind.None, [part]);
	}

	/// <param name="id">The mode that is held.</param>
	/// <param name="name">What a text calls it.</param>
	/// <param name="held">What holds it.</param>
	public static FoundCircle? Find(string id, string name, Part held)
	{
		var reads = new List<(Read Mode, bool IsInverted)>();
		AddReads(held, false, reads, []);
		foreach (var (read, isInverted) in reads)
		{
			if (isInverted && read.StaysOn)
			{
				return new()
				{
					Code = FoundCircle.HeldWithoutItself, Ids = [id],
					Text = read.Id == id
						? $"'{name}' is on only while it is off, so it would switch on and off all the time. Choose something else for it."
						: $"'{name}' is on only while '{read.Name}' is off, but it is based on '{read.Name}', so it would switch on and off all the time. Choose something else for it.",
				};
			}
		}

		foreach (var (read, isInverted) in reads)
		{
			if (!isInverted && !read.StaysOn)
			{
				return !GoesOff(id, held, reads) ? null : new()
				{
					Code = FoundCircle.HeldByEnded, Ids = [id, read.Id],
					Text = $"'{name}' needs '{read.Name}', but switches '{read.Name}' off, and then goes off itself. Base '{name}' on '{read.Name}' to keep both on.",
				};
			}
		}

		return null;
	}

	private static void AddReads(Part part, bool isInverted, List<(Read Mode, bool IsInverted)> reads, HashSet<(Part, bool)> seen)
	{
		if (part.Mode is { } mode)
		{
			reads.Add((mode, isInverted));
		}

		// A state can be in it several times, and says the same again.
		if (!part.Parts.IsEmpty && seen.Add((part, isInverted)))
		{
			foreach (var inner in part.Parts)
			{
				AddReads(inner, isInverted != (part.Kind is CombinationKind.None or CombinationKind.NotAll), reads, seen);
			}
		}
	}

	/// <summary>
	/// Whether something can switch the mode on that no longer holds it once it is on. "Landing or this mode, and a button" goes on
	/// holding it. "Landing and a button" doesn't, as Landing ends.
	/// </summary>
	private static bool GoesOff(string id, Part held, List<(Read Mode, bool IsInverted)> reads)
	{
		var variables = new List<object>();
		AddVariables(held, variables, []);
		if (variables.Count > MostVariables)
		{
			return !reads.Exists(read => read.Mode.Id == id && !read.IsInverted);
		}

		for (var values = 0; values < 1 << variables.Count; values++)
		{
			if (IsOn(held, isActive: false, values) && !IsOn(held, isActive: true, values))
			{
				return true;
			}
		}

		return false;

		bool IsOn(Part part, bool isActive, int values)
		{
			if (part.Mode is { } mode)
			{
				return mode.Id == id ? isActive : mode.StaysOn || !isActive && IsSet(mode, values);
			}

			if (part.Control is { } control)
			{
				return IsSet(control, values);
			}

			return part.Kind switch
			{
				CombinationKind.All => part.Parts.All(inner => IsOn(inner, isActive, values)),
				CombinationKind.Any => part.Parts.Any(inner => IsOn(inner, isActive, values)),
				CombinationKind.None => !part.Parts.Any(inner => IsOn(inner, isActive, values)),
				_ => !part.Parts.All(inner => IsOn(inner, isActive, values)),
			};
		}

		bool IsSet(object variable, int values) => (values >> variables.IndexOf(variable) & 1) != 0;
	}

	private static void AddVariables(Part part, List<object> variables, HashSet<Part> seen)
	{
		if ((part.Control ?? (part.Mode is { StaysOn: false } mode ? mode : null)) is { } variable && !variables.Contains(variable))
		{
			variables.Add(variable);
		}

		if (seen.Add(part))
		{
			foreach (var inner in part.Parts)
			{
				AddVariables(inner, variables, seen);
			}
		}
	}
}
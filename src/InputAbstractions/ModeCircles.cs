using Collections.Pooled;

namespace SharpSticks.InputAbstractions;

/// <summary>A setup that leads back to itself. Profiles and code are told the same.</summary>
internal sealed record FoundCircle
{
	/// <summary>Modes that switch to each other without an end.</summary>
	public const string LayerCascade = "layer.cascade";

	/// <summary>A mode that is held only while it isn't active.</summary>
	public const string HeldWithoutItself = "layer.flickers";

	/// <summary>A mode that is held by another one, which it ends. Something else can hold it too, so it is only a possible one.</summary>
	public const string HeldByEnded = "layer.ends";

	/// <summary>A route that keeps its own input pressed.</summary>
	public const string RouteSelf = "route.self";

	/// <summary>It depends on what is pressed and when, so it can be what somebody wants.</summary>
	public const string Possible = "cascade.possible";

	/// <summary>A state outside that keeps itself going, see <see cref="INamesOutsideState"/>.</summary>
	public const string OutsideLoop = "outside.loop";

	/// <summary>The same through a mode, so it depends on which one is on.</summary>
	public const string OutsidePossible = "outside.possible";

	/// <summary>The same through what an output with values shows. That can be meant.</summary>
	public const string OutsideShown = "outside.shown";

	/// <summary>One of the constants above.</summary>
	public required string Code { get; init; }

	public required string Text { get; init; }

	/// <summary>The parts in order, starting with the smallest id. The first isn't repeated at the end.</summary>
	public required ImmutableArray<string> Ids { get; init; }

	public bool IsCertain => Code is not (HeldByEnded or Possible or OutsidePossible or OutsideShown);
	public bool IsOutside => Code is OutsideLoop or OutsidePossible or OutsideShown;
}

internal enum ModeStepKind
{
	Activate,
	Deactivate,
	Cycle,

	/// <summary>Back to the mode that was there before the switch.</summary>
	Back,

	/// <summary>Everything after it comes later. Also a step written by somebody else, because nobody knows how long it takes.</summary>
	Wait,
}

/// <param name="Kind">What it does.</param>
/// <param name="Modes">The numbers of the modes it is about.</param>
internal readonly record struct ModeStep(ModeStepKind Kind, ImmutableArray<int> Modes);

/// <summary>A mode with those of its steps that matter for other modes.</summary>
internal sealed record CircleMode
{
	public required string Id { get; init; }
	public required string Name { get; init; }

	/// <summary>The number of the mode it is based on. Only the main one has none, which is -1.</summary>
	public required int Base { get; init; }

	public ImmutableArray<ModeStep> OnEnter { get; init; } = [];
	public ImmutableArray<ModeStep> OnLeave { get; init; } = [];
}

/// <summary>
/// Finds modes whose steps switch to each other again and again. This goes through what the runtime would do: which
/// modes are left and entered by each switch, and which step has the last word.
/// </summary>
internal static class ModeCircles
{
	/// <param name="modes">All modes, the main one first. No base may lead back to itself.</param>
	public static List<FoundCircle> Find(ImmutableArray<CircleMode> modes)
	{
		var found = new List<FoundCircle>();
		// Nearly all setups end here.
		if (!modes.Any(static mode => HasModeSteps(mode.OnEnter) || HasModeSteps(mode.OnLeave)))
		{
			return found;
		}

		ImmutableArray<ImmutableArray<int>> ancestries = [..modes.Select((_, index) => AncestryOf(modes, index))];
		using var graph = new CircleGraph();
		var switches = new List<(int From, int To, bool IsCertain)>();
		using var nodes = new PooledDictionary<(int From, int To), int>();
		using var open = new PooledQueue<int>();

		// Everything can be switched to from the main mode, and from every other one in which the setup can stay.
		for (var to = 1; to < modes.Length; to++)
		{
			Add(0, to);
		}

		Follow();
		var fromMain = switches.Count;
		for (var from = 1; from < modes.Length; from++)
		{
			if (Outcomes(0, from, out _).Count > 0)
			{
				continue;
			}

			for (var to = 0; to < modes.Length; to++)
			{
				if (to != from)
				{
					Add(from, to);
				}
			}
		}

		Follow();
		var seen = new HashSet<string>();
		foreach (var circle in graph.Find(static _ => true))
		{
			ImmutableArray<int> path = [..circle.Select(node => switches[node].To)];
			ImmutableArray<string> ids = [..path.Select(mode => modes[mode].Id)];
			if (!seen.Add(string.Join('/', ids)))
			{
				continue;
			}

			var isCertain = circle.All(node => switches[node].IsCertain && node < fromMain);
			found.Add(new()
			{
				Code = isCertain ? FoundCircle.LayerCascade : FoundCircle.Possible,
				Text = CircleText.Modes([..path.Select(mode => modes[mode].Name)], isCertain),
				Ids = ids,
			});
		}

		return found;

		int Add(int from, int to)
		{
			if (!nodes.TryGetValue((from, to), out var node))
			{
				node = graph.Add(modes[to].Id, modes[to].Name);
				nodes.Add((from, to), node);
				switches.Add((from, to, false));
				open.Enqueue(node);
			}

			return node;
		}

		void Follow()
		{
			while (open.TryDequeue(out var node))
			{
				var (from, to, _) = switches[node];
				var outcomes = Outcomes(from, to, out var isCertain);
				switches[node] = (from, to, isCertain);
				foreach (var outcome in outcomes)
				{
					graph.Connect(node, Add(to, outcome));
				}
			}
		}

		// Where the steps go on to, after the switch from one mode to another. Nowhere means that it stays there.
		HashSet<int> Outcomes(int from, int to, out bool isCertain)
		{
			CircleWork.Steps++;
			var (left, entered) = (ancestries[from], ancestries[to]);
			var shared = 0;
			while (shared < left.Length && shared < entered.Length && left[shared] == entered[shared])
			{
				shared++;
			}

			var outcomes = new HashSet<int>();
			var selected = to;
			var certain = true;
			for (var index = left.Length - 1; index >= shared; index--)
			{
				Run(modes[left[index]].OnLeave, isLeaving: true);
			}

			for (var index = shared; index < entered.Length; index++)
			{
				Run(modes[entered[index]].OnEnter, isLeaving: false);
			}

			outcomes.Add(selected);
			outcomes.Remove(to);
			isCertain = certain;
			return outcomes;

			void Run(ImmutableArray<ModeStep> steps, bool isLeaving)
			{
				if (!HasModeSteps(steps))
				{
					return;
				}

				// Which steps leaving a mode, cycling and switching off do depends on more, so they are never certain.
				certain &= !isLeaving && steps.All(static step => step.Kind == ModeStepKind.Activate);
				var isLater = false;
				var later = to;
				foreach (var step in steps)
				{
					if (step.Kind == ModeStepKind.Wait)
					{
						Finish();
						isLater = true;
						later = to;
						continue;
					}

					if (isLater)
					{
						later = Apply(step, later, from);
					}
					else
					{
						selected = Apply(step, selected, from);
					}
				}

				Finish();

				void Finish()
				{
					if (isLater)
					{
						outcomes.Add(later);
					}
				}
			}
		}
	}

	private static bool HasModeSteps(ImmutableArray<ModeStep> steps) =>
		steps.Any(static step => step.Kind != ModeStepKind.Wait);

	/// <returns>What is selected after a step.</returns>
	private static int Apply(ModeStep step, int selected, int before) => step.Kind switch
	{
		ModeStepKind.Back => before,
		ModeStepKind.Activate => step.Modes[0],
		ModeStepKind.Deactivate => step.Modes[0] == selected ? 0 : selected,
		// One that isn't in the list goes on with the first.
		ModeStepKind.Cycle when !step.Modes.IsEmpty => step.Modes[(step.Modes.IndexOf(selected) + 1) % step.Modes.Length],
		_ => selected,
	};

	private static ImmutableArray<int> AncestryOf(ImmutableArray<CircleMode> modes, int mode)
	{
		var ancestry = new List<int>();
		for (var next = mode; next >= 0; next = modes[next].Base)
		{
			ancestry.Add(next);
		}

		ancestry.Reverse();
		return [..ancestry];
	}
}

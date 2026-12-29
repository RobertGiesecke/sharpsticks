using Collections.Pooled;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// Counts what looking for circles goes through, so that a test can tell how it grows without a clock, which
/// depends on what else the PC does.
/// </summary>
internal static class CircleWork
{
	/// <summary>On this thread, since it started: parts, connections, switches between modes and values of the settings.</summary>
	[ThreadStatic]
	public static long Steps;
}

/// <summary>
/// Parts of a setup, and what each one leads to. Finds the circles among them, for profiles and for code. The
/// search takes time in proportion to parts and connections, unless there are circles.
/// </summary>
internal sealed class CircleGraph : IDisposable
{
	private readonly PooledList<(string Id, string Name)> _Nodes = new();
	private readonly PooledList<(int From, int To)> _Edges = new();

	/// <param name="id">What a problem calls it.</param>
	/// <param name="name">What a text calls it.</param>
	/// <returns>Its number. They start at 0.</returns>
	public int Add(string id, string name)
	{
		CircleWork.Steps++;
		_Nodes.Add((id, name));
		return _Nodes.Count - 1;
	}

	public void Connect(int from, int to)
	{
		CircleWork.Steps++;
		_Edges.Add((from, to));
	}

	public string IdOf(int node) => _Nodes[node].Id;
	public string NameOf(int node) => _Nodes[node].Name;

	/// <summary>
	/// One circle for each group of parts that all lead to each other: a shortest one, because taking it apart is
	/// the first thing to do.
	/// </summary>
	/// <param name="canStart">
	/// Where a circle can start. It starts at the one of them with the smallest id, so that the same setup always
	/// gives the same problem. A circle without any is left out.
	/// </param>
	/// <returns>The parts in order. The first isn't repeated at the end.</returns>
	public List<ImmutableArray<int>> Find(Func<int, bool> canStart)
	{
		var circles = new List<ImmutableArray<int>>();
		if (_Edges.Count == 0)
		{
			return circles;
		}

		var (starts, targets) = Connections();
		var groups = Groups(starts, targets, out var members);
		foreach (var group in members)
		{
			if (Shortest(group, groups, starts, targets, canStart) is { IsDefault: false } circle)
			{
				circles.Add(circle);
			}
		}

		return circles;
	}

	/// <summary>By node: whether a circle goes through it.</summary>
	public bool[] InCircles()
	{
		var (starts, targets) = Connections();
		Groups(starts, targets, out var members);
		var result = new bool[_Nodes.Count];
		foreach (var group in members)
		{
			foreach (var node in group)
			{
				result[node] = group.Length > 1 || targets.AsSpan(starts[node]..starts[node + 1]).Contains(node);
			}
		}

		return result;
	}

	/// <summary>The connections of a node are those from starts[node] to starts[node + 1].</summary>
	private (int[] Starts, int[] Targets) Connections()
	{
		var starts = new int[_Nodes.Count + 1];
		foreach (var (from, _) in _Edges)
		{
			starts[from + 1]++;
		}

		for (var node = 0; node < _Nodes.Count; node++)
		{
			starts[node + 1] += starts[node];
		}

		var targets = new int[_Edges.Count];
		var next = starts[..^1];
		foreach (var (from, to) in _Edges)
		{
			targets[next[from]++] = to;
		}

		return (starts, targets);
	}

	/// <summary>Tarjan's algorithm, without recursion, because a setup can be a long chain.</summary>
	/// <param name="starts">See <see cref="Find"/>.</param>
	/// <param name="targets">See <see cref="Find"/>.</param>
	/// <param name="members">The nodes of each group.</param>
	/// <returns>The number of the group of each node.</returns>
	private int[] Groups(int[] starts, int[] targets, out List<int[]> members)
	{
		members = [];
		var groups = new int[_Nodes.Count];
		var order = new int[_Nodes.Count];
		var lowest = new int[_Nodes.Count];
		var position = starts[..^1];
		Array.Fill(groups, -1);
		using var open = new PooledStack<int>();
		using var path = new PooledStack<int>();
		var count = 0;
		for (var root = 0; root < _Nodes.Count; root++)
		{
			if (order[root] != 0)
			{
				continue;
			}

			Enter(root);
			while (path.Count > 0)
			{
				CircleWork.Steps++;
				var node = path.Peek();
				if (position[node] < starts[node + 1])
				{
					var target = targets[position[node]++];
					if (order[target] == 0)
					{
						Enter(target);
					}
					else if (groups[target] < 0)
					{
						lowest[node] = Math.Min(lowest[node], order[target]);
					}

					continue;
				}

				path.Pop();
				if (path.Count > 0)
				{
					lowest[path.Peek()] = Math.Min(lowest[path.Peek()], lowest[node]);
				}

				if (lowest[node] != order[node])
				{
					continue;
				}

				var group = new List<int>();
				int member;
				do
				{
					member = open.Pop();
					groups[member] = members.Count;
					group.Add(member);
				}
				while (member != node);

				members.Add([..group]);
			}
		}

		return groups;

		void Enter(int node)
		{
			order[node] = lowest[node] = ++count;
			open.Push(node);
			path.Push(node);
		}
	}

	private ImmutableArray<int> Shortest(int[] group, int[] groups, int[] starts, int[] targets, Func<int, bool> canStart)
	{
		int[] candidates = [..group.Where(canStart).OrderBy(IdOf, StringComparer.OrdinalIgnoreCase).ThenBy(static node => node)];
		ImmutableArray<int> shortest = default;
		if (candidates.Length == 0)
		{
			return shortest;
		}

		using var previous = new PooledDictionary<int, int>();
		using var queue = new PooledQueue<int>();
		foreach (var start in candidates)
		{
			previous.Clear();
			queue.Clear();
			queue.Enqueue(start);
			var isFound = false;
			while (!isFound && queue.TryDequeue(out var node))
			{
				for (var index = starts[node]; index < starts[node + 1]; index++)
				{
					CircleWork.Steps++;
					var target = targets[index];
					if (groups[target] != groups[start] || !previous.TryAdd(target, node))
					{
						continue;
					}

					if (target == start)
					{
						isFound = true;
						break;
					}

					queue.Enqueue(target);
				}
			}

			if (!isFound)
			{
				// A group of one that doesn't lead to itself.
				continue;
			}

			var circle = new Stack<int>();
			for (var node = previous[start]; node != start; node = previous[node])
			{
				circle.Push(node);
			}

			circle.Push(start);
			if (shortest.IsDefault || circle.Count < shortest.Length)
			{
				shortest = [..circle];
			}
		}

		return shortest;
	}

	public void Dispose()
	{
		_Nodes.Dispose();
		_Edges.Dispose();
	}
}

/// <summary>What is said about circles, in the editor and when a script doesn't start.</summary>
internal static class CircleText
{
	/// <param name="names">The parts in order, the first not repeated at the end.</param>
	public static string Reads(ImmutableArray<string> names)
	{
		const string advice = "One of them has to read something else.";
		return names.Length switch
		{
			1 => $"'{names[0]}' reads itself.",
			2 => $"'{names[0]}' reads '{names[1]}', and that reads '{names[0]}' again. {advice}",
			_ => $"{string.Join(", ", names.Zip(names.Skip(1), static (from, to) => $"'{from}' reads '{to}'"))}, "
			     + $"and '{names[^1]}' reads '{names[0]}' again. {advice}",
		};
	}

	/// <param name="names">The modes in order, the first not repeated at the end.</param>
	/// <param name="isCertain">Whether it never stops, or only may not.</param>
	public static string Modes(ImmutableArray<string> names, bool isCertain)
	{
		var steps = string.Join(", ", names.Zip(names.Skip(1), static (from, to) => $"entering '{from}' switches to '{to}'"));
		var end = !isCertain ? "This can go round by itself."
			: names.Length == 2 ? "This never stops. Remove one of the two steps."
			: "This never stops. Remove one of these steps.";
		return $"E{steps[1..]}, and entering '{names[^1]}' switches back to '{names[0]}'. {end}";
	}

	/// <param name="name">What a text calls the control.</param>
	public static string RouteSelf(string name) => $"This route presses {name} while {name} is pressed, so it holds itself down.";
}

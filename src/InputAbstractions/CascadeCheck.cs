using Collections.Pooled;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.InputAbstractions;

/// <summary>A key, mouse button, mouse movement or output control that a setup can both read and send.</summary>
/// <param name="Id">What a problem calls it, such as <c>key:F9</c>. The same one for reading and sending.</param>
/// <param name="Name">What a text calls it.</param>
/// <param name="Sending">What sending it is, after "F9" or "entering 'Landing'".</param>
internal sealed record CircleControl(string Id, string Name, string Sending)
{
	public static CircleControl Of(Key key)
	{
		// The digits are called D0 to D9 in code only.
		var name = key.ToString() is ['D', >= '0' and <= '9' and var digit] ? digit.ToString() : key.ToString();
		return new($"key:{key}", name, $"presses {name}");
	}

	public static CircleControl Of(OutputMouseButton button)
	{
		var name = button switch
		{
			OutputMouseButton.Left => "the left mouse button",
			OutputMouseButton.Right => "the right mouse button",
			OutputMouseButton.Middle => "the middle mouse button",
			OutputMouseButton.X1 => "the back mouse button",
			OutputMouseButton.X2 => "the forward mouse button",
			_ => $"mouse button {(int)button}",
		};
		return new($"mouseButton:{button.ToString().ToLowerInvariant()}", name, $"presses {name}");
	}

	public static CircleControl Of(MouseAxis axis) => axis switch
	{
		MouseAxis.X => new("mouse:x", "mouse X", "moves the mouse left or right"),
		MouseAxis.Y => new("mouse:y", "mouse Y", "moves the mouse up or down"),
		_ => new("mouse:wheel", "the mouse wheel", "turns the mouse wheel"),
	};

	/// <summary>How the id of a state of an extension starts.</summary>
	public const string OutsideStart = "outside:";

	/// <summary>Something that only extensions know, or null if this one names nothing.</summary>
	public static CircleControl? OfOutside(object? part) =>
		OfOutsideName((part as INamesOutsideState)?.OutsideState);

	/// <param name="state">What the extension calls it. Null or nothing gives null.</param>
	public static CircleControl? OfOutsideName(string? state) => string.IsNullOrWhiteSpace(state) ? null : OfOutside(state.Trim());

	/// <param name="state">What the extension calls it.</param>
	public static CircleControl OfOutside(string state) => new(OutsideStart + state, $"the state '{state}'", $"sets the state '{state}'") { IsOutside = true };

	/// <summary>
	/// Whether it is a state of an extension. One that is marked as read back still can't be set by what reads it, only shown by an
	/// output with values.
	/// </summary>
	public bool IsOutside { get; private init; }

	public static CircleControl Of(MouseDirection direction) => Of(direction == MouseDirection.X ? MouseAxis.X : MouseAxis.Y);

	/// <summary>Null for the wheel that no source reads.</summary>
	public static CircleControl? Of(ScrollAxis axis) => axis == ScrollAxis.Vertical ? Of(MouseAxis.Wheel) : null;

	/// <param name="output">The id of the output device.</param>
	/// <param name="name">The name of the output device.</param>
	/// <param name="button">Its number.</param>
	public static CircleControl OfOutput(string output, string name, int button) =>
		new($"output:{output}.button.{button}", $"button {button} of '{name}'", $"presses button {button} of '{name}'");

	/// <summary>A whole hat. Its directions depend on each other, so they count as one control.</summary>
	/// <param name="output">The id of the output device.</param>
	/// <param name="name">The name of the output device.</param>
	/// <param name="hat">Its number.</param>
	public static CircleControl OfOutputHat(string output, string name, int hat) =>
		new($"output:{output}.hat.{hat}", $"hat {hat} of '{name}'", $"pushes hat {hat} of '{name}'");

	/// <inheritdoc cref="OfOutput(string, string, int)"/>
	public static CircleControl OfOutput(string output, string name, Axis axis) =>
		new($"output:{output}.{axis.ToStringFast().ToLowerInvariant()}", $"{axis.ToStringFast()} of '{name}'",
			$"moves {axis.ToStringFast()} of '{name}'");
}

/// <summary>
/// Finds circles that go through something the setup sends and also reads: F9 switches a mode on, and entering that
/// mode presses F9. Whether they really go round depends on what is pressed and when, so they are only possible ones.
/// </summary>
/// <remarks>
/// A control that is sent and read, without a way from the reading to the sending, is no circle. Neither is one
/// that is read back on purpose. Everywhere, "at" is where the profile says it; code has nothing to say there.
/// </remarks>
internal sealed class CascadeCheck : IDisposable
{
	private enum LinkKind : byte
	{
		Changes,
		SwitchesOn,
		SwitchesOff,
		Enters,
		Includes,
		Sends,
		SendsOnLeaving,

		/// <summary>A rule of an output with values sets a state outside, as long as it holds.</summary>
		Shows,
	}

	private readonly record struct Node(string Id, string Name, string? Sending, bool IsMode, bool IsOutside = false);

	private readonly record struct Link(int From, int To, LinkKind Kind, string At);

	private readonly PooledList<Node> _Nodes = new();
	private readonly PooledDictionary<string, int> _Controls = new(StringComparer.OrdinalIgnoreCase);
	private readonly PooledList<Link> _Links = new();

	/// <summary>A state, or something else that only passes on what it reads.</summary>
	public int AddPart(string id, string name) => Add(new(id, $"'{name}'", null, IsMode: false));

	public int AddMode(string id, string name) => Add(new(id, $"'{name}'", null, IsMode: true));

	/// <summary>The same one gives the same number.</summary>
	public int AddControl(CircleControl control)
	{
		if (!_Controls.TryGetValue(control.Id, out var node))
		{
			node = Add(new(control.Id, control.Name, control.Sending, IsMode: false, control.IsOutside));
			_Controls.Add(control.Id, node);
		}

		return node;
	}

	private int Add(Node node)
	{
		_Nodes.Add(node);
		return _Nodes.Count - 1;
	}

	/// <summary>One part reads another one, or a control.</summary>
	public void Reads(int part, int read, string at = "") => _Links.Add(new(read, part, LinkKind.Changes, at));

	/// <summary>An input switches a mode.</summary>
	public void Switches(int source, int mode, bool isOn = true, string at = "") =>
		_Links.Add(new(source, mode, isOn ? LinkKind.SwitchesOn : LinkKind.SwitchesOff, at));

	/// <summary>The steps of a mode switch to another one.</summary>
	public void Enters(int mode, int other, string at = "") => _Links.Add(new(mode, other, LinkKind.Enters, at));

	/// <summary>A mode is based on another one, which is on as long as it is.</summary>
	public void Includes(int mode, int other, string at = "") => _Links.Add(new(mode, other, LinkKind.Includes, at));

	/// <summary>An input sends something through a route, or a mode does with its steps.</summary>
	public void Sends(int from, int control, bool isLeaving = false, string at = "") =>
		_Links.Add(new(from, control, isLeaving ? LinkKind.SendsOnLeaving : LinkKind.Sends, at));

	/// <summary>A rule of an output shows a value as long as the input or mode is on, and that sets a state outside.</summary>
	public void Shows(int from, int state, string at = "") => _Links.Add(new(from, state, LinkKind.Shows, at));

	/// <param name="readBack">The ids of the controls that are read back on purpose.</param>
	/// <param name="unused">Those of them that no circle goes through.</param>
	/// <returns>The circles, and where the first link of each one is set. With a state of an extension, where that is set.</returns>
	public List<(FoundCircle Circle, string At)> Find(IReadOnlyCollection<string> readBack, out ImmutableArray<string> unused)
	{
		unused = [];
		using var intended = new PooledSet<int>();
		if (readBack.Count > 0)
		{
			using var all = GraphWithout(intended);
			var inCircles = all.InCircles();
			unused = [..readBack.Where(id => !_Controls.TryGetValue(id, out var node) || !inCircles[node])];
			foreach (var id in readBack)
			{
				if (_Controls.TryGetValue(id, out var node))
				{
					intended.Add(node);
				}
			}
		}

		var found = new List<(FoundCircle, string)>();
		// What an output only shows can be meant. So the circles without that come first, and it can't hide one of them.
		using var graph = GraphWithout(intended, withShown: false);
		// Modes that only go round among themselves are found by ModeCircles, and it knows more about them.
		foreach (var circle in graph.Find(node => _Nodes[node] is { Sending: not null, IsOutside: false }))
		{
			// Those are found below.
			if (circle.Any(node => _Nodes[node].IsOutside))
			{
				continue;
			}

			var links = LinksOf(circle);
			found.Add((new()
			{
				Code = FoundCircle.Possible, Text = TextOf(links), Ids = [..circle.Select(node => _Nodes[node].Id)],
			}, links[0].At));
		}

		if (!_Nodes.Exists(static node => node.IsOutside))
		{
			return found;
		}

		foreach (var circle in graph.Find(node => _Nodes[node].IsOutside))
		{
			var links = LinksOf(circle);
			var isCertain = !circle.Any(node => _Nodes[node].IsMode);
			found.Add((new()
			{
				Code = isCertain ? FoundCircle.OutsideLoop : FoundCircle.OutsidePossible, Text = TextOfOutside(links, isCertain),
				Ids = PartsOf(circle),
			}, links[^1].At));
		}

		if (!_Links.Exists(static link => link.Kind == LinkKind.Shows))
		{
			return found;
		}

		using var shown = GraphWithout(intended);
		foreach (var circle in shown.Find(node => _Nodes[node].IsOutside))
		{
			var links = LinksOf(circle);
			if (links.FirstOrDefault(static link => link.Kind == LinkKind.Shows) is { Kind: LinkKind.Shows } showing)
			{
				found.Add((new()
				{
					// The state comes first, because that is what can be marked.
					Code = FoundCircle.OutsideShown, Text = TextOf(links, _Nodes[showing.To].Name), Ids = [_Nodes[showing.To].Id, ..PartsOf(circle)],
				}, showing.At));
			}
		}

		return found;

		ImmutableArray<string> PartsOf(ImmutableArray<int> circle) => [..circle.Where(node => _Nodes[node].Sending is null).Select(node => _Nodes[node].Id)];
	}

	private Link[] LinksOf(ImmutableArray<int> circle) =>
		[..circle.Select((from, index) => LinkBetween(from, circle[(index + 1) % circle.Length]))];

	/// <summary>It starts with the state, so the last link is the one that sets it.</summary>
	private string TextOfOutside(Link[] links, bool isCertain) =>
		links.Length == 1
			? $"This sets {_Nodes[links[0].From].Name} while it reads it, so it keeps itself going."
			: $"{StepsOf(links)}. {(isCertain ? "So it keeps itself going." : "This can go round by itself.")} Read or set another state in one of the two places.";

	/// <summary>If a rule only shows what a route also sets, the route is what has to be changed.</summary>
	private Link LinkBetween(int from, int to)
	{
		Link? shows = null;
		foreach (var link in _Links)
		{
			if (link.From == from && link.To == to)
			{
				if (link.Kind != LinkKind.Shows)
				{
					return link;
				}

				shows ??= link;
			}
		}

		return shows ?? throw new InvalidOperationException("There is no link between the two.");
	}

	private string TextOf(Link[] links, string? marked = null) =>
		$"{StepsOf(links)}. This can go round by itself. If that is intended, mark {marked ?? _Nodes[links[0].From].Name} as read back.";

	private string StepsOf(Link[] links)
	{
		string[] parts =
		[
			..links.Select(link =>
			{
				var (source, target) = (_Nodes[link.From], _Nodes[link.To]);
				return link.Kind switch
				{
					LinkKind.Changes => $"{source.Name} changes {target.Name}",
					LinkKind.SwitchesOn => $"{source.Name} switches {target.Name} on",
					LinkKind.SwitchesOff => $"{source.Name} switches {target.Name} off",
					LinkKind.Enters => $"entering {source.Name} switches to {target.Name}",
					LinkKind.Includes => $"{source.Name} includes {target.Name}",
					LinkKind.SendsOnLeaving => $"leaving {source.Name} {target.Sending}",
					_ => $"{(source.IsMode ? "entering " : "")}{source.Name} {target.Sending}",
				};
			}),
		];
		var text = parts.Length == 1 ? parts[0] : $"{string.Join(", ", parts[..^1])}, and {parts[^1]}";
		return $"{char.ToUpperInvariant(text[0])}{text[1..]}";
	}

	/// <summary>Sending a control that is read back on purpose leads nowhere. A state outside still can't be set by what reads it.</summary>
	private CircleGraph GraphWithout(PooledSet<int> intended, bool withShown = true)
	{
		var graph = new CircleGraph();
		foreach (var node in _Nodes)
		{
			graph.Add(node.Id, node.Name);
		}

		foreach (var link in _Links)
		{
			// Nothing but sending leads to a control.
			if (link.Kind == LinkKind.Shows ? withShown && !intended.Contains(link.To) : !intended.Contains(link.To) || _Nodes[link.To].IsOutside)
			{
				graph.Connect(link.From, link.To);
			}
		}

		return graph;
	}

	public void Dispose()
	{
		_Nodes.Dispose();
		_Controls.Dispose();
		_Links.Dispose();
	}
}

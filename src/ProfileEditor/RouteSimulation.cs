using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A route of the profile in the library's <see cref="AxisSimulator"/>: the page draws with the code that
/// runs in the game and has no curve maths of its own. Made from the route as the profile's compiler makes
/// it, so range, invert, deadzone, scale and offset are those of a running profile too.
/// </summary>
public sealed class RouteSimulation
{
	// A document never changes, so what was made for it stays right. It goes away with the document.
	private static readonly ConditionalWeakTable<ProfileDocument, Dictionary<object, RouteSimulation?>> _Made = new();

	private static readonly ConditionalWeakTable<ProfileDocument, Dictionary<object, RouteSimulation?>> _WithStandIns = new();

	private readonly ProfileDocument _Document;
	private readonly CustomKinds? _Kinds;
	private readonly SimulatedRoute _Route;
	private readonly bool _NegatesInput;

	// Never stepped, so it is always as a profile is in its first frame.
	private readonly AxisSimulator _AtRest;

	private RouteSimulation(ProfileDocument document, CustomKinds? kinds, SimulatedRoute route, bool negatesInput)
	{
		(_Document, _Kinds, _Route, _NegatesInput) = (document, kinds, route, negatesInput);
		_AtRest = Open();
	}

	/// <summary>Null if the page can't run the route: it has no axis as its input, or a part that only the app has, such as a custom modifier.</summary>
	public static RouteSimulation? For(ProfileDocument document, RouteDto route, CustomKinds? kinds)
	{
		// A computed input has no travel of a device. The page shows it as one, see ComputedInputs.AsDevice.
		if (RouteModifier.Source(route) is ComputedAxisSourceDto)
		{
			return null;
		}

		return Cached(_Made, document, route, () => ProfileCompiler.Simulate(Profile(document), route, kinds) is { } made
			? new RouteSimulation(document, kinds, made, RouteModifier.Source(route) is MouseAxisSourceDto { Invert: true })
			: null);
	}

	/// <summary>A modifier alone. Its input is what goes into it, also beyond -1 and 1.</summary>
	/// <param name="document">The profile, for the shared curves and the devices.</param>
	/// <param name="modifier">Null is a straight line.</param>
	/// <param name="kinds">The custom types.</param>
	public static RouteSimulation? For(ProfileDocument document, ModifierDto? modifier, CustomKinds? kinds) =>
		Cached(_Made, document, (object?)modifier ?? typeof(RouteSimulation), () => ProfileCompiler.Simulate(Profile(document), modifier, kinds) is { } made
			? new RouteSimulation(document, kinds, made, negatesInput: false)
			: null);

	/// <summary>
	/// As <see cref="For(ProfileDocument,ModifierDto,CustomKinds)"/>, with <see cref="SimulatedUnknown"/> in place of
	/// the parts that the page can't run.
	/// </summary>
	public static RouteSimulation? WithStandIns(ProfileDocument document, ModifierDto? modifier, CustomKinds? kinds) =>
		Cached(_WithStandIns, document, (object?)modifier ?? typeof(RouteSimulation), () => ProfileCompiler.Simulate(Profile(document), modifier, kinds, hasStandIns: true) is { } made
			? new RouteSimulation(document, kinds, made, negatesInput: false)
			: null);

	private static RouteSimulation? Cached(ConditionalWeakTable<ProfileDocument, Dictionary<object, RouteSimulation?>> table, ProfileDocument document, object key, Func<RouteSimulation?> make)
	{
		var made = table.GetValue(document, static _ => new(ReferenceEqualityComparer.Instance));
		if (!made.TryGetValue(key, out var simulation))
		{
			made[key] = simulation = make();
		}

		return simulation;
	}

	private static LoadedProfile Profile(ProfileDocument document) => new()
	{
		Document = document,
		Devices = document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty,
	};

	public int PartCount => _Route.Parts.Length;

	// An axis without a set rest is taken to be at its usual place, also if it was first read at an end. Only the details
	// start there (DetailsPane.Raw). The curves of the rows come from this one, and a row must look the same whether its
	// devices are connected, have been read already, or neither.
	/// <summary>A simulator of its own, with every input where it rests. For whoever wants to keep state.</summary>
	public AxisSimulator Open() => Open(source => DetailsInput.Rest(_Document, source, _Kinds));

	/// <summary>A simulator of its own.</summary>
	/// <param name="raw">Where each axis is that a modifier reads, from -1 to 1 over its travel.</param>
	public AxisSimulator Open(Func<AxisSourceDto, double> raw)
	{
		var simulator = _Route.Open();
		Move(simulator, raw);
		return simulator;
	}

	/// <summary>Moves every axis that a modifier reads.</summary>
	/// <param name="simulator">From <see cref="Open()"/>.</param>
	/// <param name="raw">Where each of them is, from -1 to 1 over its travel.</param>
	public void Move(AxisSimulator simulator, Func<AxisSourceDto, double> raw)
	{
		foreach (var source in simulator.AxisSources)
		{
			if (source is AxisBinding binding && Alias(binding.DeviceId) is { } alias)
			{
				simulator.SetAxis(binding.DeviceId, binding.Axis, raw(new DeviceAxisSourceDto { Device = alias, Axis = binding.Axis }));
			}
			else if (source is SimulatedAxis computed)
			{
				simulator.SetAxis(computed, AxisMath.Normalize(raw(computed.Source), ComputedInputs.AsDevice(_Document, computed.Source, _Kinds)));
			}
		}
	}

	/// <summary>Moves an axis of a device for every modifier that reads it, such as a lever.</summary>
	/// <param name="simulator">From <see cref="Open()"/>.</param>
	/// <param name="source">The axis. How it is read is in the route.</param>
	/// <param name="raw">-1 to 1 over its travel.</param>
	public bool SetAxis(AxisSimulator simulator, DeviceAxisSourceDto source, double raw) =>
		_Route.DeviceIds.TryGetValue(source.Device, out var id) && simulator.SetAxis(id, source.Axis, raw);

	public bool SetButton(AxisSimulator simulator, ButtonSourceDto source, bool pressed) =>
		_Route.Button(source) is { } button && simulator.SetButton(button, pressed);

	/// <summary>What the route makes of a position of its input while everything else is at rest.</summary>
	/// <param name="raw">-1 to 1 over the travel of its input.</param>
	/// <param name="part">Which of its outputs.</param>
	public AxisStages Stages(double raw, int part = 0) => Stages(_AtRest, raw, part);

	/// <summary>As <see cref="Stages(double,int)"/>, in the state that a simulator is in.</summary>
	public AxisStages Stages(AxisSimulator simulator, double raw, int part = 0)
	{
		var stages = simulator.Stages(Position(raw), part);
		return new(raw, stages.Read, stages.Scaled, stages.Modified, stages.Output);
	}

	/// <summary>What the simulator takes for a position of the input.</summary>
	public double Position(double raw) => _NegatesInput ? -raw : raw;

	/// <summary>The output for inputs from -1 to 1 in even steps while everything else is at rest.</summary>
	public void Sweep(Span<double> outputs, int part = 0) => Sweep(_AtRest, outputs, part);

	/// <summary>As <see cref="Sweep(Span{double},int)"/>, in the state that a simulator is in.</summary>
	public void Sweep(AxisSimulator simulator, Span<double> outputs, int part = 0)
	{
		Span<double> positions = stackalloc double[outputs.Length];
		for (var index = 0; index < positions.Length; index++)
		{
			positions[index] = Position(-1.0 + 2.0 * index / (positions.Length - 1));
		}

		simulator.Sweep(positions, outputs, part);
	}

	private string? Alias(int deviceId)
	{
		foreach (var (alias, id) in _Route.DeviceIds)
		{
			if (id == deviceId)
			{
				return alias;
			}
		}

		return null;
	}
}

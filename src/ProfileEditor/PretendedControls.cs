using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the details pretend that the controls are, to show what a modifier makes of that. Each one rests until somebody moves the slider that stands in for it.</summary>
public sealed class PretendedControls(TimeProvider clock)
{
	// Where the moved ones are, by input, so that every route of an input shows the same.
	private readonly Dictionary<string, double> _Moved = [];

	// By the key of each axis that has no other place here.
	private readonly Dictionary<string, NeutralKind?> _Seen = [];

	private Workspace _Work = null!;
	private LiveValues? _Values;
	private (string Owner, BlendedCurveDto Blend, object? Curves, object? Devices, CustomKinds Kinds, BlendSimulation? Simulated, BlendSimulation? Live)? _Blends;

	/// <summary>Which parts of a modifier with others inside are shown.</summary>
	public StageView View { get; private set; } = null!;

	/// <summary>To be called with each change of the parameters. Of another profile everything rests again.</summary>
	public void Follow(Workspace work, LiveValues? values)
	{
		if (!ReferenceEquals(_Work, work))
		{
			_Moved.Clear();
			_Work = work;
		}

		_Values = values;
	}

	/// <summary>Another modifier is shown: its first parts, and what has moved stays where it is.</summary>
	public void Begin()
	{
		_Seen.Clear();
		View = new()
		{
			Raw = Raw,
			Read = source => AxisMath.Normalize(Raw(source), RouteReading.InModifier(_Work.Document, source, _Work.Kinds)),
			Move = (source, value) =>
			{
				var read = RouteReading.InModifier(_Work.Document, source, _Work.Kinds);
				Move(read, DetailsInput.Raw(value, read));
			},
		};
	}

	/// <summary>Where an axis is, from -1 to 1 over its travel.</summary>
	// Nothing moved it, so it is where it was when it was read first, as in the bars and zones. The rows go on with its
	// usual place, see RouteSimulation.Open.
	public double Raw(AxisSourceDto source) =>
		_Moved.TryGetValue(DetailsInput.Key(source), out var value) ? value : DetailsInput.Rest(_Work.Document, source, _Work.Kinds, Seen(source));

	/// <summary>Whether somebody has moved the slider that stands in for an input.</summary>
	public bool IsMoved(AxisSourceDto source) => _Moved.ContainsKey(DetailsInput.Key(source));

	public void Move(AxisSourceDto source, double raw) => _Moved[DetailsInput.Key(source)] = raw;

	private NeutralKind? Seen(AxisSourceDto source)
	{
		if (source is not DeviceAxisSourceDto axis || _Values is null)
		{
			return null;
		}

		var key = LiveControls.KeyOf(axis);
		var seen = _Seen[key] = _Values.Controls.SeenAtRest(key);
		// Of a device that is gone, the running profile doesn’t know that.
		return seen is null || DeviceWaits.IsGone(_Work, axis) ? null : seen;
	}

	/// <summary>It is known only now where one of them rests.</summary>
	/// <returns>False if that changes nothing here.</returns>
	public bool SeeRest()
	{
		if (_Values is null || _Seen.All(known => _Values.Controls.SeenAtRest(known.Key) == known.Value))
		{
			return false;
		}

		// It starts again: that the lever is elsewhere is not a movement for a blend that holds something.
		if (_Blends is { } made)
		{
			_Blends = made with { Simulated = BlendSimulation.For(_Work.Document, made.Blend, made.Kinds, clock) };
		}

		return true;
	}

	/// <summary>A blend in the simulator of the library, once at the simulated input and lever and once at the live ones. Kept while the blend is the same, because it holds what the blend holds.</summary>
	/// <param name="owner">What the blend is a part of.</param>
	/// <param name="blend">The blend.</param>
	public (BlendSimulation? Simulated, BlendSimulation? Live) Blends(string owner, BlendedCurveDto blend)
	{
		var document = _Work.Document;
		if (_Blends is not { } made || made.Owner != owner || !ReferenceEquals(made.Curves, document.Curves) || !ReferenceEquals(made.Devices, document.Devices)
		    || !ReferenceEquals(made.Kinds, _Work.Kinds) || made.Blend != blend)
		{
			_Blends = made = (owner, blend, document.Curves, document.Devices, _Work.Kinds,
				BlendSimulation.For(document, blend, _Work.Kinds, clock), BlendSimulation.For(document, blend, _Work.Kinds, clock));
		}

		return (made.Simulated, made.Live);
	}

	// Where the slider is that stands for several levers of a route, or for more than the position of one.
	private static string LeverKey(string owner) => $"lever:{owner}";

	/// <summary>Where that slider was moved to. Null if nobody did.</summary>
	public double? MovedLever(string owner) => _Moved.TryGetValue(LeverKey(owner), out var moved) ? moved : null;

	public void MoveLever(string owner, double value) => _Moved[LeverKey(owner)] = value;

	/// <summary>What a blend reads from its lever, from 0 to 1.</summary>
	// The slider moves the lever itself if the blend reads just that. Otherwise it is the blend's factor.
	public double Lever(string owner, BlendedCurveDto blend) => RouteReading.Lever(_Work.Document, blend) is null && MovedLever(owner) is { } moved
		? moved
		: BlendLever.AtRest(_Work.Document, blend, _Work.Kinds, Raw);

	/// <summary>Moves the lever of a blend to where it reads a value.</summary>
	public void Pull(string owner, BlendedCurveDto blend, double value)
	{
		if (LeverAxes.Of(_Work.Document, blend.Factors.OrEmpty(), _Work.Kinds) is null)
		{
			MoveLever(owner, value);
		}
		else
		{
			View.Pull(blend, value);
		}
	}

	/// <summary>The lever of a blend is where it rests again.</summary>
	public void LetGo(string owner, BlendedCurveDto blend)
	{
		_Moved.Remove(LeverKey(owner));
		foreach (var lever in blend.Factors.OrEmpty().OfType<AxisValueDto>())
		{
			_Moved.Remove(DetailsInput.Key(lever.Source));
		}
	}
}
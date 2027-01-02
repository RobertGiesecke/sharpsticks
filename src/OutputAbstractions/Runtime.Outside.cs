using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

// Computed sources whose data comes from outside. They have a kind of their own among the computed slots, so a setup
// without any pays nothing for them in a frame.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>False in a preview: such a source gets no signal, and counts as one without data.</summary>
	private readonly bool _OpensOutsideSources;

	/// <summary>In the order in which they were made. Whoever builds the runtime has the same list, to close them if that fails.</summary>
	private readonly List<IOutsideRuntimeSource> _OutsideSources;

	/// <summary>Not null once a source has asked for it.</summary>
	private OutsideSignal? _OutsideSignal;

	/// <summary>Held while texts are asked for. The frame never takes it.</summary>
	private readonly Lock _ProblemGate = new();

	/// <summary>What can say why it doesn't work, with what it is in the setup.</summary>
	private readonly ImmutableArray<(object Part, IReportsProblem Reporter)> _ProblemReporters;

	private bool _AreReportersClosed;

	/// <summary>What runs beside the setup. Null for most of them.</summary>
	internal RunningCompanions? Companions { get; init; }

	/// <summary>Only for what is closed at the end, so nothing but a computed source gets it.</summary>
	public OutsideSignal? OutsideSignal => _OpensOutsideSources && _ComputedInputs is not null
		? _OutsideSignal ??= new(_ConditionChanged ??= new(false))
		: null;

	/// <summary>What the sources and outputs have opened together. Closed after all of them.</summary>
	private readonly OpenConnections _Connections = new();

	/// <summary>Not in a preview, for the same reason as <see cref="OutsideSignal"/>.</summary>
	TClient? IRuntimeContext.Open<TClient>(Connection<TClient> connection) where TClient : class =>
		_OpensOutsideSources ? _Connections.Open(connection) : null;

	TClient IButtonSinkContext.Open<TClient>(Connection<TClient> connection) => _Connections.Open(connection);

	/// <summary>Remembers it for the end at once, before anything else can fail.</summary>
	private IOutsideRuntimeSource? TakeOutside(object runtimeSource)
	{
		if (runtimeSource is not IOutsideRuntimeSource outside)
		{
			return null;
		}

		if (!_OutsideSources.Exists(known => ReferenceEquals(known, outside)))
		{
			_OutsideSources.Add(outside);
		}

		return outside;
	}

	/// <returns>False if it has lost its data. What reads it has to know that.</returns>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private bool ResolveOutside(ref ComputedSlot slot, bool afterLoss)
	{
		if (slot.Outside is { } outside ? _OpensOutsideSources && outside.IsAvailable : _AxisAvailable[slot.AxisInputs[0]])
		{
			if (slot.Button is null && slot.Loss != 0)
			{
				slot.Loss = 0;
				_RecoveringStates--;
			}

			ResolveCustom(ref slot, afterLoss);
			return true;
		}

		// As with a lost device: released and at rest, unless the setup wants it to be unavailable. An axis that is made from a value always rests.
		var isNeutral = _LostIsNeutral || slot.Outside is null;
		if (slot.Button is null)
		{
			if (isNeutral && slot.Loss == 0)
			{
				slot.Loss = WasLost;
				_RecoveringStates++;
			}

			_AxisValues[slot.Slot] = 0.0;
			// A value has no rest, so it isn't there.
			_AxisAvailable[slot.Slot] = isNeutral && slot.Axis is not null;
			_AxisLost[slot.Slot] = isNeutral ? LossCause.Outside | ReadsLost(in slot) : LossCause.None;
		}
		else
		{
			if (isNeutral)
			{
				AfterLoss(ref slot, LossCause.Outside, false);
			}

			_ButtonsPressed[slot.Slot] = false;
			_ButtonsAvailable[slot.Slot] = isNeutral;
		}

		return !isNeutral;
	}

	/// <summary>Everything that can say what keeps it from working. A further kind of parts only has to be added here.</summary>
	private ImmutableArray<(object, IReportsProblem)> FindProblemReporters()
	{
		var reporters = ImmutableArray.CreateBuilder<(object, IReportsProblem)>();
		for (var number = 0; number < _ComputedSlotBuilder!.Count; number++)
		{
			var slot = _ComputedSlotBuilder[number];
			if (_ComputedSourceBuilder![number] is { } source && slot.Custom is IReportsProblem reporter)
			{
				reporters.Add((source, reporter));
			}
		}

		if (_ExtensionOutputs is { } outputs)
		{
			reporters.AddRange(outputs.Reporters);
		}

		reporters.AddRange(_Connections.Reporters);
		foreach (var call in _Calls ?? [])
		{
			reporters.Add((call.Call, call));
		}

		return reporters.ToImmutable();
	}

	bool ITraceableRuntime.HasProblemReporters => !_ProblemReporters.IsEmpty || Companions is { IsEmpty: false };

	void ITraceableRuntime.ReadProblems(ICollection<PartProblem> problems)
	{
		if (_ProblemReporters.IsEmpty && Companions is null)
		{
			return;
		}

		lock (_ProblemGate)
		{
			if (_AreReportersClosed)
			{
				return;
			}

			foreach (var (part, reporter) in _ProblemReporters)
			{
				string? text;
				var isFault = true;
				try
				{
					text = reporter.Problem;
					isFault = reporter.IsFault;
				}
				// It is somebody else's code, and what is wrong with it is just what the user wants to know.
				catch (Exception exception)
				{
					text = exception.Message;
				}

				// A connection without a text works, and the editor says so.
				if (!string.IsNullOrWhiteSpace(text) || part is Connection)
				{
					problems.Add(new(part, text ?? string.Empty, isFault));
				}
			}

			Companions?.ReadProblems(problems);
		}
	}

	/// <summary>They are about to be closed. Whoever is just asking one comes to the end first.</summary>
	private void IgnoreReporters()
	{
		lock (_ProblemGate)
		{
			_AreReportersClosed = true;
		}
	}
}

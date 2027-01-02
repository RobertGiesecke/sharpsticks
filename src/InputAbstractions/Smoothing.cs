namespace SharpSticks.InputAbstractions;

/// <summary>
/// Softens what comes in over time: a hand that trembles, a worn sensor that jumps, or the number of a game that only comes ten times per
/// second. It can be a step among the modifiers of a route, or work on an output axis, whatever drives that.
/// </summary>
/// <remarks>
/// <para>It always ends exactly where its input is. Until then, the runtime makes frames without any input.</para>
/// <para>The time of a pause doesn't count, nor the time in a mode in which the route doesn't work.</para>
/// </remarks>
public sealed record Smoothing : IAxisModifier
{
	/// <summary>The most that <see cref="IgnoreSpikes"/> can be.</summary>
	public static TimeSpan LongestSpike { get; } = TimeSpan.FromMilliseconds(200);

	/// <summary>
	/// A change that is over again within this time never comes through. Everything else comes about this much later. At most
	/// <see cref="LongestSpike"/>.
	/// </summary>
	[ConfigName("ignoreSpikesMs")]
	public TimeSpan IgnoreSpikes { get; init; }

	/// <summary>How softly it follows. After this time about a third of the way is left, after three times as long almost nothing.</summary>
	[ConfigName("overMs")]
	public TimeSpan Over { get; init; } = TimeSpan.FromMilliseconds(50);

	/// <summary>
	/// How much less it smooths while the input moves fast, from 0 to 1: calm when held still, and quick when moved. At 1, a fast move isn't
	/// smoothed at all.
	/// </summary>
	public double FollowFastMoves { get; init; }

	/// <summary>Another time for the way down, such as for a light that goes on at once and fades away. Null: the same as <see cref="Over"/>.</summary>
	[AdvancedSetting, ConfigName("fallingMs")]
	public TimeSpan? Falling { get; init; }

	/// <summary>It never moves faster than from one end to the other in this time. Null: no limit.</summary>
	[AdvancedSetting, ConfigName("fullTravelMs")]
	public TimeSpan? FullTravel { get; init; }

	/// <summary>
	/// Names it for <see cref="CurveTuning"/>. In a runtime that was built for live tuning, all of its numbers can then change while it runs.
	/// </summary>
	public string? Id { get; init; }

	/// <summary>Whether it changes anything.</summary>
	internal bool IsNeeded => IgnoreSpikes > TimeSpan.Zero || Over > TimeSpan.Zero || Falling > TimeSpan.Zero || FullTravel > TimeSpan.Zero;

	/// <exception cref="ArgumentOutOfRangeException">A number is outside its limits.</exception>
	internal void Check()
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(IgnoreSpikes, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(IgnoreSpikes, LongestSpike);
		ArgumentOutOfRangeException.ThrowIfLessThan(Over, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThan(Falling ?? TimeSpan.Zero, TimeSpan.Zero, nameof(Falling));
		ArgumentOutOfRangeException.ThrowIfLessThan(FullTravel ?? TimeSpan.Zero, TimeSpan.Zero, nameof(FullTravel));
		if (FollowFastMoves is not (>= 0.0 and <= 1.0))
		{
			throw new ArgumentOutOfRangeException(nameof(FollowFastMoves), FollowFastMoves, "This goes from 0 to 1.");
		}
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice => CreateRuntime(context, FullAxis);

	/// <param name="context">The runtime.</param>
	/// <param name="travel">From one end to the other of what comes in.</param>
	internal IRuntimeAxisModifier CreateRuntime(IRuntimeContext context, double travel)
	{
		Check();
		// Each route has its own: they have different inputs.
		var modifier = new RuntimeModifier(this, context, travel);
		if (Id is { } id)
		{
			context.LiveTuning?.Add(id, modifier);
		}

		return modifier;
	}

	/// <summary>From one end of an output axis to the other.</summary>
	internal const double FullAxis = 2.0;

	private sealed class RuntimeModifier : IRuntimeAxisModifier, ISuspendableRuntimeModifier, IHandsOverState, IStatefulRuntimeModifier, ITunableModifier, ILettingGoRuntimeModifier
	{
		private readonly SmoothingFilter _Filter;
		private readonly ITimeSource _Time;
		private readonly FrameRequest? _Frames;
		private long _LastTime;

		public RuntimeModifier(Smoothing smoothing, IRuntimeContext context, double travel)
		{
			_Filter = new(smoothing, travel);
			_Time = context.TimeSource;
			_Frames = context.FrameRequest;
			StatefulModifiers.Add(this);
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			if (applyMode == ApplyMode.Peek)
			{
				// Where it is for what it has, and where it will end for anything else.
				return _Filter.HasStarted && input == _Filter.Raw ? _Filter.Value : input;
			}

			var now = _Time.GetTimestamp();
			var value = _Filter.Step(input, (now - _LastTime) / (double)_Time.Frequency);
			_LastTime = now;
			if (!_Filter.IsSettled)
			{
				_Frames?.IsWanted = true;
			}

			return value;
		}

		public void SkipInactiveTime(long elapsedTicks) => _LastTime += elapsedTicks;

		public void LetGo() => _Filter.Forget();

		public void TakeStateOf(IRuntimeAxisModifier previous) => TakeState(previous);

		public bool TryTakeState(IStatefulRuntimeModifier previous) => TakeState(previous);

		private bool TakeState(object previous)
		{
			if (previous is not RuntimeModifier other)
			{
				return false;
			}

			_Filter.ContinueFrom(other._Filter);
			_LastTime = other._LastTime;
			return true;
		}

		public object? Prepare(IAxisModifier parameters) => parameters as Smoothing;

		public void Take(object prepared) => _Filter.Take((Smoothing)prepared);
	}
}

public static class SmoothingExtensions
{
	/// <summary>Smooths what this modifier gives, as in <c>curve.Smoothed(TimeSpan.FromMilliseconds(80))</c>.</summary>
	/// <inheritdoc cref="ToSmoothing"/>
	public static ModifierChain Smoothed(this IAxisModifier modifier, TimeSpan? over = null, TimeSpan ignoreSpikes = default, double followFastMoves = 0.0, TimeSpan? falling = null, TimeSpan? fullTravel = null) =>
		modifier.Then(ToSmoothing(over, ignoreSpikes, followFastMoves, falling, fullTravel));

	/// <param name="over"><see cref="Smoothing.Over"/>. Null: as usual.</param>
	/// <param name="ignoreSpikes"><see cref="Smoothing.IgnoreSpikes"/></param>
	/// <param name="followFastMoves"><see cref="Smoothing.FollowFastMoves"/></param>
	/// <param name="falling"><see cref="Smoothing.Falling"/></param>
	/// <param name="fullTravel"><see cref="Smoothing.FullTravel"/></param>
	internal static Smoothing ToSmoothing(TimeSpan? over, TimeSpan ignoreSpikes, double followFastMoves, TimeSpan? falling, TimeSpan? fullTravel)
	{
		var smoothing = new Smoothing { IgnoreSpikes = ignoreSpikes, FollowFastMoves = followFastMoves, Falling = falling, FullTravel = fullTravel };
		return over is { } time ? smoothing with { Over = time } : smoothing;
	}
}

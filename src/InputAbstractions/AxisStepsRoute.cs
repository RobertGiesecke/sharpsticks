namespace SharpSticks.InputAbstractions;

/// <summary>What <see cref="AxisStepsExtensions.RouteSteps"/> presses, and how often.</summary>
public sealed record AxisStepsOptions
{
	/// <summary>Pressed once for each step up. Null: nothing happens on the way up.</summary>
	public ButtonTarget? More { get; init; }

	/// <summary>Pressed once for each step down. Null: nothing happens on the way down.</summary>
	public ButtonTarget? Less { get; init; }

	/// <summary>How long a step is, as a share of the whole travel: with 0.05 there are 20 presses from one end to the other.</summary>
	public double Every { get; init; } = 0.05;

	/// <summary>
	/// How far past the middle between two steps the axis has to go, so that a trembling hand presses nothing. Counted as
	/// <see cref="AxisZoneState.Margin"/>, in the unit of the axis, and never more than two fifths of a step. Null: that of the <see cref="Settings"/>.
	/// </summary>
	[AdvancedSetting, InPlaceOf(nameof(Settings), nameof(ZoneSettings.Margin))]
	public double? Margin { get; init; }

	/// <summary>
	/// How long each press lasts, and the pause after it. Steps that come faster than that wait for their turn. Null: that of the <see cref="Settings"/>.
	/// </summary>
	[AdvancedSetting, ConfigName("pulseMs")]
	public TimeSpan? PulseDuration { get; init; }

	/// <summary>Named settings that count here. Null: those of the mode, the profile or this PC.</summary>
	public ZoneSettings? Settings { get; init; }

	/// <summary>What is wrong with its numbers. Null if nothing is.</summary>
	public string? FindFault() =>
		!(Every is >= SmallestStep and <= 1.0) ? "A step is from 0.1 % of the travel to all of it."
		: Margin is { } margin && !(margin >= 0.0) ? "The margin can't be below 0."
		: PulseDuration is { } pulse && pulse <= TimeSpan.Zero ? "A press needs some time."
		: null;

	private const double SmallestStep = 0.001;
}

/// <summary>
/// Made by <see cref="AxisStepsExtensions.RouteSteps"/>. Becomes one button route for each of the two outputs, so anything that can be
/// pressed works, also a key or the mouse wheel.
/// </summary>
public sealed record AxisStepsRoute : ICombinedRoute, IConfigurableRoute
{
	public required IAxisSource Source { get; init; }
	public required AxisStepsOptions Options { get; init; }

	/// <exception cref="InvalidOperationException">The options don't fit together.</exception>
	public IEnumerable<IRoute> GetRoutes()
	{
		if (Options.FindFault() is { } problem)
		{
			throw new InvalidOperationException($"Steps of an axis: {problem}");
		}

		if (Options is { More: null, Less: null })
		{
			throw new InvalidOperationException("Steps of an axis need an output for more or for less.");
		}

		// Both read the same one, so the presses of the two never overlap.
		var presses = new StepPresses
		{
			Axis = Source, Every = Options.Every, Margin = Options.Margin, PulseDuration = Options.PulseDuration, Settings = Options.Settings,
			HasMore = Options.More is not null, HasLess = Options.Less is not null,
		};
		return [..RouteTo(Options.More, 1.0), ..RouteTo(Options.Less, -1.0)];

		IEnumerable<IRoute> RouteTo(ButtonTarget? target, double press) =>
			target is null ? [] : [target.CreateRoute(new ComparedState { Value = presses, Sign = CompareSign.Equal, Number = press })];
	}
}

public static class AxisStepsExtensions
{
	/// <summary>
	/// Presses one output for each step that the axis moves up, and another one for each step down, such as the keys for the volume or the mouse
	/// wheel: <c>lever.RouteSteps(new() { More = NamedKey.VolumeUp, Less = NamedKey.VolumeDown, Every = 0.05 })</c>.
	/// </summary>
	/// <remarks>
	/// Where the axis is at the start, or when its device comes back, is no step, nor what it moves in a pause or while another layer is active.
	/// </remarks>
	public static AxisStepsRoute RouteSteps(this IAxisSource axis, AxisStepsOptions options) => new() { Source = axis, Options = options };
}

/// <summary>1 while the output for more is pressed, -1 while the one for less is, and 0 in between.</summary>
internal sealed record StepPresses : IComputedValueSource
{
	public required IAxisSource Axis { get; init; }
	public required double Every { get; init; }
	public required double? Margin { get; init; }
	public required TimeSpan? PulseDuration { get; init; }
	public required ZoneSettings? Settings { get; init; }

	/// <summary>Whether steps in this direction press something. If not, those of the other one don't wait for them.</summary>
	public required bool HasMore { get; init; }

	/// <inheritdoc cref="HasMore"/>
	public required bool HasLess { get; init; }

	public bool IsWhole => true;
	public NumberRange? UsualRange => new(-1.0, 1.0);

	public void FillDevices(ICollection<int> deviceIds) => Axis.FillDevices(deviceIds);

	public IRuntimeValueSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice => new Runtime(this, context);

	private sealed class Runtime(StepPresses steps, IRuntimeContext context) : IRuntimeValueSource, ISuspendableRuntimeModifier, ILettingGoRuntimeModifier
	{
		private readonly AxisSourceSlot _Axis = context.RegisterAxisSource(steps.Axis);
		private readonly ITimeSource _Time = context.TimeSource;
		private readonly FrameRequest? _Frames = context.FrameRequest;
		private readonly double _Lowest = AxisArithmetic.Lowest(steps.Axis);
		private readonly double _PerUnit = 1.0 / ((1.0 - AxisArithmetic.Lowest(steps.Axis)) * steps.Every);

		private readonly FollowedSettings<ZoneSettings> _Settings = context.Follow(steps.Settings);

		// In steps, as everything that follows.
		private bool _HasPlace;
		private double _Place;

		/// <summary>How many presses still have to come. Below 0 for less.</summary>
		private double _Waiting;
		private double _Press;
		private long _Until = long.MinValue;

		public double GetValue(InputFrame frame)
		{
			var at = (frame.GetAxisValue(_Axis) - _Lowest) * _PerUnit;
			// Half a step is the middle between two.
			var edge = 0.5 + Math.Min((steps.Margin ?? _Settings.Current.MarginOn(_Lowest)) * _PerUnit, 0.4);
			if (!_HasPlace)
			{
				_Place = Math.Round(at);
				_HasPlace = true;
			}
			else if (Math.Abs(at - _Place) > edge)
			{
				// The nearest step for which it has gone far enough.
				var place = at > _Place ? Math.Floor(at + 1.0 - edge) : Math.Ceiling(at - 1.0 + edge);
				// Those of the other direction that haven't come yet are no longer needed.
				_Waiting += place - _Place;
				_Waiting = Math.Clamp(_Waiting, steps.HasLess ? double.NegativeInfinity : 0.0, steps.HasMore ? double.PositiveInfinity : 0.0);
				_Place = place;
			}

			if (_Press != 0.0 || _Waiting != 0.0)
			{
				PressNext();
			}

			return _Press;
		}

		private void PressNext()
		{
			var now = _Time.GetTimestamp();
			if (now >= _Until)
			{
				_Press = _Press != 0.0 ? 0.0 : Math.Sign(_Waiting);
				_Waiting -= _Press;
				_Until = now + (long)((steps.PulseDuration?.TotalMilliseconds ?? _Settings.Current.PulseMs) / 1000.0 * _Time.Frequency);
			}

			if (_Press != 0.0 || _Waiting != 0.0)
			{
				_Frames?.IsWanted = true;
			}
		}

		/// <summary>Where it is next is where it starts.</summary>
		public void LetGo() => (_HasPlace, _Waiting, _Press) = (false, 0.0, 0.0);

		public void SkipInactiveTime(long elapsedTicks) => LetGo();
	}
}

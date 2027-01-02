using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

// Zones that only count if the axis comes from one side. See ZoneEntry. All others pay one check for it.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>A state of the library, but made like one from outside: so the usual zones need no place for the side.</summary>
	private sealed class DirectedZone(AxisZoneState zone, AxisSourceSlot axis, FollowedSettings<ZoneSettings> settings) : IRuntimeButtonSource, ILettingGoRuntimeModifier
	{
		private readonly double _MostBelow = ZoneSide.MostMargin(zone.Min - AxisArithmetic.Lowest(zone.Axis));
		private readonly double _MostAbove = ZoneSide.MostMargin(1.0 - zone.Max);
		private readonly double _Lowest = AxisArithmetic.Lowest(zone.Axis);
		private ZoneSide _Side;
		private bool _IsOn;

		/// <summary>Kept from when the axis comes in until it is out.</summary>
		private double _Margin = zone.Margin ?? settings.Current.MarginOn(AxisArithmetic.Lowest(zone.Axis));

		public bool IsPressed(InputFrame frame)
		{
			var value = frame.GetAxisValue(axis);
			if (!_IsOn)
			{
				_Margin = zone.Margin ?? settings.Current.MarginOn(_Lowest);
			}

			var (below, above) = (Math.Min(_Margin, _MostBelow), Math.Min(_Margin, _MostAbove));
			var isInside = value >= zone.Min && value <= zone.Max;
			_IsOn = _IsOn ? value >= zone.Min - below && value <= zone.Max + above : isInside && _Side.Allows(zone.Entry);
			if (!isInside)
			{
				_Side.Leave(value, zone.Min, zone.Max, below, above);
			}

			return _IsOn != zone.Inverted;
		}

		/// <summary>Where the axis is when it is back says nothing about where it came from.</summary>
		public void LetGo()
		{
			_IsOn = false;
			_Side.Forget();
		}

		public void ContinueFrom(DirectedZone other) => (_IsOn, _Side) = (other._IsOn, other._Side);
	}

	private int AddDirectedZone(AxisZoneState zone)
	{
		var axis = RegisterInputs(zone, () => AddAxisSource(zone.Axis));
		return AddComputed(new()
		{
			Kind = ComputedKind.CustomButton, Slot = _ButtonSourceRegistry!.Count, Button = new DirectedZone(zone, axis, Follow(zone.Settings)),
			AxisInputs = [axis.Index], ButtonInputs = [],
		}, zone);
	}

	/// <summary>Also while the layer of the route isn't active: the axis moves there too.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private void NoteSide(OutputAxisToButtonRoute route)
	{
		if (!_Frame.IsAxisAvailable(route.SourceSlot) || _Frame.IsAxisLost(route.SourceSlot))
		{
			route.Side.Forget();
			return;
		}

		var value = _Frame.GetAxisValue(route.SourceSlot);
		if (value < route.Min || (route.IncludeMax ? value > route.Max : value >= route.Max))
		{
			var lowest = AxisArithmetic.Lowest(route.Source);
			var margin = route.Settings.Current.SetMarginOn(lowest);
			route.Side.Leave(value, route.Min, route.Max,
				Math.Min(margin, ZoneSide.MostMargin(route.Min - lowest)), Math.Min(margin, ZoneSide.MostMargin(1.0 - route.Max)));
		}
	}

	private void ContinueZoneSides(Runtime<TInputDevice, TOutputDevice> old)
	{
		foreach (var route in _AxisToButtonRoutes)
		{
			if (route.Entry == ZoneEntry.Any)
			{
				continue;
			}

			foreach (var before in old._AxisToButtonRoutes)
			{
				if (before.Entry != ZoneEntry.Any && before.Min.Equals(route.Min) && before.Max.Equals(route.Max) && ModifierHandover.IsSameInput(route.Source, before.Source))
				{
					route.Side = before.Side;
					break;
				}
			}
		}
	}
}

using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the axis of a rule is now, as the rule reads it.</summary>
internal readonly struct AxisPlace
{
	private readonly string? _Key;
	private readonly DeviceAxisSourceDto? _Reading;
	private readonly bool _IsMouse;
	private readonly bool _IsCentered;
	private readonly bool _IsInverted;
	private readonly double _Deadzone;

	public AxisPlace(Workspace work, AxisSourceDto source)
	{
		_Key = ControlsModel.Find(work, new RouteText(work.Document).Source(source)) is { } spot ? LiveControl.KeyOf(spot.Group, spot.Origin) : null;
		_IsMouse = source is MouseAxisSourceDto;
		if (source is ComputedAxisSourceDto computed)
		{
			_IsCentered = ComputedInputs.Schema(work.Kinds, ComputedInputs.Find(work.Document, computed.Source))?.Centered == true;
			(_IsInverted, _Deadzone) = (computed.Invert == true, computed.Deadzone ?? 0.0);
		}
		else if (source is DeviceAxisSourceDto)
		{
			_Reading = RouteReading.InModifier(work.Document, source, work.Kinds) as DeviceAxisSourceDto;
		}
	}

	/// <summary>Of the input, see <see cref="LiveControl.Key"/>.</summary>
	public string? Key => _Key;

	/// <summary>Without data the rule doesn't count. The mouse always has some.</summary>
	public bool HasData(LiveValues values) => _IsMouse || (_Key is not null && values.Controls.Of(_Key)?.Value is not null);

	/// <returns>From 0 at the low end to 1. Null if nobody can tell.</returns>
	public double? Find(LiveValues? values)
	{
		if (_IsMouse || _Key is null || values?.Controls.Of(_Key)?.Value is not { } raw)
		{
			return null;
		}

		var (mode, value) = _Reading is { } reading
			? (reading.Mode ?? AxisMode.Signed, AxisMath.Normalize(raw, reading))
			: (_IsCentered ? AxisMode.Signed : AxisMode.Unsigned, AxisArithmetic.Read(raw, _IsCentered ? AxisMode.Signed : AxisMode.Unsigned, _IsInverted, _Deadzone));
		// Finer than can be seen, and a part that shows it is only drawn again when it changes.
		return Math.Round(Math.Clamp(mode == AxisMode.Unsigned ? value : (value + 1.0) / 2.0, 0.0, 1.0), 3);
	}
}

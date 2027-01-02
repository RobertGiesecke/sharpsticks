using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where the axis of a rule is now, as the rule reads it. Or the number of a value.</summary>
internal readonly struct AxisPlace
{
	private readonly string? _Key;
	private readonly DeviceAxisSourceDto? _Reading;
	private readonly bool _IsMouse;
	private readonly bool _IsCentered;
	private readonly bool _IsInverted;
	private readonly bool _IsNumber;
	private readonly double _Deadzone;

	public AxisPlace(Workspace work, AxisSourceDto source)
	{
		_Key = ControlsModel.Find(work, new RouteText(work.Document).Source(source)) is { } spot ? LiveControl.KeyOf(spot.Group, spot.Origin) : null;
		_IsMouse = source is MouseAxisSourceDto;
		if (source is ComputedAxisSourceDto computed)
		{
			_IsCentered = ComputedInputs.Schema(work.Kinds, ComputedInputs.Find(work.Document, computed.Source))?.Centered == true;
			_IsNumber = ComputedInputs.NumberOf(work, source) is not null;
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

	private AxisMode Mode => _Reading is { } reading ? reading.Mode ?? AxisMode.Signed : _IsCentered ? AxisMode.Signed : AxisMode.Unsigned;

	/// <returns>From 0 at the low end to 1, or the number of a value, which has no ends. Null if nobody can tell.</returns>
	public double? Find(LiveValues? values) => Read(values) is not { } value ? null : _IsNumber ? value
		// Finer than can be seen, and a part that shows it is only drawn again when it changes.
		: Math.Round(Math.Clamp(Mode == AxisMode.Unsigned ? value : (value + 1.0) / 2.0, 0.0, 1.0), 3);

	/// <returns>In the range that the axis is read in, or the number of the value. Null if nobody can tell.</returns>
	public double? Read(LiveValues? values) => _IsMouse || _Key is null || values?.Controls.Of(_Key)?.Value is not { } raw ? null
		: _IsNumber ? raw
		: _Reading is { } reading ? AxisMath.Normalize(raw, reading)
		: AxisArithmetic.Read(raw, Mode, _IsInverted, _Deadzone);
}

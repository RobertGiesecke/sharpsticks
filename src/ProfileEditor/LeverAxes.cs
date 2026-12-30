using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The axes of the levers of a blend or of a fine axis, for one slider: the lever that is pulled furthest counts, and the
/// slider moves all of them. What a lever gives, after its range and a curve of its own, comes from <see cref="StageMath"/>.
/// </summary>
public sealed class LeverAxes
{
	/// <param name="Source">As the running profile reads it.</param>
	/// <param name="Pull">Null if the profile doesn't say where the axis rests. What is read counts then.</param>
	private readonly record struct Entry(AxisSourceDto Source, LeverPull? Pull)
	{
		public double At(double raw) => Pull?.At(raw) ?? BlendLever.Read(raw, Source);
	}

	private readonly ImmutableArray<Entry> _Axes;

	private LeverAxes(ImmutableArray<Entry> axes)
	{
		_Axes = axes;
		Key = string.Join('|', axes.Select(static axis => DetailsInput.Key(axis.Source)).Distinct().Order(StringComparer.Ordinal));
		LiveKeys = [..Devices.Select(LiveControls.KeyOf).Distinct()];
	}

	/// <summary>Null without levers, or if one of them is not the value of an axis, such as a custom modifier.</summary>
	public static LeverAxes? Of(ProfileDocument document, ImmutableArray<ModifierDto> levers, CustomKinds? kinds) =>
		levers.IsEmpty || !levers.All(static lever => lever is AxisValueDto { Source: DeviceAxisSourceDto or ComputedAxisSourceDto }) ? null : new(
		[
			..levers.Cast<AxisValueDto>().Select(lever => new Entry(RouteReading.InModifier(document, lever.Source, kinds), RouteReading.Pull(document, [lever with { Modifier = null }]))),
		]);

	/// <summary>The same for the same axes, however each of them is read.</summary>
	public string Key { get; }

	/// <summary>The live controls that say where the levers are.</summary>
	public ImmutableArray<string> LiveKeys { get; }

	private IEnumerable<DeviceAxisSourceDto> Devices => _Axes.Select(static axis => axis.Source).OfType<DeviceAxisSourceDto>().Where(static axis => !ComputedInputs.IsAsDevice(axis));

	/// <summary>How far they are pulled, from 0 to 1.</summary>
	/// <param name="raw">Where each axis is, from -1 to 1 over its travel.</param>
	public double At(Func<AxisSourceDto, double> raw) => _Axes.Max(axis => axis.At(raw(axis.Source)));

	/// <summary>How far they are pulled as their devices report it. Null as long as none does.</summary>
	public double? Live(LiveControls controls)
	{
		double? furthest = null;
		foreach (var axis in _Axes)
		{
			if (axis.Source is DeviceAxisSourceDto device && controls.Of(device) is { } raw && axis.At(raw) is var pulled && !(furthest >= pulled))
			{
				furthest = pulled;
			}
		}

		return furthest;
	}

	/// <param name="pulled">From 0 to 1.</param>
	/// <param name="move">Puts an axis somewhere, from -1 to 1 over its travel.</param>
	public void Pull(double pulled, Action<AxisSourceDto, double> move)
	{
		foreach (var axis in _Axes)
		{
			move(axis.Source, axis.Pull?.Raw(pulled) ?? DetailsInput.Raw(pulled, axis.Source));
		}
	}
}
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>How a split axis turns its input into its two outputs, for the graph and the values in the details.</summary>
public sealed class SplitShape
{
	private readonly (double Scale, double Offset)? _Lower;
	private readonly (double Scale, double Offset)? _Upper;
	private readonly (double Scale, double Offset) _LowerOutput;
	private readonly (double Scale, double Offset) _UpperOutput;

	private SplitShape(SplitAxisRouteDto split, AxisSourceDto? source)
	{
		(Source, Lowest) = (source, LowestOf(source));
		(SplitAt, Gap) = (split.SplitAt ?? SplitMath.Middle(Lowest), split.Gap ?? 0.0);
		_Lower = SplitMath.LineOf(isUpper: false, Lowest, SplitAt, Gap);
		_Upper = SplitMath.LineOf(isUpper: true, Lowest, SplitAt, Gap);
		var travel = split.Travel ?? SplitTravel.Whole;
		_LowerOutput = SplitMath.OutputOf(travel, split.Lower.Invert ?? false);
		_UpperOutput = SplitMath.OutputOf(travel, split.Upper.Invert ?? false);
	}

	public static SplitShape Of(ProfileDocument document, SplitAxisRouteDto split, CustomKinds? kinds) =>
		new(split, RouteReading.Source(document, split, AxisUse.Main, kinds));

	/// <summary>The lowest value of an axis as it is read: 0 or -1.</summary>
	public static double LowestOf(AxisSourceDto? source) => source is DeviceAxisSourceDto { Mode: AxisMode.Unsigned } ? 0.0 : -1.0;

	/// <summary>Where an axis is split while the profile says nothing.</summary>
	public static double MiddleOf(AxisSourceDto? source) => SplitMath.Middle(LowestOf(source));

	/// <summary>The input as the running profile reads it.</summary>
	public AxisSourceDto? Source { get; }

	public double Lowest { get; }
	public double SplitAt { get; }
	public double Gap { get; }

	/// <summary>How far the input is pushed into a half, from 0 to 1. NaN if the half has no travel.</summary>
	public double Pushed(bool isUpper, double input) =>
		(isUpper ? _Upper : _Lower) is var (scale, offset) ? Math.Clamp(input * scale + offset, 0.0, 1.0) : double.NaN;

	/// <summary>The other way: where the input is for that. Null if the half has no travel.</summary>
	public double? Input(bool isUpper, double pushed) => (isUpper ? _Upper : _Lower) is var (scale, offset) ? (pushed - offset) / scale : null;

	/// <summary>What the output of a half gets.</summary>
	/// <param name="isUpper">Which half.</param>
	/// <param name="curved">What its modifier has made of how far the input is pushed.</param>
	public double Output(bool isUpper, double curved)
	{
		var (scale, offset) = isUpper ? _UpperOutput : _LowerOutput;
		return Math.Clamp(curved * scale + offset, -1.0, 1.0);
	}

	/// <summary>What has come out of the modifier of a half if its output gets this.</summary>
	public double FromOutput(bool isUpper, double output)
	{
		var (scale, offset) = isUpper ? _UpperOutput : _LowerOutput;
		return (output - offset) / scale;
	}
}

/// <summary>The live values of a split axis as it is edited, which can differ from the one that runs.</summary>
public sealed class SplitLive
{
	private readonly Func<LiveSample, double?> _Read;
	private readonly LiveFlow _Lower;
	private readonly LiveFlow _Upper;
	private readonly SplitShape _Shape;
	private readonly bool _IsApplied;

	/// <param name="work">The profile.</param>
	/// <param name="split">As it is edited.</param>
	/// <param name="values">Knows which state of the profile runs.</param>
	/// <param name="shape">That of <paramref name="split"/>.</param>
	/// <param name="isOff">The connected device doesn't have the input.</param>
	public SplitLive(Workspace work, SplitAxisRouteDto split, LiveValues? values, SplitShape shape, bool isOff)
	{
		_Shape = shape;
		_Read = Reader(work, split, values, shape);
		_IsApplied = LivePreview.For(work, split, values) is null;
		_Lower = LiveFlow.For(work, split, ModifierSlots.Lower, values, isOff: isOff);
		_Upper = LiveFlow.For(work, split, ModifierSlots.Upper, values, isOff: isOff);
	}

	/// <summary>What goes through the modifier of a half.</summary>
	public LiveFlow FlowOf(bool isUpper) => isUpper ? _Upper : _Lower;

	/// <summary>Where the input is in the range in which the edited route reads it. NaN if that isn't known.</summary>
	public double Input(LiveSample sample) => _Read(sample) ?? double.NaN;

	/// <summary>What the output of a half gets, or would get from the edited route. NaN if that isn't known.</summary>
	public double Output(bool isUpper, LiveSample sample)
	{
		var part = sample.Part(isUpper ? ModifierSlots.Upper : ModifierSlots.Lower) is { Active: true } of ? of.Position ?? of.Output : null;
		return _IsApplied && part is { } now ? now
			: FlowOf(isUpper).At(sample) is var (_, curved) && !double.IsNaN(curved) ? _Shape.Output(isUpper, curved)
			: part ?? double.NaN;
	}

	/// <summary>What the edited route reads where the live input is. Null if the running one has another input.</summary>
	internal static Func<LiveSample, double?> Reader(Workspace work, SplitAxisRouteDto split, LiveValues? values, SplitShape shape)
	{
		var running = values is not null && ReferenceEquals(values.Work, work) ? values.Source! : work.Applied;
		if (ReferenceEquals(running, work.Document))
		{
			return static sample => sample.Normalized;
		}

		var before = running.Routes.OrEmpty().FirstOrDefault(route => route.Id == split.Id) is { } applied ? RouteReading.Source(running, applied, work.Kinds) : null;
		return before is null || shape.Source is not { } source ? static _ => null
			: before == source ? static sample => sample.Normalized
			: DetailsInput.Key(before) == DetailsInput.Key(source) ? sample => sample.Raw is { } raw ? AxisMath.Normalize(raw, source) : null
			: static _ => null;
	}
}

using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The axes a route reads directly, by the path that <see cref="AxisReading.SourcesOf"/> gives them.</summary>
public static class RouteSources
{
	public const string First = "first.source";
	public const string Second = "second.source";

	/// <summary>What the details call the input, and the second one of a merged axis.</summary>
	public const string InputLabel = "Input";
	public const string SecondLabel = "Input 2";

	public static AxisSourceDto? Get(RouteDto route, string path) => (route, path) switch
	{
		(ZonesRouteDto zones, _) => zones.Source,
		(FineAxisRouteDto fine, _) => fine.Source,
		(AbsoluteRelativeRouteDto relative, _) => relative.Source,
		(MergedAxisRouteDto merged, First) => merged.First.Source,
		(MergedAxisRouteDto merged, _) => merged.Second.Source,
		_ => RouteModifier.Source(route),
	};

	public static RouteDto Set(RouteDto route, string path, AxisSourceDto source) => (route, path) switch
	{
		(ZonesRouteDto zones, _) => zones with { Source = source },
		(FineAxisRouteDto fine, _) => fine with { Source = source },
		(AbsoluteRelativeRouteDto relative, _) => relative with { Source = source },
		(MergedAxisRouteDto merged, First) => merged with { First = merged.First with { Source = source } },
		(MergedAxisRouteDto merged, _) => merged with { Second = merged.Second with { Source = source } },
		_ => RouteModifier.WithSource(route, source),
	};

	/// <summary>The inputs of a route of one of the kinds with several ends, each with what the details call it.</summary>
	public static ImmutableArray<(string Label, string Path, AxisSourceDto Source)> Inputs(RouteDto route) => route switch
	{
		MergedAxisRouteDto merged => [(InputLabel, First, merged.First.Source), (SecondLabel, Second, merged.Second.Source)],
		FineAxisRouteDto fine => [("Input", AxisUse.Main, fine.Source)],
		AbsoluteRelativeRouteDto relative => [("Input", AxisUse.Main, relative.Source)],
		_ => [],
	};

	/// <summary>The outputs of such a route. The second of a fine axis is the fine one, that of the other kind lowers the value.</summary>
	public static ImmutableArray<(string Label, AxisTargetDto Target)> Outputs(RouteDto route) => route switch
	{
		MergedAxisRouteDto merged => [("Output", merged.Target)],
		FineAxisRouteDto fine => [("Coarse", fine.Coarse), ("Fine", fine.Fine)],
		AbsoluteRelativeRouteDto relative => [("Increase", relative.Increase), ("Decrease", relative.Decrease)],
		_ => [],
	};

	/// <summary>The axes of virtual devices that a route drives.</summary>
	public static IEnumerable<AxisTargetDto> AxisOutputs(RouteDto route) =>
		(route is AxisRouteDto axis ? [axis.Target] : Outputs(route).Select(static output => output.Target)).Distinct();

	public static RouteDto SetOutput(RouteDto route, int index, AxisTargetDto target) => (route, index) switch
	{
		(MergedAxisRouteDto merged, _) => merged with { Target = target },
		(FineAxisRouteDto fine, 0) => fine with { Coarse = target },
		(FineAxisRouteDto fine, _) => fine with { Fine = target },
		(AbsoluteRelativeRouteDto relative, 0) => relative with { Increase = target },
		(AbsoluteRelativeRouteDto relative, _) => relative with { Decrease = target },
		_ => route,
	};

	/// <summary>Whether the details have a "Range" field for the axes of the route, where the way an axis is read can be changed.</summary>
	public static bool HasRange(RouteDto route) =>
		route is ZonesRouteDto or FineAxisRouteDto or AbsoluteRelativeRouteDto or MergedAxisRouteDto || RouteModifier.Source(route) is not null;
}

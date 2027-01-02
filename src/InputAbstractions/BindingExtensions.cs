using System.Runtime.CompilerServices;

namespace SharpSticks.InputAbstractions;

public static class BindingExtensions
{
	/// <summary>Turns the direction of the axis around. Twice is as before.</summary>
	public static AxisBinding Invert(
		this AxisBinding binding) => binding with { Invert = !binding.Invert };

	/// <summary>Says where the axis rests, which is what the binding reads while its device is not connected.</summary>
	public static AxisBinding FallbackTo(this AxisBinding binding, AxisDefault position) => binding with
	{
		Neutral = position switch { AxisDefault.Min => -1.0, AxisDefault.Max => 1.0, _ => 0.0 },
	};

	/// <summary>Says in which range the axis is read.</summary>
	/// <param name="binding">The axis.</param>
	/// <param name="mode">From -1 to 1, as every axis at first, or from 0 to 1.</param>
	public static AxisBinding WithMode(this AxisBinding binding, AxisMode mode) => binding.Mode == mode
		? binding
		: binding with
		{
			Mode = mode,
		};

	/// <summary>The same for each axis of the group.</summary>
	public static GroupedSourceAxes WithMode(this GroupedSourceAxes axes, AxisMode mode) =>
		new() { SourceAxes = [..axes.SourceAxes.Select(axis => axis.WithMode(mode))] };

	/// <summary>Ignores the movement around the center, or at the start if the axis is read from 0 to 1.</summary>
	/// <param name="binding">The axis.</param>
	/// <param name="deadzone">The ignored share of the travel, from 0. The rest is stretched, so there is no step.</param>
	public static AxisBinding WithDeadzone(this AxisBinding binding, double deadzone) => binding with { Deadzone = deadzone };

	/// <summary>The same for each axis of the group.</summary>
	public static GroupedSourceAxes WithDeadzone(this GroupedSourceAxes axes, double deadzone) =>
		new() { SourceAxes = [..axes.SourceAxes.Select(axis => axis.WithDeadzone(deadzone))] };

	/// <summary>Like <see cref="FallbackTo(AxisBinding,AxisDefault)"/>, for any position.</summary>
	/// <param name="binding">The axis.</param>
	/// <param name="position">From -1 (start of the travel) to 1 (end).</param>
	// A plain 0 would fit both. As a number it is the middle too.
	[OverloadResolutionPriority(1)]
	public static AxisBinding FallbackTo(this AxisBinding binding, double position) => position is >= -1.0 and <= 1.0
		? binding with { Neutral = position }
		: throw new ArgumentOutOfRangeException(nameof(position), position, "A neutral position is from -1 to 1.");

	/// <summary>The same for each axis of the group.</summary>
	public static GroupedSourceAxes FallbackTo(this GroupedSourceAxes axes, AxisDefault position) =>
		new() { SourceAxes = [..axes.SourceAxes.Select(axis => axis.FallbackTo(position))] };

	/// <summary>The same for each axis of the group.</summary>
	[OverloadResolutionPriority(1)]
	public static GroupedSourceAxes FallbackTo(this GroupedSourceAxes axes, double position) =>
		new() { SourceAxes = [..axes.SourceAxes.Select(axis => axis.FallbackTo(position))] };

	[OverloadResolutionPriority(2)]
	public static AxisRoute RouteToSameAxisOnOutput(
		this AxisBinding binding,
		uint outputDeviceId,
		RouteAxisOptions? options = null) =>
		binding.RouteAxis(outputDeviceId, binding.Axis, options);

	public static GroupedSourceAxes GroupWith(
		this AxisBinding binding,
		params ReadOnlySpan<AxisBinding> otherAxes) =>
		new()
		{
			SourceAxes = [binding, ..otherAxes],
		};

	/// <summary>The former name of <see cref="WithMode(GroupedSourceAxes,AxisMode)"/>, for scripts that use it.</summary>
	public static GroupedSourceAxes WithAxisMode(this GroupedSourceAxes sourceAxes, AxisMode mode) => sourceAxes.WithMode(mode);

	public static GroupedSourceAxesWithModifiers WithModifier(
		this GroupedSourceAxes sourceAxes,
		IAxisModifier modifier) => new()
	{
		SourceAxes = [..sourceAxes.SourceAxes.WithModifier(modifier)],
	};

	public static IEnumerable<AxisBindingWithModifier> WithModifier(
		this IEnumerable<AxisBinding> sourceAxes,
		IAxisModifier modifier) =>
		sourceAxes.Select(a => new AxisBindingWithModifier
		{
			SourceAxis = a,
			Modifier = modifier,
		});

	public static AxisBindingWithModifier WithModifier(
		this IAxisSource sourceAxis,
		IAxisModifier modifier) =>
		new()
		{
			SourceAxis = sourceAxis,
			Modifier = modifier,
		};

	public static ImmutableArray<AxisRoute> RouteToSameAxesOnOutput(
		this GroupedSourceAxes bindings,
		uint outputDeviceId,
		RouteAxisOptions? options = null) =>
	[
		..bindings.SourceAxes.Distinct().Select(b => b.RouteAxis(outputDeviceId, b.Axis, options))
	];


	public static ImmutableArray<AxisRoute> RouteToSameAxesOnOutput(
		this GroupedSourceAxes bindings,
		uint outputDeviceId,
		double scale = 1.0,
		double offset = 0.0,
		IAxisModifier? modifier = null) =>
	[
		..bindings.SourceAxes.Distinct().Select(b =>
			b.RouteToSameAxisOnOutput(outputDeviceId, scale: scale, offset: offset, modifier: modifier))
	];


	public static AxisRoute RouteToSameAxisOnOutput(
		this AxisBinding binding,
		uint outputDeviceId,
		double scale = 1.0,
		double offset = 0.0,
		IAxisModifier? modifier = null) =>
		binding.RouteAxis(outputDeviceId, binding.Axis, scale, offset, modifier);

	[OverloadResolutionPriority(1)]
	public static AxisRoute RouteTo(
		this IAxisSource binding,
		OutputAxisBinding outputBinding,
		double scale = 1.0,
		double offset = 0.0,
		IAxisModifier? modifier = null) =>
		new()
		{
			Source = binding,
			OutputBinding = outputBinding,
			Scale = scale,
			Offset = offset,
			Modifier = modifier,
		};

	[OverloadResolutionPriority(1)]
	public static AxisRoute RouteAxis(
		this IAxisSource binding,
		uint outputDeviceId,
		Axis outputAxis,
		double scale = 1.0,
		double offset = 0.0,
		IAxisModifier? modifier = null) =>
		RouteTo(
			binding,
			new(outputDeviceId, outputAxis),
			scale,
			offset,
			modifier);

	[OverloadResolutionPriority(2)]
	public static AxisRoute RouteTo(
		this IAxisSource binding,
		OutputAxisBinding outputBinding,
		RouteAxisOptions? options = null)
	{
		var (scale, offset) = ResolveScaleOffset(options);
		return new()
		{
			Source = binding,
			OutputBinding = outputBinding,
			Scale = scale,
			Offset = offset,
			Modifier = options?.Modifier,
		};
	}

	private static (double Scale, double Offset) ResolveScaleOffset(RouteAxisOptions? options)
	{
		if (options is not { } o)
		{
			return (RouteAxisOptions.DefaultScale, 0.0);
		}

		return o.Invert ? (-o.Scale, -o.Offset) : (o.Scale, o.Offset);
	}

	private static (double Scale, double Offset) ResolveScaleOffset(RouteAxisOptions options) =>
		options.Invert ? (-options.Scale, -options.Offset) : (options.Scale, options.Offset);

	[OverloadResolutionPriority(2)]
	public static AxisRoute RouteAxis(
		this IAxisSource binding,
		uint outputDeviceId,
		Axis outputAxis,
		RouteAxisOptions? options = null) =>
		RouteTo(
			binding,
			new(outputDeviceId, outputAxis),
			options);

	public static AxisRoute MergeWith(
		this IAxisSource first,
		IAxisSource second,
		MergeAxesOptions options)
	{
		var (firstScale, firstOffset) = ResolveScaleOffset(options.First);
		var (secondScale, secondOffset) = ResolveScaleOffset(options.Second);
		return new()
		{
			Source = first,
			OutputBinding = options.OutputBinding,
			Scale = firstScale,
			Offset = firstOffset,
			Modifier = new MergeAxesModifier(
				second,
				secondScale,
				secondOffset,
				options.Second?.Modifier,
				options.First?.Modifier,
				options.Mode)
			{
				OutputModifier = options.Modifier,
			},
		};
	}

	/// <summary>
	/// The opposite of <see cref="MergeWith"/>: the two halves of an axis move one output each, such as a seesaw for the
	/// left and the right brake. See <see cref="SplitAxisOptions"/>.
	/// </summary>
	public static SplitAxisRoute SplitIntoHalves(
		this IAxisSource binding,
		SplitAxisOptions options) =>
		new()
		{
			Binding = binding,
			Options = options,
		};

	public static AbsoluteRelativeAxisRoute RouteAbsoluteRelative(
		this IAxisSource binding,
		AbsoluteRelativeAxisOptions options)
	{
		return new()
		{
			Binding = binding,
			Options = options,
		};
	}

	/// <summary>
	/// Routes one axis onto a coarse and a fine output axis so the game keeps
	/// full HID resolution near center; see <see cref="FineAxisOptions"/>.
	/// </summary>
	public static FineAxisRoute RouteWithFineAxis(
		this IAxisSource binding,
		FineAxisOptions options) =>
		new()
		{
			Binding = binding,
			Options = options,
		};

	public static ButtonToTargetRoute RouteButton(this IButtonSource binding, uint outputDeviceId, int targetButton) =>
		binding.RouteTo(new OutputButtonBinding(outputDeviceId, targetButton));

	public static ButtonToTargetRoute RouteTo(this IButtonSource binding, OutputButtonBinding outputBinding) =>
		new() { Source = binding, Target = outputBinding };

	public static AxisZoneRoute RouteWhenInRange(
		this IAxisSource axis,
		double min,
		double max,
		ButtonTarget output,
		AxisZoneOptions? options = null)
	{
		var o = options ?? new();
		return new()
		{
			Source = axis,
			Target = output,
			Min = min,
			Max = max,
			IncludeMax = o.IncludeMax,
			Mode = o.Mode,
			PulseDuration = o.PulseDuration,
			Inverted = o.Inverted,
			Entry = o.Entry,
			Settings = o.Settings,
		};
	}

	public static MultiAxesToButtonRoute RouteWhenInRange(
		this GroupedSourceAxes axes,
		double min,
		double max,
		ButtonTarget output,
		AxisZoneOptions? options = null)
	{
		var o = options ?? new();
		return new()
		{
			Sources = axes.SourceAxes,
			Target = output,
			Min = min,
			Max = max,
			IncludeMax = o.IncludeMax,
			Mode = o.Mode,
			PulseDuration = o.PulseDuration,
			Inverted = o.Inverted,
			Entry = o.Entry,
			Settings = o.Settings,
		};
	}

	public static IEnumerable<AxisZoneRoute> RouteZones(
		this IAxisSource axis,
		IEnumerable<AxisZone> zones,
		AxisZoneOptions? options = null)
	{
		var o = options ?? new();
		foreach (var zone in zones)
		{
			yield return new()
			{
				Source = axis,
				Target = zone.Output,
				Min = zone.Min,
				Max = zone.Max,
				IncludeMax = o.IncludeMax,
				Mode = o.Mode,
				PulseDuration = o.PulseDuration,
				Inverted = o.Inverted,
				Entry = o.Entry,
				Settings = o.Settings,
			};
		}
	}

	public static AxisSplitIntoButtons SplitIntoButtons(
		this AxisBinding axis,
		ImmutableArray<ButtonTarget> outputs,
		AxisZoneOptions? options = null) => new()
	{
		Axis = axis,
		Outputs = outputs,
		Options = options,
	};

	public static AxesWithZones RouteZones(
		this GroupedSourceAxes axes,
		IEnumerable<AxisZone> zones,
		AxisZoneOptions? options = null) => new()
	{
		GroupedSourceAxes = axes,
		Zones = [..zones],
		Options = options,
	};

	public readonly record struct ComplexRouteOptions()
	{
		/// <inheritdoc cref="ButtonMacroRoute.Name"/>
		public string? Name { get; init; }

		public ImmutableArray<IMacroAction> OnPress { get; init; } = [];
		public ImmutableArray<IMacroAction> OnRelease { get; init; } = [];
		public MacroReentry? Reentry { get; init; }

		/// <inheritdoc cref="ButtonMacroRoute.Repeat"/>
		public MacroRepeat? Repeat { get; init; }

		/// <inheritdoc cref="ButtonMacroRoute.OthersWait"/>
		public bool OthersWait { get; init; }
	}

	public static ButtonMacroRoute ComplexRoute(this IButtonSource binding, ComplexRouteOptions options) =>
		new()
		{
			Name = options.Name,
			Binding = binding,
			Reentry = options.Reentry ?? ButtonMacroRoute.DefaultReentry,
			Repeat = options.Repeat ?? MacroRepeat.Once,
			OthersWait = options.OthersWait,
			OnPress = options.OnPress,
			OnRelease = options.OnRelease,
		};

	public static ButtonMacroRoute PressFor(this IButtonSource binding, OutputButtonBinding outputButton, TimeSpan duration) =>
		new()
		{
			Binding = binding,
			Reentry = ButtonMacroRoute.DefaultReentry,
			OnPress = [outputButton.Press(), Macros.WaitFor(duration), outputButton.Release()],
		};

	/// <summary>Press for <see cref="MacroTimes.HeldMs"/>.</summary>
	public static ButtonMacroRoute PressShortly(this IButtonSource binding, OutputButtonBinding outputButton) =>
		new() { Binding = binding, OnPress = outputButton.PressShortly() };

	public static ButtonsRoutedToOutput<TDevice> RouteButtonsToOutput<TDevice>(
		this TDevice device,
		uint outputDeviceId,
		Func<TDevice, ButtonBinding, bool>? predicate = null)
		where TDevice : JoystickDevice => new()
	{
		Device = device,
		OutputDeviceId = outputDeviceId,
		Predicate = predicate,
	};

	public static AxesRoutedToOutput<TDevice> RouteAxesToOutput<TDevice>(
		this TDevice device, uint outputDeviceId,
		Func<TDevice, AxisBinding, bool>? predicate = null,
		Func<TDevice, AxisBinding, RouteAxisOptions?>? optionsCallback = null)
		where TDevice : JoystickDevice => new()
	{
		Device = device,
		OutputDeviceId = outputDeviceId,
		Predicate = predicate,
		OptionsCallback = optionsCallback,
	};
}

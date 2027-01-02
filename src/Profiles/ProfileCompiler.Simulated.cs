namespace SharpSticks.Profiles;

/// <summary>
/// One route of a profile as the runtime would get it, to run in an <see cref="AxisSimulator"/>: the same
/// bindings, scale, offset and modifiers that <c>ProfileCompiler.Compile</c> makes.
/// </summary>
public sealed record SimulatedRoute
{
	/// <summary>One for a plain route; coarse then fine for a fine axis; increase then decrease for an absolute axis from a relative one; lower then upper for a split axis, also if one of them has no output yet.</summary>
	public required ImmutableArray<AxisRoute> Parts { get; init; }

	/// <summary>The device id that the parts use for each of the profile's devices, to move the inputs of modifiers.</summary>
	public required IReadOnlyDictionary<string, int> DeviceIds { get; init; }

	public AxisSimulator Open() => new(Parts.AsSpan());

	/// <summary>The binding of a button of the profile, as the parts name it. Null for one that isn't a device's, a key or a mouse button.</summary>
	public IButtonSource? Button(ButtonSourceDto source) => source switch
	{
		DeviceButtonSourceDto button when DeviceIds.TryGetValue(button.Device, out var id) => new ButtonBinding(id, button.Button),
		HatSourceDto hat when DeviceIds.TryGetValue(hat.Device, out var id) => new HatBinding(id, hat.Hat, hat.Direction),
		KeySourceDto key => new KeyBinding(key.Key),
		MouseButtonSourceDto mouse => new MouseButtonBinding(mouse.Button),
		_ => null,
	};
}

/// <summary>
/// Stands in for the levers of a blended curve in a simulation: one input whose position is the lever's share of
/// its way, from 0 at rest to 1 fully pulled. Move it with <see cref="AxisSimulator.SetAxis(IAxisSource,double)"/>.
/// </summary>
public sealed record SimulatedLever : IAxisSource, IAxisModifier
{
	public static SimulatedLever Instance { get; } = new();

	private SimulatedLever()
	{
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Reader(context.RegisterAxisSource(this));

	private sealed class Reader(AxisSourceSlot slot) : IRuntimeAxisModifier
	{
		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => frame.GetAxisValue(slot);
	}
}

/// <summary>
/// Stands in for every part of a modifier that can't be made here, such as a custom modifier of a package that isn't
/// loaded. Move it with <see cref="AxisSimulator.SetAxis(IAxisSource,double)"/>: if the output is the same whatever
/// this gives, the part doesn't matter with the inputs as they are.
/// </summary>
public sealed record SimulatedUnknown : IAxisSource, IAxisModifier
{
	public static SimulatedUnknown Instance { get; } = new();

	private SimulatedUnknown()
	{
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Reader(context.RegisterAxisSource(this));

	private sealed class Reader(AxisSourceSlot slot) : IRuntimeAxisModifier
	{
		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => frame.GetAxisValue(slot);
	}
}

/// <summary>
/// A computed axis whose class isn't loaded here, by what the profile says of it. Move it with
/// <see cref="AxisSimulator.SetAxis(IAxisSource,double)"/> to what the profile reads from it.
/// </summary>
public sealed record SimulatedAxis(ComputedAxisSourceDto Source) : IAxisSource
{
	public void FillDevices(ICollection<int> deviceIds)
	{
	}
}

/// <summary>A button of the profile by what the profile says of it, so that also one that only the app can read can be held in a simulation.</summary>
public sealed record SimulatedButton(ButtonSourceDto Source) : IButtonSource
{
	public void FillDevices(ICollection<int> deviceIds)
	{
	}
}

public static partial class ProfileCompiler
{
	/// <summary>
	/// Makes the axis routes of one route without validating or compiling the rest of the profile, so that an
	/// editor can draw a route while another one has errors. Numbers of a curve that the library refuses are
	/// moved into its range: the graph has to stay while a number is being typed.
	/// </summary>
	/// <param name="profile">The profile and its devices. None of them has to be assigned or connected.</param>
	/// <param name="route">A route with an axis as its input that drives an axis, the mouse or the wheel.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <returns>Null if the route is of another kind, or if a part of it can't be made here, such as a custom modifier of a package that isn't loaded.</returns>
	public static SimulatedRoute? Simulate(LoadedProfile profile, RouteDto route, CustomKinds? customTypes = null) =>
		Simulate(profile, route, customTypes, hasOneLever: false, hasStandIns: false);

	private static SimulatedRoute? Simulate(LoadedProfile profile, RouteDto route, CustomKinds? customTypes, bool hasOneLever, bool hasStandIns)
	{
		var deviceIds = new Dictionary<string, int>(ProfileIds.Comparer);
		foreach (var alias in profile.Devices.Keys)
		{
			deviceIds[alias] = deviceIds.Count + 1;
		}

		try
		{
			var compiler = new Compiler(profile, deviceIds, (customTypes ?? CustomKinds.Empty).Runnable) { IsLenient = true, HasOneLever = hasOneLever, HasStandIns = hasStandIns };
			ImmutableArray<AxisRoute> parts = [..compiler.ToSimulated(route)];
			return parts.IsEmpty ? null : new() { Parts = parts, DeviceIds = deviceIds };
		}
		// A profile that is being edited can be wrong in any way. The list of problems says how.
		catch (Exception exception) when (IsOfTheProfile(exception))
		{
			return null;
		}
	}

	private static bool IsOfTheProfile(Exception exception) =>
		exception is ProfileException or InvalidOperationException or ArgumentException
			or KeyNotFoundException or NotSupportedException or NullReferenceException
			or InvalidCastException or FormatException;

	/// <summary>As <see cref="Simulate(LoadedProfile,RouteDto,CustomKinds)"/>, for a modifier alone behind an input that is passed on as it is.</summary>
	/// <param name="profile">The profile and its devices.</param>
	/// <param name="modifier">Null is a straight line.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <param name="hasOneLever">
	/// Every blended curve is moved by <see cref="SimulatedLever"/> instead of its own levers: one number from 0 to 1,
	/// whatever the profile puts between a device and the blend.
	/// </param>
	/// <param name="hasStandIns">
	/// A part that can't be made is <see cref="SimulatedUnknown"/> instead of the end of the whole simulation, and every
	/// button is a <see cref="SimulatedButton"/>.
	/// </param>
	public static SimulatedRoute? Simulate(LoadedProfile profile, ModifierDto? modifier, CustomKinds? customTypes = null, bool hasOneLever = false, bool hasStandIns = false) =>
		Simulate(profile, new SimulatedModifierRouteDto { Id = "r-simulated", Layer = LayerDto.MainId, Modifier = modifier }, customTypes, hasOneLever, hasStandIns);

	/// <summary>Only exists between the two overloads above.</summary>
	private sealed record SimulatedModifierRouteDto : RouteDto
	{
		public ModifierDto? Modifier { get; init; }
	}

	/// <summary>An input that no device has. A simulator passes its position on unchanged, also beyond -1 and 1.</summary>
	private sealed record PlainInput : IAxisSource
	{
		public static PlainInput Instance { get; } = new();

		public void FillDevices(ICollection<int> deviceIds)
		{
		}
	}

	private sealed partial class Compiler
	{
		/// <summary>For drawing: wrong numbers are moved into their range, and outputs don't have to exist.</summary>
		public bool IsLenient { get; init; }

		/// <summary>See <see cref="SimulatedLever"/>.</summary>
		public bool HasOneLever { get; init; }

		/// <summary>See <see cref="SimulatedUnknown"/>.</summary>
		public bool HasStandIns { get; init; }

		// The innermost part that fails is the one that is replaced: what is around it stays as it is.
		private IAxisModifier? ModifierOrStandIn(ModifierDto? modifier, string? tuneId)
		{
			try
			{
				return MakeModifier(modifier, tuneId);
			}
			catch (Exception exception) when (IsOfTheProfile(exception))
			{
				return SimulatedUnknown.Instance;
			}
		}

		private static readonly OutputAxisBinding _NoOutput = new(1, Axis.X);

		public IEnumerable<AxisRoute> ToSimulated(RouteDto route) => route switch
		{
			SimulatedModifierRouteDto plain =>
				[new() { Source = PlainInput.Instance, OutputBinding = _NoOutput, Modifier = Modifier(plain.Modifier) }],
			// Their speed is what comes out of the modifier.
			AxisToMouseRouteDto mouse =>
				[new() { Source = Source(mouse.Source, hasRouteSettings: false), OutputBinding = _NoOutput, Modifier = Modifier(mouse.Modifier) }],
			AxisToScrollRouteDto scroll =>
				[new() { Source = Source(scroll.Source, hasRouteSettings: false), OutputBinding = _NoOutput, Modifier = Modifier(scroll.Modifier) }],
			AxisRouteDto or MergedAxisRouteDto or FineAxisRouteDto or AbsoluteRelativeRouteDto =>
				ToUnlayeredRoutes(route).SelectMany(static made => made is ICombinedRoute combined ? combined.GetRoutes() : [made]).OfType<AxisRoute>(),
			SplitAxisRouteDto split => ToSplit(Lenient(split)).GetRoutes().OfType<AxisRoute>(),
			_ => [],
		};

		/// <summary>Both halves are drawn, also one without an output, and there is always a bit of travel left for each.</summary>
		private SplitAxisRouteDto Lenient(SplitAxisRouteDto split)
		{
			var lowest = AxisArithmetic.Lowest(Source(split.Source, split.HasPositions));
			var at = Math.Clamp(Number(split.SplitAt, SplitMath.Middle(lowest)), lowest + Smallest, 1.0 - Smallest);
			return split with
			{
				Lower = split.Lower with { Target = new() { Output = string.Empty, Axis = Axis.X } },
				Upper = split.Upper with { Target = new() { Output = string.Empty, Axis = Axis.Y } },
				// The range is known by now. Without a position it could be another one.
				SplitAt = split.HasPositions ? at : null,
				Gap = Math.Clamp(Number(split.Gap, 0.0), 0.0, Math.Min(at - lowest, 1.0 - at) - Smallest / 2.0),
			};
		}

		// The smallest exponent and saturation that are drawn. The library refuses zero and below.
		private const double Smallest = 0.001;

		private static AxisCurve ToLenientCurve(CurveDto curve) => new()
		{
			Max = Number(curve.Max, 1.0),
			Exponent = Math.Max(Number(curve.Exponent, 1.0), Smallest),
			LinearShare = Math.Clamp(Number(curve.LinearShare, 0.0), 0.0, 1.0),
			Saturation = Math.Clamp(Number(curve.Saturation, 1.0), Smallest, 1.0),
		};

		private static double Number(double? value, double usual) => value is { } number && double.IsFinite(number) ? number : usual;
	}
}

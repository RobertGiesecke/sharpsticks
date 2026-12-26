#!/usr/bin/env dotnet

#:package SharpSticks.Editor@0.1.0-preview.3
#:package SharpSticks.Overlay.Integration@0.1.0-preview.3

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.InputSynthesis.Mouse;
using static System.TimeSpan;

[assembly: GenerateDeviceInfos(GenerateDeviceInfosLevels.All)]

#if WINDOWS
[assembly: RenameDevice(DeviceNames.RightVpcStickWarBRD, "RightStick")]
[assembly: RenameDevice(DeviceNames.LeftVpcStickWarBRD, "LeftStick")]
[assembly: RenameDevice(DeviceNames.VJoyDevice1, "VJoy1")]
[assembly: RenameDevice(DeviceNames.VpcRudderPedals, "Pedals")]
#elif LINUX
[assembly: OutputDevice(1,
    CodeName = "VJoy1",
    Axes =
    [
        Axis.X,
        Axis.Y,
        Axis.Z,
        Axis.Rx,
        Axis.Ry,
        Axis.Rz,
        Axis.Slider1,
        Axis.Slider2,
    ],
    ButtonCapacity = OutputButtonCapacity.Maximum)]
[assembly: RenameDevice(DeviceNames.VirpilControls20220407RVpcStickWarBRD, "RightStick")]
[assembly: RenameDevice(DeviceNames.VirpilControls20220407LVpcStickWarBRD, "LeftStick")]
[assembly: RenameDevice(DeviceNames.VirpilControls20220407VpcRudderPedals, "Pedals")]
#endif

var zoomSettings = ZoomSettings.Load();
Console.WriteLine($"Zoom calibration: {zoomSettings.Name} ({zoomSettings.LoadedFrom})");

// Stick travel treated as centre for roll/pitch/yaw (fraction of full deflection).
const double StickCenterDeadzone = 0.05;

// Lever travel (in the lever's -1..1 units, so 0.1 = 5 % of the pull) after
// HoldForZoom engages during which the zoom target stays at the game's own
// minimum zoom. Read from the JSON (zoomTargetDeadBand, default 0.1) so the
// calibration tool can write it; it clears it to 0 once the meter scale puts
// SourceInputMinimum exactly at the game's engage zoom.
var zoomTargetDeadBand = zoomSettings.ZoomTargetDeadBand;
// Time constant for smoothing the zoom target so a smooth lever pull zooms
// smoothly instead of in pulse steps; also the lag it adds. Read from the JSON
// (minimumTargetSmoothingMilliseconds, default 150).
var zoomTargetSmoothingMilliseconds = zoomSettings.MinimumTargetSmoothingMilliseconds;

// Fine axes are parked for now (see the commented routes below) while the
// stateful blend's offset decay is evaluated on its own.
// In-game output scale of the PitchFine/YawFine bindings (5 %). Once eligible,
// any pitch/yaw value within this travels on the fine axis at value / 0.05,
// so a 0.2 % nudge at high zoom becomes 4 % of a fine axis instead of ~30 steps.
// const double FineAxisInGameScale = 0.05;
// Zoom-lever pull (0 = rest, 1 = fully pulled) from which the fine axes are
// eligible; released again below 81 %.
// const double FineAxisLeverThreshold = 0.9;
// While a fine axis is active, outputs below this fraction of it (2 % of the
// fine axis = 0.1 % of pitch/yaw) are exact center, so jitter cannot keep the
// ship rotating at high zoom.
// const double FineAxisDeadzone = 0.02;

// Lever travel that still counts as fully released. The right toe brake rests
// at about 0.2 %, which would otherwise keep the blend engaged forever and stop
// the latched position from clearing on zoom-out.
const double ZoomLeverDeadzone = 0.02;

var groupedZoomAxes = (Pedals.Axes.RightToeBrake with { Deadzone = ZoomLeverDeadzone })
	.GroupWith(LeftStick.Axes.BrakeLever with { Deadzone = ZoomLeverDeadzone })
	.WithAxisMode(AxisMode.Unsigned);

var modifierBlendCurve = new BlendedAxisCurve
{
	NormalCurve = new AxisCurve { Max = 1.0d, Exponent = 1.8d },
	PrecisionCurve = new AxisCurve { Max = 0.01d, Exponent = 1.5d},
	// Whichever is engaged the furthest wins — ModifierAxes takes the max.
	// Unsigned: both rest at the hardware minimum → factor 0 at rest.
	ModifierAxes =
	[
		.. groupedZoomAxes.SourceAxes,
	],
	// The mix is linear in the lever: 50 % pull = 50 % of each curve.
	// Zooming in latches the current pitch/yaw output; from then on only stick
	// changes apply, scaled by the blend. Zooming out fades the latched offset
	// away in step with the lever, so nothing remains at no zoom.
	Stateful = true,
	// Between 90 % and 99 % lever the held offset fades out; beyond that the
	// precision curve applies directly with no memory of where the stick has
	// been.
	OffsetFadeStart = 0.9,
	OffsetFadeEnd = 0.99,
	// The mix reaches pure precision at the fade end and stays there: above it,
	// lever tremor no longer moves the blend. Without this, 1 % of the normal
	// curve survives at 99 % lever and a 0.5 % lever wobble moves the output
	// ~8x more than the same wobble on the stick does through the precision curve.
	BlendFactorCurve = new AxisCurve { Saturation = 0.99 },
	// Low-pass on the lever so hand jitter ramps through the fade instead of
	// stepping it.
	LeverSmoothingTimeConstant = FromMilliseconds(50),
};

BuildAndRunAsConsole(new()
{
	Name = "ItB minimal + scaled rotations",
	RunEventFactory = f =>
	[
		f.ServeOverlay(new()
		{
			WebRoot = @"c:\tools\joystick-overlay",
			WebRootPath = "joyviz.html",
			Port = 8787,
		}),
	],
	Routes =
	[
		RightStick.Axes.ThumbStickHorizontal.RouteToMouse(MouseDirection.X, sensitivity: 2000),
		RightStick.Axes.ThumbStickVertical.RouteToMouse(MouseDirection.Y, sensitivity: 2000),
		RightStick.Buttons.ThumbStick.RouteTo(MouseOutput.Buttons.Left),

		// switch to gimbals while holding cm hat east
		RightStick.Buttons.CounterMeasureHatEast.ComplexRoute(new()
		{
			OnPress =
			[
				// lift fire
				VJoy1.Buttons.Fire.Release(),
				// switch to weapon group 2
				VJoy1.Buttons.SwitchToWeaponGroup2.Press(),
				WaitFor(FromMilliseconds(15)),
				VJoy1.Buttons.SwitchToWeaponGroup2.Release(),
			],
			OnRelease =
			[
				// lift fire
				VJoy1.Buttons.Fire.Release(),
				// switch to weapon group 1
				VJoy1.Buttons.SwitchToWeaponGroup1.Press(),
				WaitFor(FromMilliseconds(15)),
				VJoy1.Buttons.SwitchToWeaponGroup1.Release(),
			],
		}),
		RightStick.Buttons.Trigger.RouteTo(VJoy1.Buttons.Fire),
		LeftStick.Buttons.Outer2WayUp.RouteTo(VJoy1.Buttons.CenterHeadTracking),
		// HoldForZoom engages at SourceInputMinimum (6.46 % of lever travel, the
		// zoom the game applies on engaging); the rest of the travel maps
		// continuously onto the meter's 6.46..95.78 % range.
		.. LeftStick.Axes.BrakeLever.RouteWhenInRange(zoomSettings.SourceInputMinimum, zoomSettings.SourceInputMaximum, VJoy1.Buttons.HoldForZoom,
				options: new()
				{
					IncludeMax = true,
					Mode = AxisZoneTriggerMode.Hold,
				}) switch
			{
				var x => ImmutableArray.Create(x, x with
				{
					Target = VJoy1.Buttons.HoldWhenNotZoomed,
					Inverted = true,
				}),
			},
		// Centre deadzone (rescaled, no step) so a resting, sprung stick reads an
		// exact zero instead of a 2-3 % offset. The twist has no spring and is
		// simply held; the latch makes wherever it sits at zoom-in the reference.
		(RightStick.Axes.X with { Deadzone = StickCenterDeadzone }).RouteTo(VJoy1.Axes.Roll, modifier: modifierBlendCurve),
		(RightStick.Axes.Y with { Deadzone = StickCenterDeadzone }).RouteTo(VJoy1.Axes.Pitch, modifier: modifierBlendCurve),
		(RightStick.Axes.Twist with { Deadzone = StickCenterDeadzone }).RouteTo(VJoy1.Axes.Yaw, modifier: modifierBlendCurve),
		// Parked: pitch/yaw split onto fine axes. Near center the game receives
		// pitch/yaw on a second "fine" axis scaled up by 1/FineAxisInGameScale, so
		// the full 15-bit HID range covers the precision curve instead of ~±164
		// counts. Bind PitchFine/YawFine in the game to the same actions as
		// Pitch/Yaw with their output scale (saturation) set to exactly
		// FineAxisInGameScale, linear, no deadzone. Only one axis of a pair is
		// ever off-center, so summing or max-wins binding logic both see a
		// continuous value. The fine axes are only eligible while a zoom lever is
		// pulled past FineAxisLeverThreshold. Replace the two plain Pitch/Yaw
		// routes above with these to re-enable.
		// RightStick.Axes.Y.RouteWithFineAxis(new()
		// {
		// 	CoarseAxis = VJoy1.Axes.Pitch,
		// 	FineAxis = VJoy1.Axes.PitchFine,
		// 	FineAxisScale = FineAxisInGameScale,
		// 	FineDeadzone = FineAxisDeadzone,
		// 	SwitchAxes = [.. groupedZoomAxes.SourceAxes],
		// 	SwitchThreshold = FineAxisLeverThreshold,
		// 	Modifier = modifierBlendCurve,
		// }),
		// RightStick.Axes.Twist.RouteWithFineAxis(new()
		// {
		// 	CoarseAxis = VJoy1.Axes.Yaw,
		// 	FineAxis = VJoy1.Axes.YawFine,
		// 	FineAxisScale = FineAxisInGameScale,
		// 	FineDeadzone = FineAxisDeadzone,
		// 	SwitchAxes = [.. groupedZoomAxes.SourceAxes],
		// 	SwitchThreshold = FineAxisLeverThreshold,
		// 	Modifier = modifierBlendCurve,
		// }),

		LeftStick.Axes.BrakeLever.RouteTo(VJoy1.Axes.BrakeLever /*, scale: 2, offset: -1*/),
		//TODO: the right toe brake lost its output axis (Rx is now YawFine); all
		// eight vJoy axes are taken. Re-add once an axis is free again.
		// Pedals.Axes.RightToeBrake.RouteTo(VJoy1.Axes.RightToeBrake, scale: 2, offset: -1),
		// Simulate one absolute lever with the game's separate relative ZoomIn and ZoomOut axes.
		LeftStick.Axes.BrakeLever.RouteAbsoluteRelative(new()
		{
			IncreaseAxis = VJoy1.Axes.ZoomIn,
			DecreaseAxis = VJoy1.Axes.ZoomOut,
			Minimum = zoomSettings.Minimum,
			Maximum = zoomSettings.Maximum,
			InitialValue = zoomSettings.InitialValue,
			IncreaseRestPosition = zoomSettings.IncreaseRestPosition,
			DecreaseRestPosition = zoomSettings.DecreaseRestPosition,
			// The lever is a signed axis resting at -1. The default source
			// range is [0, 1], which throws away the first half of the pull.
			// HoldForZoom engages at SourceInputMinimum and the game jumps to its
			// own minimum zoom; the target only starts rising zoomTargetDeadBand
			// further, so engaging never zooms beyond that minimum by itself.
			SourceInputMinimum = zoomSettings.SourceInputMinimum + zoomTargetDeadBand,
			SourceInputMaximum = zoomSettings.SourceInputMaximum,
			Gain = zoomSettings.Gain,
			// Feed the requested target velocity forward immediately; Gain then
			// corrects residual position error instead of trailing smooth pulls.
			TargetVelocityFeedForward = zoomSettings.TargetVelocityFeedForward,
			TargetVelocitySmoothingTimeConstant = FromMilliseconds(zoomSettings.TargetVelocitySmoothingMilliseconds),
			TargetVelocityDeadband = zoomSettings.TargetVelocityDeadband,
			// The optimizer minimised tracking error and drove this to zero, which
			// makes every lever increment a discrete pulse and the zoom step. A
			// smooth pull should zoom smoothly, so the target is filtered here.
			TargetPositionSmoothingTimeConstant = FromMilliseconds(
				Math.Max(zoomSettings.TargetPositionSmoothingMilliseconds, zoomTargetSmoothingMilliseconds)),
			SuppressOpposingPulseUntilSourceReverses = zoomSettings.SuppressOpposingPulseUntilSourceReverses,
			// The game drops back to minimum zoom whenever HoldForZoom is released
			// (lever below the button threshold); the model must forget its position
			// too. The resume delay stays 0 because the calibration tool's
			// simulation, which the controller was optimized against, uses 0.
			//TODO: the dead band that hid the game's ~37 ms re-entry dead time is
			// 0 now; try resumeDelayAfterMinimumMilliseconds from the JSON here and
			// in the tool's option builder, then re-tune.
			ResetWhileInputAtMinimum = zoomSettings.ResetWhileInputAtMinimum,
			ResumeDelayAfterMinimum = TimeSpan.Zero,
			DirectionReversalBoostTime = FromMilliseconds(zoomSettings.DirectionReversalBoostMilliseconds),
			// Fitted from direct fixed-pulse tests, independently of the tracking
			// controller. The game ignores pulses below 0.012 (see minOutput).
			IncreaseResponseDeadzone = zoomSettings.IncreaseResponseDeadzone,
			DecreaseResponseDeadzone = zoomSettings.DecreaseResponseDeadzone,
			IncreaseResponseExponent = zoomSettings.IncreaseResponseExponent,
			DecreaseResponseExponent = zoomSettings.DecreaseResponseExponent,
			// Do not model response inertia here. Predicting coast after the lever
			// stops causes an opposite correction and a visible backward bounce.
			IncreaseResponseTimeConstant = FromMilliseconds(zoomSettings.IncreaseResponseTimeConstantMilliseconds),
			DecreaseResponseTimeConstant = FromMilliseconds(zoomSettings.DecreaseResponseTimeConstantMilliseconds),
			// Clear the larger directional pickup deadzone when a correction is
			// required. One normalized visible meter step was about 0.00245.
			MinOutput = zoomSettings.MinOutput,
			MaxOutput = zoomSettings.MaxOutput,
			ErrorTolerance = zoomSettings.ErrorTolerance,
			// Pin the lever at a rail → drive a full pulse that way for this
			// long, so the game is slammed to the stop and mirrors the lever.
			// Set ≥ the *TimeToFull below (the game's full-travel time).
			IncreaseEdgeHoldTime = FromMilliseconds(zoomSettings.IncreaseEdgeHoldMilliseconds),
			DecreaseEdgeHoldTime = FromMilliseconds(zoomSettings.DecreaseEdgeHoldMilliseconds),
			OutputRiseTime = FromMilliseconds(zoomSettings.OutputRiseMilliseconds),
			OutputFallTime = FromMilliseconds(zoomSettings.OutputFallMilliseconds),
			// Step-and-hold calibration: these deliberately advance the internal
			// model faster than the earlier full-pulse fit, which otherwise kept the
			// minimum pulse active and drove through every requested position.
			IncreaseTimeToFull = FromMilliseconds(zoomSettings.IncreaseTimeToFullMilliseconds),
			DecreaseTimeToFull = FromMilliseconds(zoomSettings.DecreaseTimeToFullMilliseconds),
		}),
	],
});


//pedals
[RenameAxis(DeviceNames.Pedals, Axis.Z, "Seesaw")]
[RenameAxis(DeviceNames.Pedals, Axis.Slider1, SharedNames.LeftToeBrake)]
[RenameAxis(DeviceNames.Pedals, Axis.Slider2, SharedNames.RightToeBrake)]
// right stick
[RenameAxis(DeviceNames.RightStick, Axis.Z, "Twist")]
[RenameButton(DeviceNames.RightStick, 1, "Trigger")]
[RenameButton(DeviceNames.RightStick, 18, "CounterMeasureHatEast")]
[RenameButton(DeviceNames.RightStick, 6, SharedNames.ThumbStick)]
[RenameAxis(DeviceNames.RightStick, Axis.Rx, SharedNames.ThumbStickHorizontal)]
[RenameAxis(DeviceNames.RightStick, Axis.Ry, SharedNames.ThumbStickVertical)]
// left stick
[RenameAxis(DeviceNames.LeftStick, Axis.Slider1, SharedNames.BrakeLever)]
[RenameButton(DeviceNames.LeftStick, 1, "Trigger")]
[RenameButton(DeviceNames.LeftStick, 2, "SecondStageTrigger")]
[RenameButton(DeviceNames.LeftStick, 11, "Outer2WayUp")]
[RenameButton(DeviceNames.LeftStick, 20, SharedNames.BrakeLever)]
// vjoy device
[RenameButton(DeviceNames.VJoyDevice1, 1, "Fire")]
[RenameButton(DeviceNames.VJoyDevice1, 79, "CenterHeadTracking")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.X, "Roll")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Y, "Pitch")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Z, "Yaw")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Rz, SharedNames.BrakeLever)]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Rx, "YawFine")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Ry, "PitchFine")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Slider1, "ZoomIn")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Slider2, "ZoomOut")]
[RenameButton(DeviceNames.VJoyDevice1, 71, "SwitchToWeaponGroup1")]
[RenameButton(DeviceNames.VJoyDevice1, 72, "SwitchToWeaponGroup2")]
[RenameButton(DeviceNames.VJoyDevice1, 20, "HoldForZoom")]
[RenameButton(DeviceNames.VJoyDevice1, 21, "HoldWhenNotZoomed")]
partial class Devices;

static class SharedNames
{
	public const string BrakeLever = "BrakeLever";
	public const string ThumbStick = "ThumbStick";
	public const string ThumbStickHorizontal = $"{ThumbStick}Horizontal";
	public const string ThumbStickVertical = $"{ThumbStick}Vertical";
	public const string RightToeBrake = "RightToeBrake";
	public const string LeftToeBrake = "LeftToeBrake";
}

sealed record ZoomSettings
{
	public string Name { get; init; } = "unnamed";
	public double SourceInputMinimum { get; init; }
	public double SourceInputMaximum { get; init; }
	public double Minimum { get; init; }
	public double Maximum { get; init; }
	public double InitialValue { get; init; }
	public double IncreaseRestPosition { get; init; }
	public double DecreaseRestPosition { get; init; }
	public double Gain { get; init; }
	public double TargetVelocityFeedForward { get; init; }
	public double TargetVelocitySmoothingMilliseconds { get; init; }
	public double TargetVelocityDeadband { get; init; }
	public double TargetPositionSmoothingMilliseconds { get; init; }
	public bool SuppressOpposingPulseUntilSourceReverses { get; init; }
	public bool ResetWhileInputAtMinimum { get; init; }
	public double ResumeDelayAfterMinimumMilliseconds { get; init; }
	public double DirectionReversalBoostMilliseconds { get; init; }
	public double IncreaseResponseDeadzone { get; init; }
	public double DecreaseResponseDeadzone { get; init; }
	public double IncreaseResponseExponent { get; init; }
	public double DecreaseResponseExponent { get; init; }
	public double IncreaseResponseTimeConstantMilliseconds { get; init; }
	public double DecreaseResponseTimeConstantMilliseconds { get; init; }
	public double MinOutput { get; init; }
	public double MaxOutput { get; init; }
	public double ErrorTolerance { get; init; }
	public double IncreaseEdgeHoldMilliseconds { get; init; }
	public double DecreaseEdgeHoldMilliseconds { get; init; }
	public double OutputRiseMilliseconds { get; init; }
	public double OutputFallMilliseconds { get; init; }
	public double IncreaseTimeToFullMilliseconds { get; init; }
	public double DecreaseTimeToFullMilliseconds { get; init; }
	public double ZoomTargetDeadBand { get; init; } = 0.1;
	public double MinimumTargetSmoothingMilliseconds { get; init; } = 150;
	public string LoadedFrom { get; private init; } = string.Empty;

	public static ZoomSettings Load()
	{
		var configured = Environment.GetEnvironmentVariable("SHARPSTICKS_ZOOM_CONFIG");
		var candidates = string.IsNullOrWhiteSpace(configured)
			? DefaultCandidates().Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
			: [Path.GetFullPath(configured)];
		var path = candidates.FirstOrDefault(File.Exists)
			?? throw new FileNotFoundException(
				$"Zoom calibration JSON was not found. Looked in: {string.Join(", ", candidates)}");
		var settings = JsonSerializer.Deserialize(File.ReadAllText(path), ZoomSettingsJsonContext.Default.ZoomSettings)
			?? throw new InvalidDataException($"Zoom calibration JSON '{path}' is empty.");
		settings.Validate(path);
		return settings with { LoadedFrom = Path.GetFullPath(path) };
	}

	// The JSON is read at start-up, never embedded. `dotnet run` from the repo
	// root finds examples/InTheBlack-zoom.json via the working directory; a
	// published exe (e.g. artifacts/InTheBlack-zoom-hack/) finds the same file by
	// walking up from its own folder. A copy next to the exe wins over both.
	private static IEnumerable<string> DefaultCandidates()
	{
		var roots = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };
		foreach (var root in roots)
		{
			var directory = new DirectoryInfo(root);
			for (var depth = 0; directory is not null && depth < 6; depth++, directory = directory.Parent)
			{
				yield return Path.Combine(directory.FullName, "InTheBlack-zoom.json");
				yield return Path.Combine(directory.FullName, "examples", "InTheBlack-zoom.json");
			}
		}
	}

	private void Validate(string path)
	{
		if (SourceInputMaximum <= SourceInputMinimum)
		{
			throw new InvalidDataException($"{path}: SourceInputMaximum must be greater than SourceInputMinimum.");
		}

		if (Maximum <= Minimum || InitialValue < Minimum || InitialValue > Maximum)
		{
			throw new InvalidDataException($"{path}: Minimum, Maximum, and InitialValue do not describe a valid initial range.");
		}

		if (IncreaseRestPosition is < 0 or > 1 || DecreaseRestPosition is < 0 or > 1 || MaxOutput is < 0 or > 1)
		{
			throw new InvalidDataException($"{path}: rest positions and MaxOutput must be within [0, 1].");
		}

		if (IncreaseTimeToFullMilliseconds <= 0 || DecreaseTimeToFullMilliseconds <= 0)
		{
			throw new InvalidDataException($"{path}: directional time-to-full values must be positive.");
		}

		ThrowIfInfiniteOrNegative(path, Gain);
		ThrowIfInfiniteOrNegative(path, IncreaseRestPosition);
		ThrowIfInfiniteOrNegative(path, DecreaseRestPosition);
		ThrowIfInfiniteOrNegative(path, TargetVelocityFeedForward);
		ThrowIfInfiniteOrNegative(path, TargetVelocitySmoothingMilliseconds);
		ThrowIfInfiniteOrNegative(path, TargetVelocityDeadband);
		ThrowIfInfiniteOrNegative(path, TargetPositionSmoothingMilliseconds);
		ThrowIfInfiniteOrNegative(path, DirectionReversalBoostMilliseconds);
		ThrowIfInfiniteOrNegative(path, ResumeDelayAfterMinimumMilliseconds);
		ThrowIfInfiniteOrNegative(path, IncreaseResponseDeadzone);
		ThrowIfInfiniteOrNegative(path, DecreaseResponseDeadzone);
		ThrowIfInfiniteOrNegative(path, IncreaseResponseExponent);
		ThrowIfInfiniteOrNegative(path, DecreaseResponseExponent);
		ThrowIfInfiniteOrNegative(path, IncreaseResponseTimeConstantMilliseconds);
		ThrowIfInfiniteOrNegative(path, DecreaseResponseTimeConstantMilliseconds);
		ThrowIfInfiniteOrNegative(path, MinOutput);
		ThrowIfInfiniteOrNegative(path, MaxOutput);
		ThrowIfInfiniteOrNegative(path, ErrorTolerance);
		ThrowIfInfiniteOrNegative(path, IncreaseEdgeHoldMilliseconds);
		ThrowIfInfiniteOrNegative(path, DecreaseEdgeHoldMilliseconds);
		ThrowIfInfiniteOrNegative(path, OutputRiseMilliseconds);
		ThrowIfInfiniteOrNegative(path, OutputFallMilliseconds);
		ThrowIfInfiniteOrNegative(path, ZoomTargetDeadBand);
		ThrowIfInfiniteOrNegative(path, MinimumTargetSmoothingMilliseconds);
		return;

		static void ThrowIfInfiniteOrNegative(string path, double value, [CallerArgumentExpression(nameof(value))] string? name = null)
		{
			if (!double.IsFinite(value) || value < 0)
			{
				throw new InvalidDataException($"{path}: {name} must be a finite non-negative number.");
			}
		}
	}
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip)]
[JsonSerializable(typeof(ZoomSettings))]
partial class ZoomSettingsJsonContext : JsonSerializerContext;

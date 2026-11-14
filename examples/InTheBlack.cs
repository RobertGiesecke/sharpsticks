#!/usr/bin/env dotnet

#:package SharpSticks.Editor@0.1.0-debug15
#:package SharpSticks.Overlay.Integration@0.1.0-debug15

using SharpSticks.InputSynthesis.Mouse;
using static System.TimeSpan;

// ReSharper disable GrammarMistakeInComment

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


BuildAndRunAsConsole(new()
{
	Name = "ItB minimal",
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

		RightStick.Axes.X.RouteTo(VJoy1.Axes.Roll),
		RightStick.Axes.Y.RouteTo(VJoy1.Axes.Pitch),
		RightStick.Axes.Twist.RouteTo(VJoy1.Axes.Yaw),

		(LeftStick.Axes.BrakeLever with { Mode = AxisMode.Unsigned })
			.RouteTo(
				VJoy1.Axes.ZoomAbsolute,
				scale: 2.0,
				offset: -1.0),

		Pedals.Axes.Seesaw.RouteTo(VJoy1.Axes.Seesaw),
	],
});


//pedals
[RenameAxis(DeviceNames.Pedals, Axis.Z, SharedNames.Seesaw)]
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
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Rz, "ZoomAbsolute")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Slider1, SharedNames.Seesaw)]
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
	public const string Seesaw = "Seesaw";
	public const string RightToeBrake = "RightToeBrake";
	public const string LeftToeBrake = "LeftToeBrake";
}

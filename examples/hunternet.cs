#!/usr/bin/env dotnet
#:project ../src/Editor/Editor.csproj

//#:package SharpSticks.Editor@0.1.0-preview.3
//#:package SharpSticks.Overlay.Integration@0.1.0-preview.3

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
    ],
    ButtonCapacity = OutputButtonCapacity.Maximum)]
[assembly: RenameDevice(DeviceNames.VirpilControls20220407RVpcStickWarBRD, "RightStick")]
[assembly: RenameDevice(DeviceNames.VirpilControls20220407LVpcStickWarBRD, "LeftStick")]
[assembly: RenameDevice(DeviceNames.VirpilControls20220407VpcRudderPedals, "Pedals")]
#endif


var modifierBlendCurve = new BlendedAxisCurve
{
	NormalCurve = new AxisCurve { Max = 1.0d },
	PrecisionCurve = new AxisCurve { Max = 0.2d },

	ModifierAxes = [LeftStick.Axes.BrakeLever],
	Stateful = true,
};


// 50% when left 2nd stage trigger is pressed, blended otherwise
var blendedCurveWithPrecisionHold = new WhenButtonPressedAxisModifier
{
	Buttons = [LeftStick.Buttons.SecondStageTrigger],
	WhenPressed = new AxisCurve { Max = 0.5d },
	WhenNotPressed = modifierBlendCurve,
	//WhenNotPressed = new AxisCurve { Max = 1.0d },
	Stateful = WhenButtonPressedStateful.WhenPressed,
};

var abc = new Layer("alternatives")
{
	HideSameSource = true,
	HideSameTarget = true,
};

BuildAndRunAsConsole(new()
{
	Name = "Hunternet",
	Routes =
	[
		RightStick.Buttons.Trigger.RouteTo(VJoy1.Buttons.Fire1),
		// hold zoom when at least 5% pulled, brake lever rests at -1.0, fully pulled is 0.0
		LeftStick.Axes.BrakeLever.RouteWhenInRange(-0.8d, 1d, VJoy1.Buttons.HoldForZoom,
			options: new()
			{
				IncludeMax = true,
				Mode = AxisZoneTriggerMode.Hold,
			}),
		RightStick.Buttons.SecondStageTrigger.RouteTo(VJoy1.Buttons.Fire2),
		RightStick.Buttons.CounterMeasureHatEast.RouteTo(VJoy1.Buttons.Fire2),
		LeftStick.Buttons.Outer2WayUp.RouteTo(VJoy1.Buttons.CenterHeadTracking),
		RightStick.Axes.X.GroupWith(RightStick.Axes.Y, RightStick.Axes.Twist)
			.RouteToSameAxesOnOutput(VJoy1, modifier: modifierBlendCurve),
	],
});

// pedals
[RenameAxis(DeviceNames.Pedals, Axis.Z, "Seesaw")]
[RenameAxis(DeviceNames.Pedals, Axis.Slider1, "LeftToeBrake")]
[RenameAxis(DeviceNames.Pedals, Axis.Slider2, "RightToeBrake")]
// right stick
[RenameAxis(DeviceNames.RightStick, Axis.Z, "Twist")]
[RenameButton(DeviceNames.RightStick, 1, "Trigger")]
[RenameButton(DeviceNames.RightStick, 2, "SecondStageTrigger")]
[RenameButton(DeviceNames.RightStick, 18, "CounterMeasureHatEast")]
// left stick
[RenameAxis(DeviceNames.LeftStick, Axis.Slider1, "BrakeLever")]
[RenameButton(DeviceNames.LeftStick, 1, "Trigger")]
[RenameButton(DeviceNames.LeftStick, 2, "SecondStageTrigger")]
[RenameButton(DeviceNames.LeftStick, 11, "Outer2WayUp")]
[RenameButton(DeviceNames.LeftStick, 16, "Pinkie")]
[RenameButton(DeviceNames.LeftStick, 20, "BrakeLever")]

// vjoy device
[RenameButton(DeviceNames.VJoyDevice1, 1, "Fire1")]
[RenameButton(DeviceNames.VJoyDevice1, 2, "Fire2")]
[RenameButton(DeviceNames.VJoyDevice1, 3, "Fire3")]
[RenameButton(DeviceNames.VJoyDevice1, 79, "CenterHeadTracking")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.X, "Roll")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Y, "Pitch")]
[RenameAxis(DeviceNames.VJoyDevice1, Axis.Z, "Yaw")]
[RenameButton(DeviceNames.VJoyDevice1, 71, "SwitchToWeaponGroup1")]
[RenameButton(DeviceNames.VJoyDevice1, 72, "SwitchToWeaponGroup2")]
[RenameButton(DeviceNames.VJoyDevice1, 20, "HoldForZoom")]
// ssss
partial class Devices;
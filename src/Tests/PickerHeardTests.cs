using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>
/// The lines of the controls that react while a question for an input is open. Several can react at once, and with hundreds of
/// routes it takes long to find all inputs, so that isn't done again for each of them.
/// </summary>
public sealed class PickerHeardTests
{
	private static readonly DeviceList _Connected = EditorProfiles.Connected;

	private readonly Workspace _Work = new("flight", 1, EditorProfiles.Flight);
	private readonly LiveControls _Live = new(TimeProvider.System);

	private PickerPage Ask(Func<object, bool>? accepts = null) => PickerControls.Input(_Work, "Which input?", accepts ?? (static _ => true), static _ => null);

	private static LiveControl Control(string device, string origin) => new(ControlsModel.DeviceGroup(device), origin);

	private static HeardControl Heard(int device, RuntimeControlKind kind, int number) => new(new(1, 1, new(kind, device, number)), _Connected.Devices!.Value[device]);

	/// <summary>The devices report these buttons of the left stick, which has only 32 as far as the profile knows.</summary>
	private void Report(params int[] buttons)
	{
		var layout = new LiveLayout { Number = 1, Profile = "flight", Revision = 1, IsWatch = true, Devices = [new("left", [], [..buttons], [])] };
		((TelemetrySink)Take).SendControls(layout, true, static _ => new(true, 0));

		void Take(ReadOnlySpan<byte> message)
		{
			if (LiveControlsReader.TryRead(layout, message, out var controls))
			{
				_Live.Read(layout, controls, static _ => { });
			}
		}
	}

	[Fact]
	public void AnInputOfTheList_IsNotLookedForAgain()
	{
		var page = Ask();
		var axis = page.Items.Single(static item => item.Text == "Twist").Mark!.Line;
		var button = page.Items.Single(static item => item is { Text: "Button 9", Sub: "Right stick" }).Mark!.Line;

		Assert.Same(axis, page.Listen!(_Live, Control("right", axis.Origin))!.Live!.Value.Line);
		Assert.Same(button, page.Listen(_Live, Control("right", button.Origin))!.Live!.Value.Line);
		var right = _Connected.Devices!.Value.IndexOf(_Connected.Devices.Value.Single(static device => device.ProductName == "Right"));
		Assert.Same(axis, page.Hear!(_Connected, Heard(right, RuntimeControlKind.Axis, (int)Axis.Z))!.Live!.Value.Line);
		Assert.Same(button, page.Hear(_Connected, Heard(right, RuntimeControlKind.Button, 9))!.Live!.Value.Line);
	}

	[Fact]
	public void WhatOnlyTheDeviceKnows_IsLookedForOnce_UntilItReportsMore()
	{
		var page = Ask();
		Report(40, 41);
		var first = page.Listen!(_Live, Control("left", "Button 40"))!;
		Assert.Equal("Button 40", first.Text);

		var line = first.Live!.Value.Line;
		Assert.Same(line, page.Listen(_Live, Control("left", "Button 40"))!.Live!.Value.Line);
		Assert.Equal("Button 41", page.Listen(_Live, Control("left", "Button 41"))!.Text);
		Assert.Same(line, page.Listen(_Live, Control("left", "Button 40"))!.Live!.Value.Line);

		Assert.Null(page.Listen(_Live, Control("left", "Button 42")));
		Report(40, 41, 42);
		Assert.Equal("Button 42", page.Listen(_Live, Control("left", "Button 42"))!.Text);
	}

	[Fact]
	public void WhatIsNoAnswer_HasNoLine()
	{
		var page = Ask(PickerControls.IsAxis);
		Report(40);

		Assert.Null(page.Listen!(_Live, Control("right", "Button 9")));
		Assert.Null(page.Listen(_Live, Control("left", "Button 40")));
		Assert.Null(page.Hear!(_Connected, Heard(0, RuntimeControlKind.Button, 1)));
		Assert.NotNull(page.Listen(_Live, Control("right", "Z")));
	}

	/// <summary>Another window can change the profile while the question is open.</summary>
	[Fact]
	public void AChangeOfTheProfile_IsInTheNextLine()
	{
		var page = Ask();
		Assert.Equal("Twist", page.Listen!(_Live, Control("right", "Z"))!.Text);

		_Work.Edit(static document => document with { Devices = document.Devices!.SetItem("right", document.Devices["right"] with { Axes = document.Devices["right"].Axes!.SetItem("z", new() { Name = "Rudder" }) }) });

		Assert.Equal("Rudder", page.Listen(_Live, Control("right", "Z"))!.Text);
	}
}
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Testing;

namespace SharpSticks.Tests;

public sealed class ListenPlugsTests : IDisposable
{
	private static readonly Guid Stick = ProductGuidEncoder.Encode(0x3344, 0x80CB);
	private static readonly Guid Pedals = ProductGuidEncoder.Encode(0x231D, 0x011F);
	private static readonly TimeSpan Settle = FromMilliseconds(300);

	private readonly FakePlugBoard _Board = new();
	private readonly List<JsonElement> _Sent = [];
	private readonly FakePlug _Left;
	private readonly ListenPlugs<FakeJoystickDevice> _Plugs;
	private readonly ListenLoop _Loop;
	private double _Now;

	public ListenPlugsTests()
	{
		_Left = _Board.Add("Left stick", Stick);
		_Plugs = new(_Board, Settle);
		_Loop = new("windows", [.._Plugs.Open()], null, null, [RuntimeControlKind.Button, RuntimeControlKind.Axis]);
		_Loop.Plugs = now => _Plugs.Update(_Loop, now);
		_Loop.Restart(Zero, Send);
	}

	public void Dispose()
	{
		_Plugs.Dispose();
		_Board.Dispose();
	}

	private Action? _WhenSaid;

	private void Send(string message)
	{
		_Sent.Add(JsonDocument.Parse(message).RootElement);
		if (_Sent[^1].GetProperty("type").GetString() == "listen.listening")
		{
			_WhenSaid?.Invoke();
		}
	}

	/// <summary>What the pump does, for a while.</summary>
	private void Run(double ms)
	{
		for (var end = _Now + ms; _Now < end;)
		{
			_Now += 5;
			if (_Loop.Plugs!(FromMilliseconds(_Now)))
			{
				_Loop.Announce(FromMilliseconds(_Now), Send);
			}

			_Loop.Poll(FromMilliseconds(_Now), Send);
		}
	}

	private List<JsonElement> Of(string type) => [.._Sent.Where(message => message.GetProperty("type").GetString() == type)];

	private static (int Number, string Name)[] Devices(JsonElement listening) =>
		[..listening.GetProperty("devices").EnumerateArray().Select(static device => (device.GetProperty("number").GetInt32(), device.GetProperty("productName").GetString()!))];

	[Fact]
	public void ADeviceThatArrives_IsListenedTo_UnderANewNumber_InTheSameRound()
	{
		Run(200);

		var pedals = _Board.Add("Pedals", Pedals);
		Run(200);
		Assert.Single(Of("listen.listening"));
		Run(200);

		var said = Of("listen.listening");
		Assert.Equal(2, said.Count);
		Assert.Equal((1, 1), (said[0].GetProperty("round").GetInt32(), said[1].GetProperty("round").GetInt32()));
		Assert.Equal([(0, "Left stick"), (1, "Pedals")], Devices(said[1]));

		pedals.Device.PressButton(3);
		Run(100);
		var found = Assert.Single(Of("listen.candidate"));
		Assert.Equal((1, "Pedals", 3), (found.GetProperty("device").GetProperty("number").GetInt32(), found.GetProperty("device").GetProperty("productName").GetString(),
			found.GetProperty("control").GetProperty("button").GetInt32()));
	}

	[Fact]
	public void AnIgnoredDevice_IsNeverOpened_AlsoWhenItComesLater()
	{
		using var board = new FakePlugBoard();
		board.Add("Left stick", Stick);
		board.Add("Pedals", Pedals);
		using var plugs = new ListenPlugs<FakeJoystickDevice>(board, Settle) { Ignored = new() { Ignored = [new() { ProductName = "Pedals", ProductGuid = Pedals }] } };
		var loop = new ListenLoop("windows", [..plugs.Open()], null, null, [RuntimeControlKind.Button]);
		Assert.Equal("Left stick", Assert.Single(plugs.Devices).Name);

		// Another one arrives, and the look at what is there leaves the ignored one alone.
		board.Add("Box", ProductGuidEncoder.Encode(0x1111, 0x2222));
		plugs.Update(loop, Zero);
		Assert.True(plugs.Update(loop, Settle));
		Assert.Equal(["Box", "Left stick"], plugs.Devices.Select(static device => device.Name).Order());
	}

	[Fact]
	public void OfTwoOfOneProduct_OnlyTheIgnoredOneIsLeftOut()
	{
		InputDeviceIdentity One(int number) => new() { ProductName = "Stick", ProductGuid = Stick, InstanceGuid = new(number, 0, 0, new byte[8]) };
		var ignored = IgnoredHardware.Parse(new IgnoredHardware { Used = [One(1)], Ignored = [One(2)] }.ToJson())!;
		Assert.Equal([One(1)], ignored.Without([One(2), One(1)], static device => device));

		// The used one was plugged in elsewhere and has another instance now. A start would take it, so it isn't the ignored one.
		Assert.Equal([One(3)], ignored.Without([One(3)], static device => device));
		Assert.Equal([One(3)], ignored.Without([One(3), One(2)], static device => device));
	}

	[Fact]
	public void APressAtTheMomentTheNewDeviceIsSaid_Counts()
	{
		Run(200);
		var pedals = _Board.Add("Pedals", Pedals);

		// Whoever hears of the device may press at once, before the loop looks the next time.
		_WhenSaid = () => pedals.Device.PressButton(3);
		Run(600);

		Assert.Equal("Pedals", Assert.Single(Of("listen.candidate")).GetProperty("device").GetProperty("productName").GetString());
	}

	[Fact]
	public void WhatIsDownOnADeviceThatArrives_HasToBeLetGoFirst()
	{
		Run(200);
		var pedals = _Board.Add("Pedals", Pedals, announce: false);
		pedals.Buttons.Add(2);
		_Board.Unplug(pedals, failReads: false);
		_Board.PlugIn(pedals);
		Run(600);
		Assert.Empty(Of("listen.candidate"));

		pedals.Device.ReleaseButton(2);
		Run(50);
		pedals.Device.PressButton(2);
		Run(100);

		Assert.Single(Of("listen.candidate"));
	}

	[Fact]
	public void ADeviceThatLeaves_DropsOut_AndIsClosed_AndComesBackUnderANewNumber()
	{
		var pedals = _Board.Add("Pedals", Pedals);
		Run(600);
		var first = pedals.Device;

		_Board.Unplug(pedals);
		Run(600);

		Assert.Equal([(0, "Left stick")], Devices(Of("listen.listening")[^1]));
		Assert.True(first.IsDisposed);
		Assert.Single(_Plugs.Devices);

		_Board.PlugIn(pedals);
		Run(600);

		Assert.Equal([(0, "Left stick"), (2, "Pedals")], Devices(Of("listen.listening")[^1]));
		Assert.Equal(2, pedals.Opens);
		Assert.Equal(1, _Left.Opens);
	}

	[Fact]
	public void ItOnlyLooks_AfterAHint_AndAMomentLater()
	{
		var listings = _Board.Listings;
		Run(1000);
		Assert.Equal(listings, _Board.Listings);

		_Board.Announce();
		Run(250);
		Assert.Equal(listings, _Board.Listings);
		Run(100);

		Assert.Equal(listings + 1, _Board.Listings);
		Assert.Single(Of("listen.listening"));
	}

	[Fact]
	public void ADeviceThatCannotBeOpenedYet_IsTriedAgain()
	{
		_Board.CanOpen = false;
		_Board.Add("Pedals", Pedals);
		Run(400);
		Assert.Single(Of("listen.listening"));

		_Board.CanOpen = true;
		Run(400);

		Assert.Equal(2, Devices(Of("listen.listening")[^1]).Length);
	}

	[Fact]
	public void Dispose_ClosesTheDevices_AndStopsWatching()
	{
		Assert.Equal(1, _Board.Watchers);
		var device = _Left.Device;

		_Plugs.Dispose();

		Assert.True(device.IsDisposed);
		Assert.Equal(0, _Board.Watchers);
	}

	[Fact]
	public void ThePage_KeepsWhatItHeard_WhenTheDevicesChange()
	{
		using var client = new ListenClient(new HostConnection(), static () => PageFocus.Away, new ManualTimers());
		Run(200);
		_Left.Device.PressButton(1);
		Run(100);
		_Board.Add("Pedals", Pedals);
		Run(600);

		foreach (var message in _Sent)
		{
			if (message.GetProperty("type").GetString() == "listen.listening")
			{
				client.OnListening(message);
			}
			else
			{
				client.OnCandidate(message);
			}
		}

		Assert.Equal(ListenState.Listening, client.State);
		Assert.Single(client.Heard);
		Assert.Equal(2, client.Devices!.Devices!.Value.Length);
	}
}

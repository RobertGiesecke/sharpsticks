using System.Text.Json;
using SharpSticks.App;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Devices that seem to be at rest until they report for the first time (<see cref="JoystickDevice.StartsSilent"/>).</summary>
public sealed class SilentDeviceTests : IDisposable
{
	private readonly SimulatedListener _Devices = new(new()
	{
		System = DeviceMatching.Windows,
		Devices = [new() { ProductName = "Throttle", Axes = [Axis.X], ButtonCount = 40, HatCount = 1, Number = 0 }],
	});

	private readonly System.Collections.Concurrent.BlockingCollection<JsonElement> _Sent = [];

	public void Dispose() => _Devices.Dispose();

	private void Do(params string[] moves) => Assert.All(moves, move => Assert.True(_Devices.Do(move)));

	private static string Button(int number, bool isPressed = true) => $$"""{ "device": 0, "button": {{number}}, "pressed": {{(isPressed ? "true" : "false")}} }""";

	private JsonElement Take() => _Sent.TryTake(out var message, TimeSpan.FromSeconds(10)) ? message : throw new TimeoutException();

	private ListenCandidate Next() => ListenMessages.ReadCandidate(Take());

	private void Start()
	{
		_Devices.Start(this, ListenMessages.Usual, text => _Sent.Add(JsonDocument.Parse(text).RootElement));
		Assert.Equal(1, Take().GetProperty("round").GetInt32());
	}

	[Fact]
	public void WhatIsOnInTheFirstReport_IsNoPress_UntilItIsLetGo()
	{
		Do("""{ "device": 0, "silent": true }""", Button(36));
		Start();

		// Its own report has the switch that was on all the time too, in whatever order the two are said.
		Do(Button(5));
		var first = new[] { Next(), Next() }.OrderBy(static found => found.Control.Number).ToArray();
		Assert.All(first, static found => Assert.Equal((true, true, 0), (found.Unsure, found.Held, found.Presses)));
		Assert.Equal([5, 36], first.Select(static found => found.Control.Number));

		Do(Button(5, false));
		var released = Next();
		Assert.Equal((5, false, false, 1), (released.Control.Number, released.Unsure, released.Held, released.Presses));

		// It has reported, so the next one is a press at once.
		Do(Button(7));
		var next = Next();
		Assert.Equal((7, false, 1), (next.Control.Number, next.Unsure, next.Presses));
	}

	[Fact]
	public void AfterARestart_TheDeviceIsKnown()
	{
		Do("""{ "device": 0, "silent": true }""");
		Start();
		Do(Button(5));
		Assert.True(Next().Unsure);
		Assert.True(_Devices.Restart(this));
		while (!Take().TryGetProperty("devices", out _))
		{
		}

		Do(Button(7));
		Assert.Equal((7, false, 1), Next() is var found ? (found.Control.Number, found.Unsure, found.Presses) : default);
	}

	[Fact]
	public void ADeviceThatSaysWhereItIs_HasNoDoubt()
	{
		Do(Button(36));
		Start();
		Do(Button(5));
		Assert.Equal((5, false, 1), Next() is var found ? (found.Control.Number, found.Unsure, found.Presses) : default);
	}
}

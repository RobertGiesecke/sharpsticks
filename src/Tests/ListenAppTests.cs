using System.Collections.Concurrent;
using System.IO.Pipes;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class ListenProcessTests
{
	/// <summary>What <c>sharpsticks listen</c> does, on a thread of the test and with a made-up stick.</summary>
	private sealed class Child : IRunnerProcess
	{
		private readonly AnonymousPipeServerStream _ToChild = new(PipeDirection.Out);
		private readonly AnonymousPipeServerStream _FromChild = new(PipeDirection.In);
		// Whoever waits for the end goes on by itself. Otherwise the test that waits runs on the thread of the child, and
		// the listener, which waits too, hears of the end only when the test is through.
		private readonly TaskCompletionSource _Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public Child(FakeJoystickDevice stick, string[] arguments, string? failure)
		{
			var commands = new StreamReader(new AnonymousPipeClientStream(PipeDirection.In, _ToChild.ClientSafePipeHandle));
			var messages = new StreamWriter(new AnonymousPipeClientStream(PipeDirection.Out, _FromChild.ClientSafePipeHandle)) { AutoFlush = true };
			Input = new StreamWriter(_ToChild);
			Output = new StreamReader(_FromChild);
			Errors = new StringReader(failure ?? string.Empty);
			new Thread(() =>
			{
				if (failure is null)
				{
					var pump = new ListenPump(messages.WriteLine, FromMilliseconds(1));
					pump.Follow(commands);
					pump.Run(new("windows", [stick], null, null, ListenMessages.Kinds(arguments[1].Split(','))!.Value));
				}

				messages.Dispose();
				_Ended.SetResult();
			}) { IsBackground = true }.Start();
		}

		public bool WasKilled { get; private set; }
		public TextWriter Input { get; }
		public TextReader Output { get; }
		public TextReader Errors { get; }
		public Task WaitForExitAsync() => _Ended.Task;
		public Task Ended => _Ended.Task;
		public void Kill() => WasKilled = true;
		public void Dispose() => _FromChild.Dispose();
	}

	private readonly FakeJoystickDevice _Stick = new(1, "Stick", [Axis.X]);
	private readonly BlockingCollection<JsonElement> _Sent = [];
	private readonly List<string[]> _Started = [];
	private readonly List<Child> _Children = [];
	private string? _Failure;

	// However busy the machine is, a child that ends when it is told to is not ended by force.
	private ListenProcess Listener() => new(arguments =>
	{
		_Started.Add(arguments);
		var child = new Child(_Stick, arguments, _Failure);
		_Children.Add(child);
		return child;
	}) { Patience = Patience.Limit };

	private void Send(string message) => _Sent.Add(JsonDocument.Parse(message).RootElement);
	private JsonElement Take() => _Sent.TryTake(out var message, Patience.Limit) ? message : throw new TimeoutException();

	[Fact]
	public void ItStartsAProcessWithTheKinds_AndPassesOnWhatThatPrints()
	{
		using var listener = Listener();

		listener.Start(this, [RuntimeControlKind.Button, RuntimeControlKind.Key], Send);

		Assert.Equal("listen.listening", Take().GetProperty("type").GetString());
		Assert.Equal(["listen", "button,key"], Assert.Single(_Started));
		_Stick.PressButton(3);
		Assert.Equal(3, Take().GetProperty("control").GetProperty("button").GetInt32());
	}

	[Fact]
	public void Restart_TellsTheProcess()
	{
		using var listener = Listener();
		Assert.False(listener.Restart(this));
		listener.Start(this, [RuntimeControlKind.Button], Send);
		Take();

		Assert.True(listener.Restart(this));

		Assert.Equal(2, Take().GetProperty("round").GetInt32());
	}

	[Fact]
	public async Task Stop_EndsTheProcess_AndIsNoFailure()
	{
		using var listener = Listener();
		listener.Start(this, [RuntimeControlKind.Button], Send);
		Take();

		Assert.True(listener.Stop(this));

		await _Children[0].Ended.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		Assert.False(listener.Stop(this));
		Assert.False(_Sent.TryTake(out _, FromMilliseconds(200)));
		Assert.False(_Children[0].WasKilled);
	}

	[Fact]
	public void AProcessThatEndsByItself_IsAFailureWithWhatItSaid()
	{
		_Failure = "No device can be opened.\r\n";
		using var listener = Listener();

		listener.Start(this, [RuntimeControlKind.Button], Send);

		var ended = Take();
		Assert.Equal(("listen.ended", "failed", "No device can be opened."),
			(ended.GetProperty("type").GetString(), ended.GetProperty("reason").GetString(), ended.GetProperty("message").GetString()));
		Assert.False(listener.Restart(this));
	}

	[Fact]
	public async Task StartingAgain_ReplacesTheProcess()
	{
		using var listener = Listener();
		listener.Start(this, [RuntimeControlKind.Button], Send);
		Take();

		listener.Start(this, [RuntimeControlKind.Axis], Send);

		await _Children[0].Ended.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		Assert.Equal(1, Take().GetProperty("round").GetInt32());
		Assert.Equal(2, _Started.Count);
	}
}

public sealed class SimulatedListenerTests
{
	private const string Devices =
		"""
		{ "system": "windows", "devices": [
		  { "productName": "LEFT Stick", "instanceGuid": "e5521c10-e31a-11f0-8003-444553540000", "axes": ["x","y","slider1"], "buttonCount": 32, "number": 0 },
		  { "productName": "Pedals", "instanceGuid": "c4d7e930-e0b2-11f0-8001-444553540000", "axes": ["x","y","z"], "buttonCount": 0, "number": 1 } ] }
		""";

	private readonly BlockingCollection<JsonElement> _Sent = [];

	private void Send(string message) => _Sent.Add(JsonDocument.Parse(message).RootElement);
	private JsonElement Take() => _Sent.TryTake(out var message, Patience.Limit) ? message : throw new TimeoutException();

	[Fact]
	public void AMove_IsFoundOnTheDeviceItNames()
	{
		using var listener = new SimulatedListener(DeviceList.Parse(Devices));
		listener.Start(this, [RuntimeControlKind.Button, RuntimeControlKind.Axis], Send);
		Assert.Equal(2, Take().GetProperty("devices").GetArrayLength());

		Assert.True(listener.Do("""{ "device": 0, "button": 5, "pressed": true }"""));
		var button = Take();
		Thread.Sleep(ListenDetector.BaselineTime + FromMilliseconds(100));
		Assert.True(listener.Do("""{ "device": 1, "axis": "z", "value": 1.0 }"""));
		var axis = Take();

		Assert.Equal(("LEFT Stick", 5), (button.GetProperty("device").GetProperty("productName").GetString(), button.GetProperty("control").GetProperty("button").GetInt32()));
		Assert.Equal(("Pedals", "z", 0.5), (axis.GetProperty("device").GetProperty("productName").GetString(), axis.GetProperty("control").GetProperty("axis").GetString(),
			axis.GetProperty("travel").GetDouble()));
	}

	[Fact]
	public void AHat_IsPushedAndLetGo()
	{
		using var listener = new SimulatedListener(DeviceList.Parse(Devices.Replace("\"buttonCount\": 32,", "\"buttonCount\": 32, \"hatCount\": 1,")));
		listener.Start(this, [RuntimeControlKind.Hat], Send);
		Take();

		Assert.True(listener.Do("""{ "device": 0, "hat": 1, "direction": "upRight" }"""));
		Assert.Equal("upRight", Take().GetProperty("control").GetProperty("direction").GetString());
		Assert.True(listener.Do("""{ "device": 0, "hat": 1 }"""));
		Assert.False(Take().GetProperty("held").GetBoolean());

		Assert.False(listener.Do("""{ "device": 0, "hat": 2, "direction": "up" }"""));
		Assert.False(listener.Do("""{ "device": 1, "hat": 1, "direction": "up" }"""));
	}

	[Fact]
	public void KeysAndMouseButtons_AreMovesToo()
	{
		using var listener = new SimulatedListener(DeviceList.Parse(Devices));
		listener.Start(this, [RuntimeControlKind.Key, RuntimeControlKind.MouseButton], Send);
		Take();

		Assert.True(listener.Do("""{ "key": "F5", "pressed": true }"""));
		Assert.Equal("F5", Take().GetProperty("control").GetProperty("key").GetString());
		Assert.True(listener.Do("""{ "mouseButton": "x1", "pressed": true }"""));
		Assert.Equal("mouseButton", Take().GetProperty("control").GetProperty("kind").GetString());
	}

	[Fact]
	public void ADeviceThatIsPulledOut_DropsOut_AndComesBack()
	{
		using var listener = new SimulatedListener(DeviceList.Parse(Devices));
		listener.Start(this, [RuntimeControlKind.Button], Send);
		Assert.Equal(2, Take().GetProperty("devices").GetArrayLength());

		Assert.True(listener.Do("""{ "device": 0, "plugged": false }"""));
		var without = Take();
		Assert.Equal(("listen.listening", 1, "Pedals"), (without.GetProperty("type").GetString(), without.GetProperty("round").GetInt32(),
			Assert.Single(without.GetProperty("devices").EnumerateArray()).GetProperty("productName").GetString()));
		Assert.False(listener.Do("""{ "device": 0, "plugged": false }"""));

		Assert.True(listener.Do("""{ "device": 0, "plugged": true }"""));
		Assert.Equal(2, Take().GetProperty("devices").GetArrayLength());
		Assert.True(listener.Do("""{ "device": 0, "button": 5, "pressed": true }"""));
		Assert.Equal("LEFT Stick", Take().GetProperty("device").GetProperty("productName").GetString());
	}

	[Fact]
	public void TheMouse_TellsHowFarItWent()
	{
		using var listener = new SimulatedListener(DeviceList.Parse(Devices));
		listener.Start(this, [RuntimeControlKind.MouseAxis], Send);
		Take();
		// Where it is at first counts as nothing.
		Thread.Sleep(FromMilliseconds(200));

		Assert.True(listener.Do("""{ "mouseAxis": "x", "counts": 120 }"""));
		var moved = Take();
		Assert.Equal(("mouseAxis", "x", 120), (moved.GetProperty("control").GetProperty("kind").GetString(), moved.GetProperty("control").GetProperty("axis").GetString(),
			moved.GetProperty("counts").GetInt64()));
		Assert.False(listener.Do("""{ "mouseAxis": "x" }"""));
		Assert.False(listener.Do("""{ "mouseAxis": "sideways", "counts": 3 }"""));
	}

	[Theory]
	[InlineData("""{ "device": 7, "button": 1, "pressed": true }""")]
	[InlineData("""{ "device": 1, "button": 1, "pressed": true }""")]
	[InlineData("""{ "device": 1, "axis": "slider2", "value": 1 }""")]
	[InlineData("""{ "key": "NoSuchKey", "pressed": true }""")]
	[InlineData("not json")]
	public void WhatCannotBeDone_IsNoMove(string line)
	{
		using var listener = new SimulatedListener(DeviceList.Parse(Devices));

		Assert.False(listener.Do(line));
	}

	[Fact]
	public void LinesAddedToTheFile_AreDoneWhenTheyAreFound()
	{
		var path = Path.Combine(Path.GetTempPath(), $"sharpsticks-listen-{Guid.NewGuid():N}.txt");
		try
		{
			using var listener = new SimulatedListener(DeviceList.Parse(Devices), path);
			listener.Start(this, [RuntimeControlKind.Button], Send);
			Take();

			File.AppendAllText(path, """{ "device": 0, "button": 2, "pressed": true }""" + "\n");
			Assert.Equal(2, Take().GetProperty("control").GetProperty("button").GetInt32());
			File.AppendAllText(path, """{ "device": 0, "button": 9, "pressed": true }""" + "\n" + """{ "device": 0, "butt""");
			Assert.Equal(9, Take().GetProperty("control").GetProperty("button").GetInt32());
		}
		finally
		{
			File.Delete(path);
		}
	}
}

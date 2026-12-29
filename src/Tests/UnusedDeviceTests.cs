using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Live values of devices that are plugged in, pulled out and plugged in again, also of those that no route reads.</summary>
public sealed class UnusedDeviceTests : IDisposable
{
	private const string Product = "00000001-0000-0000-0000-504944564944";
	private const string OtherProduct = "00000002-0000-0000-0000-504944564944";
	private const string Instance = "22222222-0000-0000-0000-000000000000";

	// Ids as DeviceMatching gives them: the aliases in order.
	private const int StickId = 0;
	private const int ThrottleId = 1;

	private readonly FakePlugBoard _Board = new();
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakePlug _Stick;
	private readonly BlockingCollection<string> _Messages = [];
	private readonly Dictionary<string, Dictionary<string, string>> _Devices = [];
	private readonly CancellationTokenSource _Stop = new();
	private TelemetryReporter? _Reporter;
	private Task _Loop = Task.CompletedTask;
	private bool _HasValues;

	public UnusedDeviceTests()
	{
		_Stick = _Board.Add("Stick", new(Product));
		_Stick.DeviceId = StickId;
		_Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
	}

	public void Dispose()
	{
		_Stop.Cancel();
		_Loop.Wait(Patience.Limit);
		_Board.Dispose();
		_Fakes.Dispose();
	}

	private static string Profile(string product = OtherProduct, string? instance = null)
	{
		var identity = $$"""{ "productName": "Throttle", "productGuid": "{{product}}"{{(instance is null ? null : $", \"instanceGuid\": \"{instance}\"")}} }""";
		return Json(AxisRoute()).Replace("\"devices\": {",
			$$"""
			"devices": {
			    "throttle": { "name": "Throttle", "identities": { "windows": {{identity}}, "linux": {{identity}} } },
			""", StringComparison.Ordinal);
	}

	private FakePlug AddThrottle(string product = OtherProduct, string? instance = null)
	{
		var throttle = _Board.Add("Throttle", new(product), instance is null ? null : new(instance), announce: false);
		throttle.DeviceId = ThrottleId;
		throttle.Buttons.Add(3);
		return throttle;
	}

	private void Start(bool isWatch, string? json = null, bool controls = true)
	{
		var profile = Load(json ?? Profile());
		if (isWatch)
		{
			Run(ProfileRuntime.Build(profile, _Board, WatchOutputDeviceFactory.Instance));
		}
		else
		{
			Run(ProfileRuntime.Build(profile, _Board, _Fakes.OutputDeviceFactory));
		}

		Watch(controls);
		return;

		void Run<TOutputDevice>(ProfileRuntime<FakeJoystickDevice, TOutputDevice> runtime) where TOutputDevice : OutputDevice
		{
			var reporter = _Reporter = runtime.ReportTo(line => _Messages.Add(Encoding.UTF8.GetString(line)));
			_Loop = Task.Factory.StartNew(() =>
			{
				using (runtime)
				using (reporter)
				{
					runtime.Run(_Stop.Token);
				}
			}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		}
	}

	private void Watch(bool controls = true) => _Reporter!.Watch(new() { MaxHz = 240, Revision = 1, Controls = controls, Routes = ["roll"] });

	/// <summary>Reads messages until the devices are as expected.</summary>
	private void Until(Func<bool> isDone, string what)
	{
		var clock = Stopwatch.StartNew();
		while (!isDone())
		{
			Assert.True(clock.Elapsed < Patience.Limit, $"{what}: {string.Join(", ", _Devices.Select(static device => $"{device.Key} {string.Join(' ', device.Value)}"))}");
			if (!_Messages.TryTake(out var line, 100))
			{
				continue;
			}

			using var message = JsonDocument.Parse(line);
			if (message.RootElement.GetProperty("type").GetString() is var type && type != "controls")
			{
				_HasValues |= type == "telemetry";
				continue;
			}

			foreach (var device in message.RootElement.GetProperty("devices").EnumerateArray())
			{
				var id = device.GetProperty("device").GetString()!;
				if (!device.GetProperty("available").GetBoolean())
				{
					_Devices.Remove(id);
					continue;
				}

				var controls = _Devices.TryGetValue(id, out var known) ? known : _Devices[id] = [];
				foreach (var button in device.GetProperty("buttons").EnumerateArray())
				{
					controls[$"{button.GetProperty("button")}"] = $"{button.GetProperty("pressed")}";
				}
			}
		}
	}

	private bool IsDown(string device, int button) => _Devices.GetValueOrDefault(device)?.GetValueOrDefault($"{button}") == "True";

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ADeviceThatNoRouteReads_IsShownFromTheMomentItIsPluggedIn(bool isWatch)
	{
		Start(isWatch);
		Until(() => _Devices.ContainsKey("stick"), "first message");
		Assert.False(_Devices.ContainsKey("throttle"));

		var throttle = AddThrottle();
		_Board.Announce();
		Until(() => IsDown("throttle", 3), "plugged in");
		throttle.Device.PressButton(1);
		Until(() => IsDown("throttle", 1), "pressed");
		// The stick goes on.
		_Stick.Device.PressButton(2);
		Until(() => IsDown("stick", 2), "button of the stick");

		_Board.Unplug(throttle);
		Until(() => !_Devices.ContainsKey("throttle"), "pulled out");
		var first = throttle.Device;
		_Board.PlugIn(throttle);
		Until(() => IsDown("throttle", 3), "plugged in again");
		Assert.True(first.IsDisposed);
		throttle.Device.PressButton(4);
		Until(() => IsDown("throttle", 4), "pressed again");
	}

	/// <summary>One that the profile found at its start, on a system where a dead device goes on giving its last state.</summary>
	[Fact]
	public void ADeviceThatComesBack_IsOpenedAgain_AlsoIfReadingItNeverFailed()
	{
		var throttle = AddThrottle();
		Start(isWatch: true);
		Until(() => IsDown("throttle", 3), "first message");
		var listings = _Board.Listings;

		_Board.Unplug(throttle, failReads: false);
		// The runtime's supervisor looks once, and this once.
		Until(() => _Board.Listings >= listings + 2, "looked");
		_Board.PlugIn(throttle);

		Until(() => throttle.Opens == 2, "opened again");
		throttle.Device.PressButton(1);
		Until(() => IsDown("throttle", 1), "pressed");
	}

	[Fact]
	public void ADeviceThatCantBeOpenedYet_IsTriedAgain()
	{
		Start(isWatch: false);
		Until(() => _Devices.ContainsKey("stick"), "first message");
		var listings = _Board.Listings;
		_Board.CanOpen = false;
		AddThrottle();
		_Board.Announce();
		Until(() => _Board.Listings >= listings + 3, "looked");

		_Board.CanOpen = true;

		Until(() => IsDown("throttle", 3), "opened");
	}

	[Fact]
	public void AsLongAsNobodyWatchesTheControls_NothingIsOpened()
	{
		Start(isWatch: false, controls: false);
		// Before the first frame, the supervisor of the runtime may not listen yet.
		Until(() => _HasValues, "it runs");
		var throttle = AddThrottle();
		var listings = _Board.Listings;
		_Board.Announce();
		Until(() => _Board.Listings > listings, "the supervisor of the runtime looked");
		Assert.Equal(0, throttle.Opens);

		Watch();
		Until(() => IsDown("throttle", 3), "somebody watches");
		Assert.Equal(1, throttle.Opens);
	}

	/// <summary>Of two devices of one product, the one that no route reads must not take the place of the one that is missing.</summary>
	[Fact]
	public void ADeviceThatNoRouteReads_IsNotTakenForAMissingOneOfTheSameProduct()
	{
		_Board.Unplug(_Stick);
		Start(isWatch: false, Profile(Product, Instance));

		var throttle = AddThrottle(Product, Instance);
		_Board.Announce();

		Until(() => IsDown("throttle", 3), "plugged in");
		throttle.Device.PressButton(1);
		Until(() => IsDown("throttle", 1), "pressed");
		Assert.False(_Devices.ContainsKey("stick"));
	}
}
using System.Collections.Concurrent;
using SharpSticks.App;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// The made-up live values of <c>sharpsticks editor</c> for a device that is pulled out: as a real profile reports
/// it, the device counts as let go.
/// </summary>
public sealed class SimulatedLostDeviceTests : IDisposable
{
	private readonly string _Home = Path.Combine(Path.GetTempPath(), "sharpsticks-tests", Guid.NewGuid().ToString("N"));

	public void Dispose()
	{
		try
		{
			Directory.Delete(_Home, recursive: true);
		}
		catch (IOException)
		{
		}
	}

	[Fact]
	public void TheRoutesOfALostDevice_AreAtRest_AndHaveNoRawValue()
	{
		// Z rests at its low end and so reads 0 to 1. The second stick stays.
		var json = Json(string.Join(",", AxisRoute(), AxisRoute("zoom", "main", "z", "z"), ButtonRoute, AxisRoute("other", "main", "x", "y").Replace("\"stick\"", "\"left\"")))
			.Replace("\"name\": \"Right stick\",", """ "name": "Right stick", "axes": { "z": { "neutral": { "kind": "min" } } }, """)
			.Replace("\"devices\": {", """ "devices": { "left": { "name": "Left stick", "identities": { "windows": { "productName": "Left", "productGuid": "00000002-0000-0000-0000-504944564944" } } }, """);
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		store.Create("Test", json);
		var id = Assert.Single(store.List()).Id;
		var lost = ImmutableHashSet<string>.Empty;
		var messages = new BlockingCollection<string>();
		using var telemetry = new SimulatedTelemetry(store) { MissingOf = _ => Volatile.Read(ref lost) };
		var receiver = new object();
		var latest = new Dictionary<string, JsonElement>();

		// Reads messages until the newest values of all routes fit.
		void Until(Func<bool> fits, string what)
		{
			var end = System.Diagnostics.Stopwatch.StartNew();
			while (!(latest.Count == 4 && fits()))
			{
				string? text = null;
				Assert.True(end.Elapsed < Patience.Limit && messages.TryTake(out text, Patience.Limit), $"Not within the time: {what}. Last: {string.Join(" ", latest.Values.Select(static route => route.GetRawText()))}");
				using var message = JsonDocument.Parse(text!);
				if (message.RootElement.GetProperty("type").GetString() == "telemetry")
				{
					foreach (var route in message.RootElement.GetProperty("routes").EnumerateArray())
					{
						latest[route.GetProperty("route").GetString()!] = route.Clone();
					}
				}
			}
		}

		double? Number(string route, string field) => latest[route].GetProperty(field) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

		telemetry.Subscribe(receiver, id, ["roll", "zoom", "fire", "other"], 200, messages.Add);
		Until(() => Number("roll", "raw") is not null && Number("roll", "normalized") is not 0.0 && Number("zoom", "normalized") is > 0.1, "the devices move");

		Volatile.Write(ref lost, ["stick"]);
		Until(() => Number("roll", "raw") is null && Number("zoom", "raw") is null && Number("fire", "normalized") == 0.0, "the stick is let go");

		foreach (var route in (string[])["roll", "zoom", "fire"])
		{
			Assert.True(latest[route].GetProperty("available").GetBoolean());
			Assert.Null(Number(route, "raw"));
			Assert.Null(Number(route, "rawMax"));
		}

		Assert.Equal((0.0, 0.0), (Number("roll", "normalized"), Number("roll", "output")));
		// In the middle of its travel it would read 0.5.
		Assert.Equal((0.0, 0.0), (Number("fire", "normalized"), Number("fire", "output")));

		// Nothing of it moves anymore, and the other device goes on.
		var moved = Number("other", "raw");
		Until(() => Number("other", "raw") != moved, "the other stick moves on");
		Assert.Equal((0.0, 0.0, 0.0), (Number("roll", "normalized"), Number("zoom", "normalized"), Number("fire", "normalized")));
		Assert.NotNull(Number("other", "raw"));

		// Plugged in again, it moves again.
		Volatile.Write(ref lost, []);
		Until(() => Number("roll", "raw") is not null && Number("zoom", "raw") is not null, "the stick is back");
		telemetry.Unsubscribe(receiver);
	}

	/// <summary>The device is there but known not to have it: as let go, and not among what the device reports.</summary>
	[Fact]
	public void WhatTheDeviceLacks_IsAtRest()
	{
		var json = Json(string.Join(",", AxisRoute(), AxisRoute("zoom", "main", "slider1", "z"), ButtonRoute.Replace("\"device\": \"stick\", \"button\": 1", "\"device\": \"stick\", \"button\": 9")))
			.Replace("\"productName\": \"Stick\",", """ "productName": "Stick", "axes": ["x", "y"], "buttonCount": 8, """);
		Assert.Contains("\"button\": 9", json);
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		store.Create("Test", json);
		var messages = new BlockingCollection<string>();
		using var telemetry = new SimulatedTelemetry(store);
		var receiver = new object();
		telemetry.Subscribe(receiver, Assert.Single(store.List()).Id, ["roll", "zoom", "fire"], 200, messages.Add, controls: true);

		var routes = new Dictionary<string, List<(double? Raw, double? Value)>>();
		var axes = new HashSet<string>();
		var buttons = new HashSet<int>();
		// A made-up button is held for one of four seconds, so within this time the button would have shown.
		var end = System.Diagnostics.Stopwatch.StartNew();
		while (end.Elapsed < TimeSpan.FromSeconds(4.2))
		{
			if (!messages.TryTake(out var text, 200))
			{
				continue;
			}

			using var message = JsonDocument.Parse(text);
			var root = message.RootElement;
			if (root.GetProperty("type").GetString() == "telemetry")
			{
				foreach (var route in root.GetProperty("routes").EnumerateArray())
				{
					var id = route.GetProperty("route").GetString()!;
					routes.TryAdd(id, []);
					routes[id].Add((Number(route, "raw"), Number(route, "normalized")));
				}
			}
			else if (root.GetProperty("type").GetString() == "controls")
			{
				foreach (var device in root.GetProperty("devices").EnumerateArray())
				{
					Assert.True(device.GetProperty("available").GetBoolean());
					axes.UnionWith(device.GetProperty("axes").EnumerateArray().Select(static axis => axis.GetProperty("axis").GetString()!));
					buttons.UnionWith(device.GetProperty("buttons").EnumerateArray().Select(static button => button.GetProperty("button").GetInt32()));
				}
			}
		}

		telemetry.Unsubscribe(receiver);
		Assert.True(routes["roll"].Distinct().Count() > 5);
		// Nobody says where the slider rests, so it is at its start.
		Assert.Equal([(null, -1.0)], routes["zoom"].Distinct());
		Assert.Equal([(null, 0.0)], routes["fire"].Distinct());
		Assert.DoesNotContain("slider1", axes);
		// What the profile doesn't read is there all the same: a device can have more than the profile knows.
		Assert.Contains("rz", axes);
		Assert.Contains(8, buttons);
		Assert.DoesNotContain(9, buttons);

		static double? Number(JsonElement route, string field) => route.GetProperty(field) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;
	}

	[Fact]
	public void TheStatesOfALostDevice_AreOff_InvertedOrNot_AndAToggleStays()
	{
		static string Route(string state) =>
			$$"""{ "kind": "button", "id": "r-{{state}}", "layer": "main", "source": { "kind": "computed", "source": "{{state}}" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }""";
		const string axis = """{ "kind": "axis", "device": "stick", "axis": "x" }""", button = """{ "kind": "button", "device": "stick", "button": 2 }""";
		// The axis rests in the middle: in none of these zones, and so inside of the inverted one's true part.
		const string states = $$$"""
			"zone": { "type": "axisZone", "settings": { "axis": {{{axis}}}, "min": 0.5, "max": 1 } },
			"outside": { "type": "axisZone", "inverted": true, "settings": { "axis": {{{axis}}}, "min": 0.5, "max": 1 } },
			"onZone": { "type": "buttonState", "inverted": true, "settings": { "button": { "kind": "computed", "source": "zone" }, "how": "held" } },
			"toggle": { "type": "buttonState", "settings": { "button": {{{button}}}, "how": "toggle" } }
			""";
		string[] ids = ["zone", "outside", "onZone", "toggle"];
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		store.Create("Test", Json(string.Join(",", ids.Select(Route))).Replace("\"curves\": {", $"\"computed\": {{ {states} }}, \"curves\": {{"));
		var id = Assert.Single(store.List()).Id;
		var lost = ImmutableHashSet<string>.Empty;
		var messages = new BlockingCollection<string>();
		using var telemetry = new SimulatedTelemetry(store) { MissingOf = _ => Volatile.Read(ref lost) };
		var receiver = new object();
		var latest = new Dictionary<string, (bool Available, double? Value)>();

		void Until(Func<bool> fits, string what)
		{
			var end = System.Diagnostics.Stopwatch.StartNew();
			while (!(latest.Count == ids.Length && fits()))
			{
				string? text = null;
				Assert.True(end.Elapsed < Patience.Limit && messages.TryTake(out text, Patience.Limit), $"Not within the time: {what}. Last: {string.Join(" ", latest)}");
				Take(text!);
			}
		}

		void Take(string text)
		{
			using var message = JsonDocument.Parse(text);
			if (message.RootElement.GetProperty("type").GetString() == "telemetry")
			{
				foreach (var route in message.RootElement.GetProperty("routes").EnumerateArray())
				{
					latest[route.GetProperty("route").GetString()![2..]] = (route.GetProperty("available").GetBoolean(),
						route.TryGetProperty("normalized", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null);
				}
			}
		}

		telemetry.Subscribe(receiver, id, [..ids.Select(static state => "r-" + state)], 200, messages.Add);
		Until(() => latest["outside"].Value == 1.0 && latest["zone"].Value == 0.0 && latest["onZone"].Value == 1.0, "the stick is there");

		Volatile.Write(ref lost, ["stick"]);
		Until(() => latest is { } now && !now["zone"].Available && !now["outside"].Available && !now["onZone"].Available, "the stick is gone");
		Assert.True(latest["toggle"].Available);
		Assert.NotNull(latest["toggle"].Value);

		Volatile.Write(ref lost, []);
		Until(() => latest["zone"].Available && latest["outside"].Available && latest["onZone"].Available, "the stick is back");
		telemetry.Unsubscribe(receiver);
	}
}

using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Profiles for the tests of the editor page.</summary>
internal static class EditorProfiles
{
	/// <summary>Two sticks and pedals, eleven routes in Main and the modes Gimbals, Gimbals fine and Landing. It has no problems.</summary>
	public static ProfileDocument Flight { get; } = ProfileJson.Parse(
		"""
		{
		  "formatVersion": 1, "id": "flight", "name": "Flight",
		  "devices": {
		    "left": {
		      "name": "Left stick", "axes": { "slider1": { "name": "Brake lever" } },
		      "buttons": { "1": { "name": "Left trigger" }, "2": { "name": "Gimbal button" }, "11": { "name": "Pinky" }, "20": { "name": "Second stage" } },
		      "identities": { "windows": { "productName": "Left", "productGuid": "00000001-0000-0000-0000-504944564944", "instanceGuid": "00000001-0000-0000-0000-000000000001", "axes": ["x", "y", "slider1"], "buttonCount": 32 } }
		    },
		    "right": {
		      "name": "Right stick", "axes": { "z": { "name": "Twist" }, "rx": { "name": "Thumb horizontal" }, "ry": { "name": "Thumb vertical" } },
		      "buttons": { "1": { "name": "Trigger" }, "6": { "name": "Thumb" }, "18": { "name": "Hat east" } },
		      "identities": { "windows": { "productName": "Right", "productGuid": "00000002-0000-0000-0000-504944564944", "instanceGuid": "00000002-0000-0000-0000-000000000001", "axes": ["x", "y", "z", "rx", "ry"], "buttonCount": 32 } }
		    },
		    "pedals": {
		      "name": "Pedals", "axes": { "z": { "name": "Seesaw" }, "slider1": { "name": "Left toe" }, "slider2": { "name": "Right toe" } },
		      "identities": { "windows": { "productName": "Pedals", "productGuid": "00000003-0000-0000-0000-504944564944", "instanceGuid": "00000003-0000-0000-0000-000000000001", "axes": ["z", "slider1", "slider2"], "buttonCount": 3 } }
		    }
		  },
		  "outputs": {
		    "vjoy": {
		      "deviceId": 1, "name": "vJoy 1", "axes": ["x", "y", "z", "rx", "ry", "rz", "slider1", "slider2"], "buttonCount": 128,
		      "axisNames": { "x": "Roll", "y": "Pitch", "z": "Yaw", "rx": "Gimbal X", "ry": "Gimbal Y", "rz": "Zoom", "slider1": "Seesaw", "slider2": "Wheel brake" },
		      "buttonNames": { "1": "Fire", "2": "Fire 2", "79": "Center view", "80": "Landing gear" }
		    }
		  },
		  "curves": {
		    "stick": { "kind": "curve", "name": "Stick", "exponent": 1.8 },
		    "precision": { "kind": "curve", "name": "Precision", "exponent": 2.6, "max": 0.5 }
		  },
		  "layers": [
		    { "id": "main" },
		    { "id": "gimbals", "name": "Gimbals" },
		    { "id": "gimbals-fine", "name": "Gimbals fine", "base": "gimbals" },
		    {
		      "id": "landing", "name": "Landing", "hideSameTarget": true,
		      "onActivated": [{ "kind": "press", "output": "vjoy", "button": 80 }, { "kind": "wait", "durationMs": 30 }, { "kind": "release", "output": "vjoy", "button": 80 }],
		      "onDeactivated": [{ "kind": "press", "output": "vjoy", "button": 80 }, { "kind": "wait", "durationMs": 30 }, { "kind": "release", "output": "vjoy", "button": 80 }]
		    }
		  ],
		  "layerControls": [
		    { "kind": "hold", "id": "hold-gimbals", "source": { "kind": "button", "device": "left", "button": 2 }, "layer": "gimbals" },
		    { "kind": "hold", "id": "hold-fine", "source": { "kind": "button", "device": "left", "button": 20 }, "layer": "gimbals-fine" },
		    { "kind": "cycle", "id": "cycle-landing", "source": { "kind": "button", "device": "left", "button": 11 }, "layers": ["landing"] }
		  ],
		  "routes": [
		    { "kind": "axisToMouse", "id": "mouse-x", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "rx" }, "direction": "x", "sensitivity": 2000 },
		    { "kind": "axisToMouse", "id": "mouse-y", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "ry" }, "direction": "y", "sensitivity": 2000 },
		    { "kind": "button", "id": "mouse-left", "layer": "main", "source": { "kind": "button", "device": "right", "button": 6 }, "target": { "kind": "mouseButton", "button": "left" } },
		    {
		      "kind": "macro", "id": "weapon-group", "layer": "main", "source": { "kind": "button", "device": "right", "button": 18 },
		      "onPress": [{ "kind": "press", "output": "vjoy", "button": 72 }, { "kind": "wait", "durationMs": 15 }, { "kind": "release", "output": "vjoy", "button": 72 }],
		      "onRelease": [{ "kind": "press", "output": "vjoy", "button": 71 }, { "kind": "wait", "durationMs": 15 }, { "kind": "release", "output": "vjoy", "button": 71 }]
		    },
		    { "kind": "button", "id": "fire", "layer": "main", "source": { "kind": "button", "device": "right", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
		    { "kind": "button", "id": "center", "layer": "main", "source": { "kind": "button", "device": "left", "button": 11 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 79 } },
		    { "kind": "axis", "id": "roll", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" }, "modifier": { "kind": "ref", "curve": "stick" } },
		    { "kind": "axis", "id": "pitch", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "y" }, "target": { "output": "vjoy", "axis": "y" }, "modifier": { "kind": "ref", "curve": "stick" } },
		    { "kind": "axis", "id": "yaw", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "z" }, "target": { "output": "vjoy", "axis": "z" }, "modifier": { "kind": "ref", "curve": "stick" } },
		    { "kind": "axis", "id": "zoom", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, "target": { "output": "vjoy", "axis": "rz" }, "scale": 2, "offset": -1 },
		    { "kind": "axis", "id": "seesaw", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "z" }, "target": { "output": "vjoy", "axis": "slider1" } },
		    { "kind": "button", "id": "landing-fire", "layer": "landing", "source": { "kind": "button", "device": "right", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } },
		    { "kind": "axis", "id": "landing-brake", "layer": "landing", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, "target": { "output": "vjoy", "axis": "slider2" } },
		    { "kind": "axis", "id": "landing-yaw", "layer": "landing", "source": { "kind": "axis", "device": "right", "axis": "z" }, "target": { "output": "vjoy", "axis": "z" }, "modifier": { "kind": "curve", "exponent": 1.3, "max": 0.7 } },
		    { "kind": "axis", "id": "gimbal-x", "layer": "gimbals", "source": { "kind": "axis", "device": "right", "axis": "x" }, "target": { "output": "vjoy", "axis": "rx" }, "modifier": { "kind": "ref", "curve": "precision" } },
		    { "kind": "axis", "id": "gimbal-y", "layer": "gimbals", "source": { "kind": "axis", "device": "right", "axis": "y" }, "target": { "output": "vjoy", "axis": "ry" }, "modifier": { "kind": "ref", "curve": "precision" } },
		    { "kind": "axis", "id": "fine-x", "layer": "gimbals-fine", "source": { "kind": "axis", "device": "right", "axis": "x" }, "target": { "output": "vjoy", "axis": "rx" }, "scale": 0.4, "modifier": { "kind": "ref", "curve": "precision" } }
		  ]
		}
		""");

	/// <summary>The same with other parts.</summary>
	/// <param name="name">Also its id, in small letters.</param>
	/// <param name="parts">The inside of the JSON of a profile. Each part takes the place of the one of <see cref="Flight"/>.</param>
	/// <param name="more">Routes that are added, as JSON.</param>
	public static ProfileDocument Change(string name, string parts = "", string more = "")
	{
		var profile = JsonNode.Parse(ProfileJson.Write(Flight))!.AsObject();
		(profile["id"], profile["name"]) = (name.ToLowerInvariant(), name);
		foreach (var (key, value) in JsonNode.Parse($"{{ {parts} }}")!.AsObject().ToArray())
		{
			profile[key] = value?.DeepClone();
		}

		foreach (var route in JsonNode.Parse($"[ {more} ]")!.AsArray())
		{
			profile["routes"]!.AsArray().Add(route!.DeepClone());
		}

		return ProfileJson.Parse(profile.ToJsonString());
	}

	/// <summary>A route of an axis in Main.</summary>
	/// <param name="more">Further properties, each with a comma before it.</param>
	public static string AxisRoute(string id, string device, string axis, string target, string layer = "main", string more = "") =>
		$$"""{ "kind": "axis", "id": "{{id}}", "layer": "{{layer}}", "source": { "kind": "axis", "device": "{{device}}", "axis": "{{axis}}" }, "target": { "output": "vjoy", "axis": "{{target}}" }{{more}} }""";

	/// <summary>The sticks and the pedals of <see cref="Flight"/>, and vJoy.</summary>
	public static DeviceList Connected { get; } = new()
	{
		System = "windows",
		Devices =
		[
			..Flight.Devices!.Values.Select(static (device, number) => device.Identities!["windows"] is var hardware
				? new ConnectedDevice { ProductName = hardware.ProductName!, ProductGuid = hardware.ProductGuid, InstanceGuid = hardware.InstanceGuid, Axes = hardware.Axes, ButtonCount = hardware.ButtonCount, Number = number }
				: throw new InvalidOperationException()),
		],
		Outputs = [new() { DeviceId = 1, Status = OutputSlotStatus.Own, Axes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz, Axis.Slider1, Axis.Slider2], ButtonCount = 128 }],
	};

	/// <summary>The same with this many routes of buttons in Main, and nothing else there.</summary>
	public static ProfileDocument WithButtons(int count) => Flight with
	{
		Id = "buttons",
		Name = "Buttons",
		Routes =
		[
			..Enumerable.Range(0, count).Select(static number => new ButtonRouteDto
			{
				Id = $"b{number}",
				Layer = LayerDto.MainId,
				Source = new DeviceButtonSourceDto { Device = "left", Button = number % 32 + 1 },
				Target = new OutputButtonTargetDto { Output = "vjoy", Button = number % 128 + 1 },
			}),
		],
	};

	/// <summary>The same with other parents of the modes.</summary>
	public static ProfileDocument WithParents(params (string Mode, string Parent)[] parents) => Flight with
	{
		Id = "parents",
		Name = "Parents",
		Layers = [..Flight.Layers!.Value.Select(layer => parents.FirstOrDefault(pair => pair.Mode == layer.Id) is { Parent: { } parent } ? layer with { Base = parent } : layer)],
	};
}

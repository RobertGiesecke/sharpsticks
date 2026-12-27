using SharpSticks.Profiles;

namespace SharpSticks.Tests;

internal static class ProfileTestData
{
	/// <summary>
	/// Stick (id 0) with X, Y, Z and buttons, output 1 with all axes. Each argument is the inside of
	/// the JSON property of the same name.
	/// </summary>
	public static string Json(string routes = "", string layers = "", string layerControls = "", string curves = "") =>
		$$"""
		{
		  "formatVersion": 1,
		  "id": "test",
		  "name": "Test profile",
		  "devices": {
		    "stick": {
		      "name": "Right stick",
		      "identities": {
		        "windows": { "productName": "Stick", "productGuid": "00000001-0000-0000-0000-504944564944" },
		        "linux": { "productName": "Stick", "productGuid": "00000001-0000-0000-0000-504944564944" }
		      }
		    }
		  },
		  "outputs": {
		    "vjoy": { "deviceId": 1, "buttonCount": 16, "axes": ["x", "y", "z", "rx", "ry", "rz"] }
		  },
		  "curves": { {{curves}} },
		  "layers": [ { "id": "main" }{{(layers.Length == 0 ? "" : ", " + layers)}} ],
		  "layerControls": [ {{layerControls}} ],
		  "routes": [ {{routes}} ]
		}
		""";

	public static LoadedProfile Load(string json) => LoadedProfile.FromDocument(ProfileJson.Parse(json));

	public const string ButtonRoute =
		"""
		{ "kind": "button", "id": "fire", "layer": "main",
		  "source": { "kind": "button", "device": "stick", "button": 1 },
		  "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }
		""";

	public static string AxisRoute(string id = "roll", string layer = "main", string source = "x", string target = "x",
		string extra = "") =>
		$$"""
		{ "kind": "axis", "id": "{{id}}", "layer": "{{layer}}",
		  "source": { "kind": "axis", "device": "stick", "axis": "{{source}}" },
		  "target": { "output": "vjoy", "axis": "{{target}}" }{{extra}} }
		""";
}

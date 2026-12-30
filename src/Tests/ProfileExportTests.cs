using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using Words = SharpSticks.ProfileEditor.LibraryText;

namespace SharpSticks.Tests;

/// <summary>A profile that leaves one PC as a file and is imported on another one. Both are temporary folders, and all devices are made up.</summary>
public sealed class ProfileExportTests : IDisposable
{
	private const string Script = @"C:\Users\somebody\scripts\flight.cs";
	private const string StickProduct = "0000aaaa-0000-0000-0000-504944564944";
	private const string PedalProduct = "0000bbbb-0000-0000-0000-504944564944";
	private const string LeverProduct = "0000cccc-0000-0000-0000-504944564944";

	private sealed class Pc(string root) : IDisposable
	{
		public string Folder { get; } = root;
		public PictureFiles Pictures { get; } = new(root);
		public ProfileStore Store { get; } = new(new(root), static () => null);
		public EditorServices Services { get; init; } = new();

		public JsonElement Ask(string type, params (string Name, JsonNode? Value)[] values)
		{
			using var session = new EditorSession(Store, "secret") { Services = Services with { PictureSize = Pictures.SizeOf } };
			session.Handle(EditorHello.Text);
			var request = new JsonObject { ["type"] = type, ["id"] = 2 };
			foreach (var (name, value) in values)
			{
				request[name] = value;
			}

			return JsonElement.Parse(session.Handle(request.ToJsonString()));
		}

		public void SetLibrary(string devices) => File.WriteAllText(Path.Combine(Directory.CreateDirectory(Folder).FullName, DeviceLibrary.FileName), LibraryText(devices));

		public string Library() => File.ReadAllText(Path.Combine(Folder, DeviceLibrary.FileName));

		public JsonElement Export(string profile)
		{
			var reply = Ask("profile.export", ("document", JsonNode.Parse(profile)));
			Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
			return reply;
		}

		/// <summary>What the page does with a file: it sends the pictures first, and names them as the app has them then.</summary>
		public JsonElement Import(byte[] bytes)
		{
			var file = ProfileExport.Read(bytes);
			var names = file.Pictures.Select(picture => (picture.Key, Pictures.Save(picture.Value).Name)).Where(static picture => picture.Name is not null)
				.ToDictionary(static picture => picture.Key, static picture => picture.Name!);
			return Ask("profile.import", ("file", "x.json"), ("text", DevicePictures.Rename(file.Text, names)));
		}

		public LoadedProfile Load(JsonElement reply)
		{
			Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
			return Load(Store.Read(reply.GetProperty("profile").GetString()!)!);
		}

		public LoadedProfile Load(string profile) => LoadedProfile.FromDocument(ProfileJson.Parse(profile), Store.ReadDeviceFile);

		public void Dispose() => Directory.Delete(Folder, recursive: true);
	}

	private readonly Pc _Here = new(Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName);
	private readonly Pc _There = new(Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName);

	public void Dispose()
	{
		_Here.Dispose();
		_There.Dispose();
	}

	private static byte[] WebP(byte fill) => [.."RIFF"u8, 1, 1, 1, 1, .."WEBP"u8, ..Enumerable.Repeat(fill, 500)];
	private static string NameOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes)) + ".webp";
	private static readonly byte[] Photo = WebP(1);
	private static readonly byte[] OtherPhoto = WebP(2);

	private static string LibraryText(string devices) => $$"""{ "formatVersion": 1, "fileKind": "devices", "devices": { {{devices}} } }""";

	private static string Hardware(string name, string product, int instance) =>
		$$"""
		"identities": { "windows": { "productName": "{{name}}", "productGuid": "{{product}}", "instanceGuid": "{{instance:x8}}-0000-0000-0000-000000000000", "axes": ["x", "y", "z"], "buttonCount": 8, "hatCount": 0, "lastSeen": "2026-12-01T10:00:00+00:00" },
		  "linux": { "productName": "{{name}}", "eventPath": "/dev/input/event{{instance}}" } }
		""";

	private static string Picture(byte[] bytes) =>
		$$"""{ "id": "p1", "file": "{{NameOf(bytes)}}", "name": "Front", "width": 40, "height": 30, "zones": [ { "id": "z1", "x": 0.1, "y": 0.1, "width": 0.2, "height": 0.2, "button": 3 } ] }""";

	private static string Stick(string name = "Right stick", string roll = "Roll", string rest = "center", string? picture = null) =>
		$$"""
		{ "name": "{{name}}", {{Hardware("Made up stick", StickProduct, 1)}},
		  "axes": { "x": { "name": "{{roll}}" }, "z": { "neutral": { "kind": "{{rest}}" } } }, "buttons": { "1": { "name": "Trigger" } },
		  "groups": { "hat2": { "kind": "hat", "name": "Hat 2", "parts": { "right": { "button": 4 }, "up": { "button": 3 } } } },
		  "ui": { "order": 1{{(picture is null ? "" : $", \"pictures\": [ {picture} ]")}} } }
		""";

	private static string Library => $$"""
		"stick": {{Stick(picture: Picture(Photo))}},
		"pedals": { "name": "Pedals", {{Hardware("Made up pedals", PedalProduct, 2)}}, "axes": { "z": { "neutral": { "kind": "min" } } } },
		"other": { "name": "Not in the profile" }
		""";

	private const string Lost = """ "lost": { "name": "Lost one", "buttons": { "2": null } }, """;

	/// <summary>It follows the library with two devices, one of them changed. One device is its own, and one is gone from the library.</summary>
	private static string Profile => $$"""
		{ "formatVersion": 1, "id": "p-1", "name": "Com/bat", "deviceFile": "library.devices.json",
		  "origin": { "script": {{JsonValue.Create(Script).ToJsonString()}}, "exportedAt": "2026-12-01T10:00:00+00:00", "os": "windows" },
		  "activation": { "programs": [ "game.exe" ] },
		  "ui": { "importDone": true, "folder": "C:\\Users\\somebody" },
		  "devices": {
		    {{Lost}} "stick": { "buttons": { "1": { "name": "Fire" } } },
		    "lever": { "from": "profile", "name": "Lever", {{Hardware("Made up lever", LeverProduct, 3)}}, "axes": { "x": { "neutral": { "kind": "max" } } } },
		    "pedals": {} },
		  "curves": { "soft": { "kind": "curve", "exponent": 1.8 } },
		  "outputs": { "vjoy": { "deviceId": 1, "buttonCount": 8, "axes": ["x", "y", "z"] } }, "layers": [ { "id": "main" } ],
		  "routes": [
		    { "kind": "button", "id": "fire", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
		    { "kind": "axis", "id": "roll", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "z", "deadzone": 0.1 }, "target": { "output": "vjoy", "axis": "x" }, "modifier": { "kind": "ref", "curve": "soft" } },
		    { "kind": "axis", "id": "brake", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "z" }, "target": { "output": "vjoy", "axis": "y" } },
		    { "kind": "axis", "id": "throttle", "layer": "main", "source": { "kind": "axis", "device": "lever", "axis": "x" }, "target": { "output": "vjoy", "axis": "z" } } ] }
		""";

	/// <summary>A profile with a lost device doesn't run, so this is what it did before: nothing in it uses that one.</summary>
	private LoadedProfile Before => _Here.Load(Profile.Replace(Lost, string.Empty));

	private JsonElement ExportHere()
	{
		_Here.SetLibrary(Library);
		Assert.Equal(NameOf(Photo), _Here.Pictures.Save(Photo).Name);
		return _Here.Export(Profile);
	}

	private static byte[] FileOf(JsonElement export, params byte[][] pictures) => ProfileExport.Write(export.GetProperty("text").GetString()!, pictures.ToDictionary(NameOf));

	private static string Whole(ImmutableSortedDictionary<string, DeviceDto> devices) => ProfileJson.Write(new DeviceFileDocument
	{
		FormatVersion = 1, FileKind = "devices", Devices = devices.ToImmutableSortedDictionary(static device => device.Key, static device => device.Value with
		{
			Identities = device.Value.Identities?.ToImmutableSortedDictionary(static identity => identity.Key, static identity => identity.Value with { LastSeen = null, EventPath = null }),
		}),
	});

	// ---- The same recorded input -----------------------------------------------------------------

	/// <summary>What a profile sends while somebody uses the made-up hardware, always in the same way.</summary>
	private static string Played(LoadedProfile profile)
	{
		using var fakes = new FakeDeviceManager();
		string[] products = [StickProduct, PedalProduct, LeverProduct];
		Axis[] axes = [Axis.X, Axis.Y, Axis.Z];
		var inputs = products.Select((product, index) => fakes.AddInputDevice(product, deviceId: index).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build()).ToArray();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		var ids = profile.Devices.ToDictionary(static device => device.Key, device => Array.IndexOf(products, device.Value.Identities!["windows"].ProductGuid.ToString()));
		var compiled = ProfileCompiler.Compile(profile, ids);
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, InputSynthesizer = new FakeInputSynthesizer(), MainLayer = compiled.MainLayer, Layers = [..compiled.Layers], Routes = [..compiled.Routes],
		});
		var random = new Random(1);
		var sent = new StringBuilder();
		for (var frame = 0; frame < 300; frame++)
		{
			var input = inputs[random.Next(inputs.Length)];
			input.SetAxisValue(axes[random.Next(axes.Length)], random.NextDouble() * 2 - 1);
			input.SetButtonState(random.Next(1, 9), random.Next(2) == 0);
			runtime.ProcessWithDefaultFrameTime();
			sent.Append($"{output.GetAxisValue(Axis.X):R} {output.GetAxisValue(Axis.Y):R} {output.GetAxisValue(Axis.Z):R} {output.GetButtonState(1)}\n");
		}

		// Three of the nine axes do something.
		Assert.InRange(sent.ToString().Split('\n').Distinct().Count(), 50, 300);
		return sent.ToString();
	}

	/// <summary>Without the device that is lost: nothing uses it, and no hardware is known for it.</summary>
	private static LoadedProfile WithoutLost(LoadedProfile profile) => profile with { Document = profile.Document with { Devices = profile.Document.Devices!.Remove("lost") }, Devices = profile.Devices.Remove("lost") };

	// ---- There and back --------------------------------------------------------------------------

	[Fact]
	public void IntoAnEmptyFolder_ItIsTheSameProfile()
	{
		var export = ExportHere();
		Assert.Equal("Com_bat.sharpsticks.json", export.GetProperty("file").GetString());
		Assert.Empty(export.GetProperty("packages").EnumerateArray());
		var picture = Assert.Single(export.GetProperty("pictures").EnumerateArray());
		Assert.Equal((NameOf(Photo), Photo.Length), (picture.GetProperty("file").GetString(), picture.GetProperty("size").GetInt32()));

		var reply = _There.Import(FileOf(export, Photo));

		Assert.Equal((0, 4), (reply.GetProperty("joined").GetProperty("following").GetInt32(), reply.GetProperty("joined").GetProperty("own").GetInt32()));
		var (before, after) = (Before, _There.Load(reply));
		Assert.Null(after.Document.DeviceFile);
		Assert.Equal(Whole(before.Devices), Whole(after.Devices.Remove("lost")));
		Assert.Equal(("Fire", "Lost one", "Hat 2"), (after.Devices["stick"].Buttons!["1"].Name, after.Devices["lost"].Name, after.Devices["stick"].Groups!["hat2"].Name));
		Assert.Equal(Photo, File.ReadAllBytes(_There.Pictures.Find(DevicePictures.Of(after.Devices["stick"])[0].File)!));
		Assert.Equal(Played(before), Played(WithoutLost(after)));
		Assert.Equal([1.8], after.Document.Curves!.Values.Select(static curve => ((CurveDto)curve).Exponent));
		Assert.Equal(["game.exe"], after.Document.Activation!.Programs!.Value);
		Assert.False(File.Exists(Path.Combine(_There.Folder, DeviceLibrary.FileName)));

		// And from there again, which changes nothing anymore.
		var again = _There.Export(_There.Store.Read(reply.GetProperty("profile").GetString()!)!).GetProperty("text").GetString()!;
		Assert.Equal(WithoutId(export.GetProperty("text").GetString()!), WithoutId(again));

		static string WithoutId(string text) => ProfileJson.Write(ProfileJson.Parse(text) with { Id = string.Empty });
	}

	[Fact]
	public void WhereTheLibraryHasTheDeviceOtherwise_ItFollows_AndDoesTheSame()
	{
		// The same stick with another id, other names, another rest position and another picture. The pedals are only the same model.
		_There.SetLibrary($$"""
			"rightHand": {{Stick("My stick", "Bank", "max", Picture(OtherPhoto))}},
			"stick": { "name": "Something else", {{Hardware("Something else", "0000dddd-0000-0000-0000-504944564944", 9)}} },
			"pedals": { "name": "My pedals", {{Hardware("Made up pedals", PedalProduct, 7)}}, "axes": { "z": { "neutral": { "kind": "max" } } } }
			""");
		var library = _There.Library();

		var reply = _There.Import(FileOf(ExportHere(), Photo));

		Assert.Equal((1, 3), (reply.GetProperty("joined").GetProperty("following").GetInt32(), reply.GetProperty("joined").GetProperty("own").GetInt32()));
		Assert.Equal(library, _There.Library());
		var (before, after) = (Before, _There.Load(reply));
		Assert.Equal(Whole(before.Devices.Clear().Add("stick", before.Devices["stick"])), Whole(after.Devices.Clear().Add("stick", after.Devices["rightHand"])));
		Assert.Equal(Played(before), Played(WithoutLost(after)));

		var own = after.Document.Devices!;
		var known = _There.Store.ReadDeviceFile(DeviceLibrary.FileName).Devices;
		Assert.True(DeviceLibrary.Follows(known, own, "rightHand"));
		Assert.All(own.Where(static entry => entry.Key != "rightHand"), static entry => Assert.Equal(DeviceOrigin.Profile, entry.Value.From));
		Assert.Equal(["axes.x.name", "axes.z.neutral", "buttons.1", "name", "ui.pictures.p1"],
			DeviceLibrary.Differences(known, own, "rightHand").Select(static difference => difference.Thing));
	}

	/// <summary>The library of the other PC knows more of the stick, and where two of its axes rest that the profile says nothing about.</summary>
	private ImmutableSortedDictionary<string, DeviceDto> ImportWhereMoreIsKnown(string profile, out LoadedProfile before, out LoadedProfile after)
	{
		var library = Library.Replace(""" "z": { "neutral": { "kind": "center" } }""", """ "z": {}""");
		Assert.NotEqual(Library, library);
		_Here.SetLibrary(library);
		before = _Here.Load(profile.Replace(Lost, string.Empty));
		_There.SetLibrary(Library
			.Replace(""" "z": { "neutral": { "kind": "center" } }""", """ "y": { "name": "Pitch", "neutral": { "kind": "min" } }, "z": { "neutral": { "kind": "min" } }""")
			.Replace(""" "1": { "name": "Trigger" }""", """ "1": { "name": "Trigger" }, "5": { "name": "Pinky" }""")
			.Replace(""" "groups": {""", """ "groups": { "wheel": { "kind": "wheel", "name": "Wheel", "parts": { "up": { "button": 6 }, "down": { "button": 7 } } },"""));
		var known = _There.Library();
		_Here.Pictures.Save(Photo);
		_There.Pictures.Save(Photo);
		var text = _Here.Export(profile).GetProperty("text").GetString()!;
		var document = ProfileJson.Parse(text);
		var stick = document.Devices!["stick"];
		// The profile was exported before anybody had added a picture.
		text = ProfileJson.Write(document with { Devices = document.Devices.SetItem("stick", DevicePictures.With(stick, [])) });
		after = _There.Load(_There.Import(ProfileExport.Write(text, new Dictionary<string, byte[]>())));
		Assert.Equal(known, _There.Library());
		return _There.Store.ReadDeviceFile(DeviceLibrary.FileName).Devices!;
	}

	[Fact]
	public void WhatTheProfileLacks_ComesFromTheLibrary_WithoutALine()
	{
		var library = ImportWhereMoreIsKnown(Profile, out var before, out var after);

		var stick = after.Devices["stick"];
		Assert.Equal(("Pitch", "Pinky", "Fire"), (stick.Axes!["y"].Name, stick.Buttons!["5"].Name, stick.Buttons["1"].Name));
		Assert.Equal(["hat2", "wheel"], stick.Groups!.Keys);
		Assert.Single(Assert.Single(DevicePictures.Of(stick)).Zones);
		Assert.DoesNotContain(DeviceLibrary.Differences(library, after.Document.Devices, "stick"), static difference => difference.Thing is not ("buttons.1" or "axes.z.neutral"));
		Assert.Equal(Played(before), Played(WithoutLost(after)));
	}

	[Fact]
	public void ARestingPositionThatNothingReads_ComesFromTheLibrary()
	{
		var library = ImportWhereMoreIsKnown(Profile, out _, out var after);

		Assert.Equal(NeutralKind.Min, after.Devices["stick"].Axes!["y"].Neutral!.Kind);
		Assert.DoesNotContain(DeviceLibrary.Differences(library, after.Document.Devices, "stick"), static difference => difference.Thing == "axes.y.neutral");
	}

	/// <summary>A route reads one axis, and a lever in a shared modifier the other one.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ARestingPositionThatChangesARoute_StaysNotSet_AndIsListed(bool isShared)
	{
		var profile = !isShared ? Profile : Profile.Replace(""" "soft": { "kind": "curve", "exponent": 1.8 }""",
			""" "soft": { "kind": "blended", "normal": { "kind": "curve", "exponent": 1.8 }, "precision": { "kind": "curve", "max": 0.3 }, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "y" } } ] }""");
		var library = ImportWhereMoreIsKnown(profile, out var before, out var after);

		Assert.Equal(Played(before), Played(WithoutLost(after)));
		var own = after.Document.Devices!;
		var differences = DeviceLibrary.Differences(library, own, "stick");
		Assert.Equal(isShared ? ["axes.y.neutral", "axes.z.neutral", "buttons.1"] : ["axes.z.neutral", "buttons.1"], differences.Select(static difference => difference.Thing));
		var rest = differences.Single(static difference => difference.Thing == "axes.z.neutral");
		Assert.Equal(("Z rests at", ("low end", "not set")), (Words.Title(after.Document with { Devices = after.Devices }, rest), Words.Values(after.Document with { Devices = after.Devices }, rest)));

		// "Drop"
		Assert.Equal(NeutralKind.Min, DeviceLibrary.Whole(library, DeviceLibrary.Drop(library, own, "stick", rest.Thing))["stick"].Axes!["z"].Neutral!.Kind);
	}

	[Fact]
	public void WhereTheDevicesAreTheSame_NothingIsItsOwn()
	{
		_There.SetLibrary(Library);

		var reply = _There.Import(FileOf(ExportHere(), Photo));

		var own = _There.Load(reply).Document.Devices!;
		Assert.Equal((2, 2), (reply.GetProperty("joined").GetProperty("following").GetInt32(), reply.GetProperty("joined").GetProperty("own").GetInt32()));
		Assert.Equal(["buttons.1"], DeviceLibrary.Differences(_There.Store.ReadDeviceFile(DeviceLibrary.FileName).Devices, own).Select(static difference => difference.Thing));
	}

	/// <summary>The device file that the profiles of that PC follow has a name of its own.</summary>
	[Fact]
	public void TheLibraryOfTheOtherPc_IsFoundUnderAnyName()
	{
		File.WriteAllText(Path.Combine(_There.Folder, "My devices.devices.json"), LibraryText(Library));

		var reply = _There.Import(FileOf(ExportHere(), Photo));

		Assert.Equal((2, 2), (reply.GetProperty("joined").GetProperty("following").GetInt32(), reply.GetProperty("joined").GetProperty("own").GetInt32()));
		Assert.Equal("My devices.devices.json", _There.Load(reply).Document.DeviceFile);
		Assert.False(File.Exists(Path.Combine(_There.Folder, DeviceLibrary.FileName)));
	}

	[Fact]
	public void WithoutPictures_TheirZonesStay_AndAPictureThatIsHereIsUsed()
	{
		_There.SetLibrary(Library);
		var file = FileOf(ExportHere());

		// An app from before can read this one.
		Assert.Equal("Com/bat", ProfileJson.Parse(Encoding.UTF8.GetString(file)).Name);
		var after = _There.Load(_There.Import(file));
		var picture = DevicePictures.Of(after.Devices["stick"])[0];
		Assert.Equal((NameOf(Photo), 1), (picture.File, picture.Zones.Length));
		Assert.Null(after.Document.Devices!["stick"].Removed);
		Assert.Null(_There.Pictures.Find(picture.File));

		_There.Pictures.Save(Photo);
		Assert.NotNull(_There.Pictures.Find(picture.File));
	}

	[Fact]
	public void WhenTheLibraryCannotBeRead_ItIsStillImported_AndNotExportedWithoutItsDevices()
	{
		var file = FileOf(ExportHere());
		File.WriteAllText(Path.Combine(_There.Folder, DeviceLibrary.FileName), "{");

		Assert.Null(_There.Load(_There.Import(file)).Document.DeviceFile);
		Assert.Equal("{", _There.Library());
		Assert.Equal("The device library can’t be read, so devices would be missing in the file.",
			_There.Ask("profile.export", ("document", JsonNode.Parse(Profile))).GetProperty("message").GetString());
	}

	[Fact]
	public void AnAppFromBefore_RefusesAFileWithPictures_AndNamesThem()
	{
		_Here.SetLibrary(Library);

		// It gave the whole file to profile.import, which reads it as it still does.
		var refused = _There.Ask("profile.import", ("text", Encoding.UTF8.GetString(FileOf(ExportHere(), Photo))));

		Assert.Equal("It has something at pictures that this version doesn’t understand.", refused.GetProperty("message").GetString());
	}

	[Fact]
	public void ATypeThatIsNotHere_KeepsTheIdThatItsSettingsMayName()
	{
		_There.SetLibrary($"\"rightHand\": {Stick()}");
		_Here.SetLibrary(Library);
		var profile = Profile.Replace("{ \"kind\": \"ref\", \"curve\": \"soft\" }", "{ \"kind\": \"custom\", \"type\": \"Shake\", \"values\": { \"of\": \"stick\" } }");

		var reply = _There.Import(FileOf(_Here.Export(profile)));

		Assert.Equal(0, reply.GetProperty("joined").GetProperty("following").GetInt32());
		Assert.Contains("stick", _There.Load(reply).Devices.Keys);
	}

	// ---- What is in the file ---------------------------------------------------------------------

	[Fact]
	public void NothingInTheFileIsAboutThisPc()
	{
		var text = Encoding.UTF8.GetString(FileOf(ExportHere(), Photo));

		foreach (var place in (string[])["somebody", "flight.cs", "/dev/input", "lastSeen", "importDone", "deviceFile", "\"from\"", Environment.UserName, Path.GetFileName(_Here.Folder)])
		{
			Assert.DoesNotContain(place, text, StringComparison.OrdinalIgnoreCase);
		}
	}

	[Fact]
	public void AFileWithPictures_IsNoStoredProfile()
	{
		var file = Encoding.UTF8.GetString(FileOf(ExportHere(), Photo));

		var problem = Assert.Single(Assert.Throws<ProfileException>(() => ProfileJson.Parse(file)).Problems);
		Assert.Equal(("format.json", "pictures"), (problem.Code, problem.Path));
		Assert.Contains("Import it in the editor", problem.Message);
	}

	[Fact]
	public void PicturesOfAStranger_AreNamedByWhatTheyAre()
	{
		// It says that the other photo is this one, brings one that nobody names, a path, and something that is no picture.
		var text = FileOf(ExportHere())[..^3];
		var (claimed, unnamed) = (NameOf(Photo), NameOf(WebP(3)));
		byte[] With(string pictures) => [..text, ..Encoding.UTF8.GetBytes($", \"pictures\": {pictures} }}")];
		var file = ProfileExport.Read(With($$"""{ "{{claimed}}": "{{Convert.ToBase64String(OtherPhoto)}}", "{{unnamed}}": "{{Convert.ToBase64String(WebP(3))}}", "../../evil.webp": "AAAA" }"""));
		Assert.Equal([claimed], file.Pictures.Keys);

		var after = _There.Load(_There.Import(With($$"""{ "{{claimed}}": "{{Convert.ToBase64String(OtherPhoto)}}" }""")));
		Assert.Equal(NameOf(OtherPhoto), DevicePictures.Of(after.Devices["stick"])[0].File);
		Assert.Equal([NameOf(OtherPhoto)], Directory.GetFiles(Path.Combine(_There.Folder, "pictures")).Select(Path.GetFileName));

		// No picture, too large, no Base64: it is imported without it.
		foreach (var bad in (string[])["\"" + Convert.ToBase64String("<svg/>"u8) + "\"", "\"" + Convert.ToBase64String(new byte[DevicePictures.MaxBytes + 5]) + "\"", "\"%\"", "5"])
		{
			Assert.Equal(claimed, DevicePictures.Of(_There.Load(_There.Import(With($$"""{ "{{claimed}}": {{bad}} }"""))).Devices["stick"])[0].File);
		}

		Assert.Single(Directory.GetFiles(Path.Combine(_There.Folder, "pictures")));
	}

	[Theory]
	[InlineData("")]
	[InlineData("{")]
	[InlineData("[]")]
	[InlineData("""{ "pictures": {} }""")]
	[InlineData("""{ "formatVersion": 1, "id": "a", "pictures": [] }""")]
	[InlineData("""{ "formatVersion": 1, "id": "a", "layers": [ { "id": "main" } ], "routes": [ { "id": "b", "layer": "main" } ] }""")]
	public void WhatIsNoProfile_IsRefused(string text)
	{
		Assert.Equal("error", _There.Import(Encoding.UTF8.GetBytes(text)).GetProperty("type").GetString());
		Assert.Empty(_There.Store.List());
	}

	[Fact]
	public void AFileOfAnotherEditor_IsReadWithItsMark()
	{
		_Here.SetLibrary(Library);
		var text = _Here.Export(Profile).GetProperty("text").GetString()!;
		foreach (var encoding in (Encoding[])[Encoding.UTF8, Encoding.Unicode])
		{
			Assert.Equal("Com/bat", _There.Load(_There.Import([..encoding.Preamble, ..encoding.GetBytes(text)])).Document.Name);
			Directory.Delete(_There.Folder, recursive: true);
			Directory.CreateDirectory(_There.Folder);
		}
	}

	// ---- Packages --------------------------------------------------------------------------------

	private const string Uses = """{ "kind": "custom", "type": "Shake", "package": "My.Extension", "values": {} }""";

	private (string[] OnlyHere, PackageDto[] InFile) Packages(string entries, string extensions)
	{
		var state = Path.Combine(_Here.Folder, "builds.txt");
		File.WriteAllText(state, $$"""{ "state": "ok", "errors": [], "packagesToAgree": [], "kinds": [], "extensions": { {{extensions}} } }""");
		using var builds = new SimulatedBuilds(state, new CustomCode(Path.Combine(_Here.Folder, "custom"), "1.0.0", static () => [], static (_, _) => { }));
		using var here = new Pc(Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName) { Services = new() { Builds = builds, Feed = builds, PackageFolder = builds.FolderOf } };
		here.SetLibrary(Library);
		var profile = Profile.Replace("{ \"kind\": \"ref\", \"curve\": \"soft\" }", Uses).Replace("\"curves\":", $"\"packages\": [ {entries} ], \"curves\":");
		var export = here.Export(profile);
		return ([..export.GetProperty("packages").EnumerateArray().Select(static package => $"{package.GetProperty("package")} {package.GetProperty("version")}".TrimEnd())],
			[..ProfileJson.Parse(export.GetProperty("text").GetString()!).Packages.OrEmpty()]);
	}

	[Theory]
	[InlineData("1.0.2", """ "online": [] """, true)]
	[InlineData("1.0.2", """ "online": [ { "package": "My.Extension", "versions": [ "1.0.1" ] } ] """, true)]
	[InlineData("1.0.2", """ "online": [ { "package": "My.Extension", "versions": [ "1.0.2" ] } ] """, false)]
	[InlineData("1.0.2", """ "online": [ { "package": "My.Extension", "versions": [ "1.0.2" ] } ], "offline": true """, true)]
	[InlineData("1.0.2-debug.3", """ "online": [ { "package": "My.Extension", "versions": [ "1.0.2-debug.3" ] } ] """, true)]
	public void APackageFromAFolder_IsNamed_UnlessNuGetHasIt(string version, string online, bool isOnlyHere)
	{
		var (onlyHere, inFile) = Packages($$"""{ "id": "My.Extension", "follow": true, "version": "{{version}}" }""", $$""" "packages": [ { "package": "My.Extension", "version": "{{version}}" } ], {{online}} """);

		Assert.Equal(isOnlyHere ? [$"My.Extension {version}"] : [], onlyHere);
		Assert.Equal([new PackageDto { Id = "My.Extension", Version = version }], inFile);
	}

	[Fact]
	public void APackageForAllProfiles_GoesAlongIfThisOneUsesIt()
	{
		var (onlyHere, inFile) = Packages("", """
			"packages": [ { "package": "My.Extension", "version": "1.0.2" }, { "package": "Unused.One", "version": "1.0.0" } ],
			"global": [ { "package": "My.Extension", "version": "1.0.2" }, { "package": "Unused.One", "version": "1.0.0" } ]
			""");

		Assert.Equal(["My.Extension 1.0.2"], onlyHere);
		Assert.Equal([new PackageDto { Id = "My.Extension", Version = "1.0.2" }], inFile);
	}

	[Fact]
	public void CodeThatWasNeverBuilt_HasNoPackageToPassOn() =>
		Assert.Equal(["My.Extension"], Packages($$"""{ "id": "My.Extension", "follow": true, "version": "{{PackageDto.NothingBuilt}}" }""", """ "packages": [] """).OnlyHere);
}

using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Testing;

namespace SharpSticks.Tests;

public sealed class DeviceListTests
{
	private static readonly Guid StickProduct = ProductGuidEncoder.Encode(0x3344, 0x40CB);
	private static readonly Guid PedalsProduct = ProductGuidEncoder.Encode(0x3344, 0x01F8);
	private static readonly Guid First = new("11111111-0000-0000-0000-000000000000");
	private static readonly Guid Second = new("22222222-0000-0000-0000-000000000000");

	private static DeviceDto Device(Guid product, Guid? instance = null, string system = DeviceMatching.Windows) => new()
	{
		Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(system,
			new() { ProductName = "Stick", ProductGuid = product, InstanceGuid = instance }),
	};

	private static ImmutableSortedDictionary<string, DeviceDto> Devices(params ReadOnlySpan<(string Alias, DeviceDto Device)> devices)
	{
		var result = ImmutableSortedDictionary.CreateBuilder<string, DeviceDto>();
		foreach (var (alias, device) in devices)
		{
			result.Add(alias, device);
		}

		return result.ToImmutable();
	}

	private static DeviceList Connected(params (Guid Product, Guid Instance)[] devices)
	{
		using var manager = new FakeDeviceManager();
		foreach (var (product, instance) in devices)
		{
			manager.AddInputDevice("Stick").AddAxis(Axis.X).AddAxis(Axis.Slider1).AddButtons(12)
				.WithProductGuid(product).WithInstanceGuid(instance).Build();
		}

		return DeviceList.From(DeviceMatching.Windows,
			[
				..manager.InputDevices.Select(static device =>
					new AvailableInputDevice(device.DeviceId, device.Name, device.ProductGuid, device.PhysicalAxes, device.Capabilities.NumButtons)
					{
						InstanceGuid = device.InstanceGuid,
					}),
			],
			[new(1, [Axis.X, Axis.Rz], 128, VirtualOutputProducts.VJoyProductGuid, "vJoy Device"), new(3, [], 8, Guid.Empty, "")],
			statusOf: null);
	}

	private static DeviceMatch Of(ImmutableArray<DeviceMatch> matches, string alias) => Assert.Single(matches, match => match.Alias == alias);

	private static string? FoundBy(ImmutableSortedDictionary<string, DeviceDto> devices, DeviceList? list, string alias = "a", bool isStoredAnew = true) =>
		ProfileEditor.FoundBy.Text(Of(DeviceMatch.Find(devices, list), alias), devices[alias].Identities?.GetValueOrDefault(DeviceMatching.Windows), "Linux", isStoredAnew);

	private static ProfileDocument Detected(ProfileDocument document, DeviceList? connected, params (Axis, double?)[] values) =>
		ProfileEditor.DevicesEdits.SetDetected(document, connected, "a", values);

	[Fact]
	public void SetDetected_GivesEachAxisTheRangeThatFitsWhereItIs()
	{
		var document = new ProfileDocument { FormatVersion = 1, Id = "p", Name = "P", Devices = Devices(("a", Device(StickProduct, First))) };
		var axes = Detected(document, Connected((StickProduct, First)), (Axis.X, 0.02), (Axis.Y, 0.5), (Axis.Z, null), (Axis.Slider1, -1.0), (Axis.Slider2, 1.0)).Devices!["a"];
		Assert.Equal([NeutralKind.Center, null, null, NeutralKind.Min, NeutralKind.Max],
			new[] { Axis.X, Axis.Y, Axis.Z, Axis.Slider1, Axis.Slider2 }.Select(axis => ProfileEditor.DevicesEdits.Neutral(axes, axis)?.Kind));
	}

	[Fact]
	public void SetDetected_SavesNoGuess_ForADeviceThatIsNotThere()
	{
		var document = new ProfileDocument { FormatVersion = 1, Id = "p", Name = "P", Devices = Devices(("a", Device(StickProduct, First))) };
		Assert.Same(document, Detected(document, Connected((PedalsProduct, First)), (Axis.X, 0.0)));
		// Two connected devices could be it, so nobody knows whose values these are.
		Assert.Same(document, Detected(document, Connected((StickProduct, First), (StickProduct, First)), (Axis.X, 0.0)));
		// It is there, but was read never, or has just been unplugged.
		Assert.Same(document, Detected(document, Connected((StickProduct, First)), (Axis.X, null)));
	}

	[Fact]
	public void FoundBy_TheInstance_NamesWhatWasCompared()
	{
		Assert.Equal("Instance ID and product ID", FoundBy(Devices(("a", Device(StickProduct, First))), Connected((StickProduct, First), (StickProduct, Second))));
		Assert.Equal("Instance ID and product ID, but two connected devices have both", FoundBy(Devices(("a", Device(StickProduct, First))), Connected((StickProduct, First), (StickProduct, First))));
	}

	[Fact]
	public void FoundBy_TheFormerInstance_SaysThatTheNewOneIsStored()
	{
		var connected = Connected((StickProduct, Second));
		var list = connected with { Devices = [connected.Devices!.Value[0] with { FormerInstanceGuid = First }] };
		var devices = Devices(("a", Device(StickProduct, First)));
		Assert.Equal(DeviceMatchBy.FormerInstance, Of(DeviceMatch.Find(devices, list), "a").By);
		Assert.Equal("Its former instance ID and product ID. The next save stores the new one.", FoundBy(devices, list));
		// The devices of a shared file aren't written with the profile.
		Assert.Equal("Its former instance ID and product ID.", FoundBy(devices, list, isStoredAnew: false));
	}

	[Fact]
	public void FoundBy_TheProductAlone_SaysWhyThatIsEnoughOrNot()
	{
		var unknown = new Guid("33333333-0000-0000-0000-000000000000");
		var one = Connected((StickProduct, First));
		var two = Connected((StickProduct, First), (StickProduct, Second));
		Assert.Equal("Product ID, the only one connected. No connected device has the saved instance ID.", FoundBy(Devices(("a", Device(StickProduct, unknown))), one));
		Assert.Equal("Product ID, the only one connected. The profile has no instance ID of it.", FoundBy(Devices(("a", Device(StickProduct))), one));
		Assert.Equal("Product ID, the only one connected. The profile knows it from Linux only, and instance IDs are different there.",
			FoundBy(Devices(("a", Device(StickProduct, First, DeviceMatching.Linux))), one));
		Assert.Equal("Product ID, the only one left: the others were found by their instance ID. No connected device has the saved instance ID.",
			FoundBy(Devices(("a", Device(StickProduct, unknown)), ("b", Device(StickProduct, First))), two));
		Assert.Equal("Product ID matches two connected devices. No connected device has the saved instance ID.", FoundBy(Devices(("a", Device(StickProduct, unknown))), two));
		Assert.Equal("Product ID matches one connected device, but two devices of the profile look for it. The profile has no instance ID of it.",
			FoundBy(Devices(("a", Device(StickProduct)), ("b", Device(StickProduct))), one));
	}

	[Fact]
	public void FoundBy_TheName_WhereThereIsNoProductId()
	{
		var connected = Connected((StickProduct, First));
		var list = connected with { Devices = [connected.Devices!.Value[0] with { ProductGuid = null, InstanceGuid = null }] };
		var devices = Devices(("a", new() { Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(DeviceMatching.Windows, new() { ProductName = "Stick" }) }));
		Assert.Equal("Product name, the only one connected. The profile has no instance ID of it.", FoundBy(devices, list));
	}

	private static DeviceDto Named(string name = "Stick") => new()
	{
		Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(DeviceMatching.Windows, new() { ProductName = name }),
	};

	[Fact]
	public void ANameAlone_FindsTheOnlyDeviceThatIsCalledSo()
	{
		var match = Of(DeviceMatch.Find(Devices(("a", Named())), Connected((StickProduct, First))), "a");
		Assert.Equal((DeviceMatchKind.Product, false, First), (match.Match, match.Ambiguous, match.Current!.InstanceGuid));
		Assert.Equal("Product name, the only one connected. The profile has no instance ID of it.", FoundBy(Devices(("a", Named())), Connected((StickProduct, First))));
		Assert.Equal("Looked for its product name. No connected device has it.", FoundBy(Devices(("a", Named("Pad"))), Connected((StickProduct, First))));
	}

	[Fact]
	public void ANameAlone_ThatFitsMoreThanOne_IsUnclearAndNotGuessed()
	{
		var two = Connected((StickProduct, First), (PedalsProduct, Second));
		var match = Of(DeviceMatch.Find(Devices(("a", Named())), two), "a");
		Assert.Equal((DeviceMatchKind.Missing, true, null), (match.Match, match.Ambiguous, match.Current));
		Assert.Equal("Product name matches two connected devices. The profile has no instance ID of it.", FoundBy(Devices(("a", Named())), two));
		// Both are still there to be chosen.
		Assert.Equal(2, DeviceMatch.Find(Devices(("a", Named())), two).Count(static other => other.Alias is null));

		Assert.Equal("Product name matches one connected device, but two devices of the profile look for it. The profile has no instance ID of it.",
			FoundBy(Devices(("a", Named()), ("b", Named())), Connected((StickProduct, First))));
		Assert.Equal("Product name matches one connected device, but other devices of the profile were found there. The profile has no instance ID of it.",
			FoundBy(Devices(("a", Named()), ("b", Device(StickProduct, First))), Connected((StickProduct, First))));
	}

	[Fact]
	public void NotFound_SaysWhatWasLookedFor()
	{
		var pedals = Connected((PedalsProduct, First));
		Assert.Equal("Looked for its instance ID and product ID, then the product ID alone. No connected device has that product ID.", FoundBy(Devices(("a", Device(StickProduct, First))), pedals));
		Assert.Equal("Looked for its product ID. No connected device has it.", FoundBy(Devices(("a", Device(StickProduct))), pedals));
		Assert.Equal("Product ID matches one connected device, but other devices of the profile were found there. No connected device has the saved instance ID.",
			FoundBy(Devices(("a", Device(StickProduct, Second)), ("b", Device(StickProduct, First))), Connected((StickProduct, First))));
		// Nothing assigned, and nobody knows what is connected.
		Assert.Null(FoundBy(Devices(("a", new DeviceDto())), pedals));
		Assert.Null(FoundBy(Devices(("a", Device(StickProduct, First))), null));
	}

	/// <summary>Such as the triggers of an Xbox controller. Only the axes that the device has.</summary>
	[Fact]
	public void NamesOfAxes_GoWithTheDevice_IntoTheProfile()
	{
		var list = DeviceList.Parse(DeviceList.From(DeviceMatching.Windows,
			[
				new(0, "Controller", StickProduct, [Axis.X, Axis.Slider1, Axis.Slider2], 10)
				{
					InstanceGuid = First,
					AxisNames = ImmutableDictionary.CreateRange([KeyValuePair.Create(Axis.Slider1, "Left trigger"), KeyValuePair.Create(Axis.Z, "Both triggers")]),
				},
			], [], statusOf: null).ToJson());
		var device = Assert.Single(list.Devices!.Value);
		Assert.Equal(["slider1: Left trigger"], device.AxisNames!.Select(static axis => $"{axis.Key}: {axis.Value}"));
		Assert.Equal("X, Left\u00a0trigger, Slider\u00a02", DevicesModel.AxisNames(device.Axes!.Value, device.AxisNames));

		var added = DevicesEdits.AddInput(new() { FormatVersion = ProfileDocument.CurrentFormatVersion, Id = "test", Name = "Test" }, DeviceMatching.Windows, "pad", "Pad", device);
		Assert.Equal(["slider1: Left trigger"], added.Devices!["pad"].Axes!.Select(static axis => $"{axis.Key}: {axis.Value.Name}"));
		Assert.Null(DevicesEdits.AddInput(new() { FormatVersion = ProfileDocument.CurrentFormatVersion, Id = "test", Name = "Test" }, DeviceMatching.Windows, "stick", "Stick", Connected((StickProduct, First)).Devices!.Value[0]).Devices!["stick"].Axes);
	}

	[Fact]
	public void TheListSurvivesTheWayThroughTheChildProcess()
	{
		var list = Connected((StickProduct, First), (VirtualOutputProducts.VJoyProductGuid, Guid.Empty));

		var read = DeviceList.Parse(list.ToJson());

		Assert.Equal(DeviceMatching.Windows, read.System);
		var devices = read.Devices!.Value;
		Assert.Equal(2, devices.Length);
		Assert.Equal(StickProduct, devices[0].ProductGuid);
		Assert.Equal(First, devices[0].InstanceGuid);
		Assert.Equal([Axis.X, Axis.Slider1], devices[0].Axes!.Value);
		Assert.Equal(12, devices[0].ButtonCount);
		Assert.False(devices[0].VirtualOutput);
		Assert.True(devices[1].VirtualOutput);
		Assert.Null(devices[1].InstanceGuid);
		Assert.Equal(1, devices[1].Number);
		Assert.Equal([1u, 3u], read.Outputs!.Value.Select(static slot => slot.DeviceId));
		Assert.Equal([Axis.X, Axis.Rz], read.Outputs.Value[0].Axes!.Value);
	}

	[Fact]
	public void TheStatusIsUnknownUnlessTheDriverIsAsked()
	{
		var unasked = Connected();
		Assert.All(unasked.Outputs!.Value, static slot => Assert.Equal(OutputSlotStatus.Unknown, slot.Status));

		var asked = DeviceList.From(DeviceMatching.Windows, [], [new(2, [], 8, Guid.Empty, "")], static _ => OutputSlotStatus.Busy);
		Assert.Equal(OutputSlotStatus.Busy, Assert.Single(asked.Outputs!.Value).Status);

		var own = unasked.WithOwn(new HashSet<uint> { 3 });
		Assert.Equal([OutputSlotStatus.Unknown, OutputSlotStatus.Own], own.Outputs!.Value.Select(static slot => slot.Status));
	}

	[Theory]
	[InlineData("")]
	[InlineData("null")]
	[InlineData("{}")]
	[InlineData("""{ "system": "windows", "outputs": [ { "deviceId": 1, "status": "asleep" } ] }""")]
	public void OtherTextIsNoList(string text) => Assert.ThrowsAny<JsonException>(() => DeviceList.Parse(text));

	[Fact]
	public void ADeviceIsFoundExactly_ByProduct_OrNotAtAll()
	{
		var devices = Devices(("left", Device(StickProduct, First)), ("pedals", Device(PedalsProduct, First)), ("throttle", new()));
		var list = Connected((PedalsProduct, Second), (StickProduct, First), (Guid.Empty, Second));

		var matches = DeviceMatch.Find(devices, list);

		Assert.Equal(DeviceMatchKind.Exact, Of(matches, "left").Match);
		Assert.Equal(DeviceMatchKind.Product, Of(matches, "pedals").Match);
		Assert.False(Of(matches, "pedals").Ambiguous);
		Assert.Equal(Second, Of(matches, "pedals").Current!.InstanceGuid);
		Assert.Equal(DeviceMatchKind.Missing, Of(matches, "throttle").Match);
		Assert.Null(Of(matches, "throttle").Current);
		Assert.Equal(2, Assert.Single(matches, static match => match.Alias is null).Current!.Number);
	}

	[Fact]
	public void TwoOfTheSameModel_AreAGuessOnlyIfNeitherIsTheKnownOne()
	{
		var unknown = Guid.NewGuid();
		var list = Connected((StickProduct, First), (StickProduct, Second));

		var known = DeviceMatch.Find(Devices(("a", Device(StickProduct, First)), ("b", Device(StickProduct, unknown))), list);
		Assert.Equal(DeviceMatchKind.Exact, Of(known, "a").Match);
		Assert.Equal(Second, Of(known, "b").Current!.InstanceGuid);
		Assert.False(Of(known, "b").Ambiguous);

		var guessed = DeviceMatch.Find(Devices(("b", Device(StickProduct, unknown))), list);
		Assert.True(Of(guessed, "b").Ambiguous);

		var both = DeviceMatch.Find(Devices(("a", Device(StickProduct, unknown)), ("b", Device(StickProduct))), Connected((StickProduct, First)));
		Assert.True(Of(both, "a").Ambiguous);
		Assert.Equal(DeviceMatchKind.Missing, Of(both, "b").Match);
	}

	[Fact]
	public void AnotherSystemsEntryFindsTheSameModel()
	{
		var matches = DeviceMatch.Find(Devices(("left", Device(StickProduct, First, DeviceMatching.Linux))), Connected((StickProduct, First)));

		// The instance id of another system says nothing, even if it happens to be the same.
		Assert.Equal(DeviceMatchKind.Product, Of(matches, "left").Match);
	}

	[Fact]
	public void WithoutAList_NothingIsClaimed()
	{
		var match = Assert.Single(DeviceMatch.Find(Devices(("left", Device(StickProduct, First))), null));
		Assert.Null(match.Match);
		Assert.Null(match.Current);
	}

	[Fact]
	public async Task TheSourceReadsOnceForEveryoneWhoAsksMeanwhile()
	{
		var time = new ManualTime();
		var reads = 0;
		var result = new TaskCompletionSource<DeviceList>();
		var source = new CachedDeviceSource(() =>
		{
			Interlocked.Increment(ref reads);
			return result.Task;
		}, TimeSpan.FromSeconds(2), time);

		var first = source.ReadAsync();
		Assert.Same(first, source.ReadAsync());
		result.SetResult(Connected());
		await first;
		Assert.Same(first, source.ReadAsync());

		time.Now += TimeSpan.FromSeconds(3);
		await source.ReadAsync();
		Assert.Equal(2, reads);
	}

	private sealed class ManualTime : TimeProvider
	{
		public TimeSpan Now { get; set; } = TimeSpan.FromHours(1);
		public override long TimestampFrequency => TimeSpan.TicksPerSecond;
		public override long GetTimestamp() => Now.Ticks;
	}
}

public sealed class DeviceRequestTests
{
	private static readonly string Hello = EditorHello.Text;
	private const string Get = """{ "type": "devices.get", "id": 2, "profile": "test" }""";

	private const string Child =
		"""
		{ "system": "windows",
		  "devices": [
		    { "productName": "Stick", "productGuid": "00000001-0000-0000-0000-504944564944", "axes": ["x"], "buttonCount": 4, "number": 0 },
		    { "productName": "Gamepad", "productGuid": "00000002-0000-0000-0000-504944564944", "number": 1 } ],
		  "outputs": [ { "deviceId": 2, "status": "free", "axes": ["x", "y"], "buttonCount": 8 } ] }
		""";

	private sealed class Store : IProfileStore
	{
		public Dictionary<string, string> Files { get; } = new() { ["test"] = ProfileTestData.Json(ProfileTestData.ButtonRoute) };
		public Dictionary<string, DeviceFileDocument> DeviceFiles { get; } = [];

		public ImmutableArray<StoredProfile> List() =>
			[..Files.Keys.Select(static id => new StoredProfile { Id = id, Name = $"Profile {id}", File = id + ".json" })];

		public string? Read(string profileId) => Files.GetValueOrDefault(profileId);

		public DeviceFileDocument ReadDeviceFile(string name) => DeviceFiles.GetValueOrDefault(name)
			?? throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "file.unreadable", Path = "deviceFile", Message = "No such file.",
			});

		public int Revision(string profileId) => 1;
		public int Write(string profileId, string json) => throw new NotSupportedException();
		public void Create(string name, string json) => throw new NotSupportedException();
		public string? ReadDraft(string profileId, string branch) => null;
		public void WriteDraft(string profileId, string branch, string text) => throw new NotSupportedException();
		public void DeleteDraft(string profileId, string branch) => throw new NotSupportedException();
		public ImmutableArray<StoredVersion> Versions(string profileId) => [];
		public string? ReadVersion(string profileId, StoredVersion version) => null;
	}

	private sealed class Source(Task<DeviceList> result) : IDeviceSource
	{
		public Task<DeviceList> ReadAsync() => result;
	}

	private static JsonElement Ask(EditorSession session, string request = Get)
	{
		session.Handle(Hello);
		return Parse(session.Handle(request));
	}

	private static JsonElement Parse(string text)
	{
		using var document = JsonDocument.Parse(text);
		return document.RootElement.Clone();
	}

	private static EditorSession Session(Task<DeviceList>? list, Store? store = null, Action<string>? push = null) =>
		new(store ?? new(), "secret") { Services = new() { Devices = list is null ? null : new Source(list) }, Push = push };

	[Fact]
	public void AFinishedList_IsInTheReply()
	{
		var reply = Ask(Session(Task.FromResult(DeviceList.Parse(Child))));

		Assert.Equal("ready", reply.GetProperty("state").GetString());
		Assert.Equal("windows", reply.GetProperty("system").GetString());
		var devices = reply.GetProperty("devices");
		Assert.Equal(2, devices.GetArrayLength());
		Assert.Equal("stick", devices[0].GetProperty("alias").GetString());
		Assert.Equal("product", devices[0].GetProperty("match").GetString());
		Assert.Equal("Stick", devices[0].GetProperty("current").GetProperty("productName").GetString());
		Assert.False(devices[1].TryGetProperty("alias", out _));

		// The profile uses vJoy device 1, which this PC doesn't have.
		var outputs = reply.GetProperty("outputs");
		Assert.Equal((2, "free"), (outputs[0].GetProperty("deviceId").GetInt32(), outputs[0].GetProperty("status").GetString()));
		Assert.False(outputs[0].TryGetProperty("output", out _));
		Assert.Equal((1, "missing"), (outputs[1].GetProperty("deviceId").GetInt32(), outputs[1].GetProperty("status").GetString()));
		Assert.Equal("vjoy", outputs[1].GetProperty("output").GetString());
	}

	[Fact]
	public async Task ASlowList_FollowsAsAnEvent()
	{
		var list = new TaskCompletionSource<DeviceList>();
		var pushed = new TaskCompletionSource<string>();

		var reply = Ask(Session(list.Task, push: pushed.SetResult));
		Assert.Equal("reading", reply.GetProperty("state").GetString());
		Assert.Equal("stick", reply.GetProperty("devices")[0].GetProperty("alias").GetString());
		Assert.False(reply.GetProperty("devices")[0].TryGetProperty("match", out _));

		list.SetResult(DeviceList.Parse(Child));
		var changed = Parse(await pushed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Equal("devices.changed", changed.GetProperty("type").GetString());
		Assert.False(changed.TryGetProperty("id", out _));
		Assert.Equal("test", changed.GetProperty("profile").GetString());
		Assert.Equal("ready", changed.GetProperty("state").GetString());
		Assert.Equal(2, changed.GetProperty("devices").GetArrayLength());
	}

	[Fact]
	public void AFailure_IsExplainedAndTheProfileIsStillThere()
	{
		var reply = Ask(Session(Task.FromException<DeviceList>(new IOException("No luck."))));

		Assert.Equal("failed", reply.GetProperty("state").GetString());
		Assert.Equal("No luck.", reply.GetProperty("message").GetString());
		Assert.Equal(1, reply.GetProperty("devices").GetArrayLength());
	}

	[Fact]
	public void WithoutASource_TheReplySaysSo()
	{
		var reply = Ask(Session(null));

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Equal("unavailable", reply.GetProperty("state").GetString());
		Assert.Empty(reply.GetProperty("outputs").EnumerateArray());
	}

	[Fact]
	public void AnUnknownProfile_IsAnError() =>
		Assert.Equal("profile.unknown",
			Ask(Session(null), """{ "type": "devices.get", "id": 2, "profile": "nobody" }""").GetProperty("code").GetString());

	[Fact]
	public void ASharedFile_ComesWithItsDevicesAndWhoElseUsesIt()
	{
		var store = new Store();
		const string shared = """{ "formatVersion": 1, "id": "ID", "deviceFile": "my.devices.json" }""";
		store.Files["test"] = shared.Replace("ID", "test");
		store.Files["other"] = shared.Replace("ID", "other");
		store.Files["third"] = ProfileTestData.Json();
		store.DeviceFiles["my.devices.json"] = ProfileJson.ParseDevices(
			"""{ "formatVersion": 1, "fileKind": "devices", "devices": { "gamepad": { "name": "Pad", "identities": { "windows": { "productName": "Gamepad", "productGuid": "00000002-0000-0000-0000-504944564944" } } } } }""");

		var reply = Ask(Session(Task.FromResult(DeviceList.Parse(Child)), store));

		var file = reply.GetProperty("deviceFile");
		Assert.Equal("my.devices.json", file.GetProperty("name").GetString());
		Assert.Equal("Profile other", Assert.Single(file.GetProperty("sharedWith").EnumerateArray()).GetString());
		Assert.Equal("Pad", ProfileJson.ParseDevices(file.GetProperty("document").GetRawText()).Devices!["gamepad"].Name);
		Assert.Equal("gamepad", reply.GetProperty("devices")[0].GetProperty("alias").GetString());

		store.DeviceFiles.Clear();
		Assert.Equal("No such file.", Ask(Session(null, store)).GetProperty("deviceFile").GetProperty("message").GetString());
	}

	private static Store WithLibrary(string own)
	{
		var store = new Store();
		store.Files["test"] = $$"""{ "formatVersion": 1, "id": "test", "deviceFile": "library.devices.json", "devices": { {{own}} } }""";
		store.DeviceFiles["library.devices.json"] = ProfileJson.ParseDevices(
			"""
			{ "formatVersion": 1, "fileKind": "devices", "devices": {
			    "pad": { "name": "Pad", "identities": { "windows": { "productName": "Gamepad", "productGuid": "00000002-0000-0000-0000-504944564944" } } },
			    "stick": { "name": "Stick", "identities": { "windows": { "productName": "Stick", "productGuid": "00000001-0000-0000-0000-504944564944" } } } } }
			""");
		return store;
	}

	[Fact]
	public void AConnectedDeviceOutsideOfTheProfile_SaysWhetherItIsIgnoredOrInTheLibrary()
	{
		var reply = Ask(Session(Task.FromResult(DeviceList.Parse(Child)), WithLibrary(""" "pad": { "ignored": true } """)));

		var devices = reply.GetProperty("devices").EnumerateArray().ToList();
		Assert.Equal(2, devices.Count);
		Assert.All(devices, static device => Assert.False(device.TryGetProperty("alias", out _)));
		Assert.Equal(("stick", "Stick"), (devices[0].GetProperty("library").GetString(), devices[0].GetProperty("name").GetString()));
		Assert.Equal(("pad", "Pad"), (devices[1].GetProperty("ignored").GetString(), devices[1].GetProperty("name").GetString()));

		// The file as it is, not with what the profile has otherwise.
		Assert.Equal(["pad", "stick"], reply.GetProperty("deviceFile").GetProperty("document").GetProperty("devices").EnumerateObject().Select(static device => device.Name));
	}

	[Fact]
	public void AnUnusedDevice_IsIgnoredWithoutALibraryToo()
	{
		var store = new Store();
		store.Files["test"] = """{ "formatVersion": 1, "id": "test", "devices": { "x": { "ignored": true, "identities": { "windows": { "productName": "Gamepad", "productGuid": "00000002-0000-0000-0000-504944564944" } } } } }""";
		var devices = Ask(Session(Task.FromResult(DeviceList.Parse(Child)), store)).GetProperty("devices");
		Assert.Equal((2, "x"), (devices.GetArrayLength(), devices[1].GetProperty("ignored").GetString()));
		Assert.False(devices[0].TryGetProperty("ignored", out _));
	}

	private sealed class Plugs : IDeviceSource
	{
		public DeviceList List { get; set; } = DeviceList.Parse(Child);
		public Task<DeviceList> ReadAsync() => Task.FromResult(List);
		public event Action? Changed;
		public void Raise() => Changed?.Invoke();
	}

	[Theory]
	[InlineData(""" "pad": { "ignored": true }, "stick": {} """, "stick")]
	[InlineData(""" "pad": { "name": "Mine" }, "stick": {} """, "pad,stick")]
	[InlineData(""" "pad": { "name": "Mine" } """, "pad")]
	public void PullingOutAnIgnoredDevice_TellsNothing(string own, string lost)
	{
		var (plugs, pushed) = (new Plugs(), new List<JsonElement>());
		var session = new EditorSession(WithLibrary(own), "secret") { Services = new() { Devices = plugs }, Push = text => pushed.Add(Parse(text)) };
		Ask(session);

		plugs.List = plugs.List with { Devices = [] };
		plugs.Raise();

		Assert.Equal(lost, string.Join(',', pushed.Where(static message => message.GetProperty("type").GetString() == "device.disconnected").Select(static message => message.GetProperty("alias").GetString()).Order()));
	}

	private sealed class Listener : IInputListener
	{
		public List<IgnoredHardware?> Ignored { get; } = [];
		public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null) => Ignored.Add(ignored);
		public bool Restart(object receiver) => true;
		public bool Stop(object receiver) => true;
	}

	[Fact]
	public void Listening_LeavesOutWhatTheProfileIgnores()
	{
		var listener = new Listener();
		var session = new EditorSession(WithLibrary(""" "pad": { "ignored": true }, "stick": {} """), "secret") { Services = new() { Listener = listener }, Push = static _ => { } };
		Ask(session, """{ "type": "listen.start", "id": 2, "profile": "test" }""");

		// The profile that the page shows, and none before it shows one.
		session.Handle("""{ "type": "listen.start", "id": 3 }""");
		session.Handle("""{ "type": "profile.open", "id": 4, "profile": "test" }""");
		session.Handle("""{ "type": "listen.start", "id": 5 }""");

		Assert.Equal(["Gamepad", null, "Gamepad"], listener.Ignored.Select(static ignored => ignored?.Ignored.Single().ProductName));
		Assert.Equal("Stick", listener.Ignored[0]!.Used.Single().ProductName);
	}
}

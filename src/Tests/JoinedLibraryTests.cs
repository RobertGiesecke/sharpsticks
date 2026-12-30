using System.Collections.Immutable;
using SharpSticks.App;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>
/// Two device files become one library, in a folder from before the library: two profiles follow one file, and a third one follows
/// another file that has the same hardware by other ids and names. All devices are made up.
/// </summary>
public sealed class JoinedLibraryTests
{
	internal const string Kept = "My devices.devices.json";
	internal const string Other = DeviceLibrary.FileName;

	private static readonly ImmutableSortedDictionary<string, DeviceDto> _Flight = EditorProfiles.Flight.Devices!;
	internal static readonly ImmutableSortedDictionary<string, DeviceDto> KeptOnes = KeptDevices();
	internal static readonly ImmutableSortedDictionary<string, DeviceDto> OtherOnes = ImmutableSortedDictionary<string, DeviceDto>.Empty
		.Add("left", Rests(_Flight["left"], "slider1"))
		.Add("stick", _Flight["right"] with { Name = "Stick B", Buttons = _Flight["right"].Buttons!.SetItem("1", new() { Name = "Fire" }).SetItem("9", new() { Name = "Pinky" }) })
		.Add("pedals", _Flight["pedals"]);

	private static ImmutableSortedDictionary<string, DeviceDto> KeptDevices()
	{
		var groups = ProfileJson.Parse(
			"""
			{ "formatVersion": 1, "id": "groups", "devices": { "right": { "groups": {
			  "wheel": { "kind": "wheel", "name": "Wheel", "parts": { "up": { "button": 13 }, "down": { "button": 14 } } },
			  "other": { "kind": "wheel", "name": "Other wheel", "parts": { "up": { "button": 15 }, "down": { "button": 16 } } } } } } }
			""").Devices!["right"].Groups;
		var right = DevicePictures.With(Rests(_Flight["right"], "z") with { Groups = groups }, [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600 }]);
		return ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("left", _Flight["left"]).Add("right", right);
	}

	private static DeviceDto Rests(DeviceDto device, string axis) =>
		device with { Axes = device.Axes!.SetItem(axis, device.Axes[axis] with { Neutral = new() { Kind = NeutralKind.Min } }) };

	internal static string TextOf(ImmutableSortedDictionary<string, DeviceDto> devices) => ProfileJson.Write(new DeviceFileDocument
	{
		FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices,
	}) + "\n";

	internal static ProfileDocument Follower(string name) => EditorProfiles.Change(name) with
	{
		DeviceFile = Kept, Devices = Entries("left", "right").Add("pedals", _Flight["pedals"] with { From = DeviceOrigin.Profile }),
	};

	private static ImmutableSortedDictionary<string, DeviceDto> Entries(params string[] aliases) => aliases.ToImmutableSortedDictionary(static alias => alias, static _ => new DeviceDto());

	/// <summary>The one that follows the other file.</summary>
	/// <remarks>Its lever rests at its end, and its routes say that they read it from there.</remarks>
	internal static readonly ProfileDocument Racing = MadeRacing();

	private static ProfileDocument MadeRacing()
	{
		var profile = EditorProfiles.Change("Racing");
		profile = profile with
		{
			DeviceFile = Other,
			Devices = Entries("left", "stick", "pedals"),
			Routes = [..profile.Routes!.Value.Select(static route => route is AxisRouteDto { Source: DeviceAxisSourceDto { Device: "left" } source } axis ? axis with { Source = source with { Mode = null, Base = AxisBase.Axis } } : route)],
		};
		return DeviceFileJoin.Rewrite(profile, new Dictionary<string, string> { ["right"] = "stick" });
	}

	private sealed class Folder : IDisposable
	{
		public Folder(params ProfileDocument[] profiles) : this(false, profiles)
		{
		}

		/// <param name="runs">The first one runs.</param>
		public Folder(bool runs, params ProfileDocument[] profiles)
		{
			Host = new(profiles) { IsRunning = runs };
			File.WriteAllText(PathOf(Kept), TextOf(KeptOnes));
			File.WriteAllText(PathOf(Other), TextOf(OtherOnes));
			Session = new(Host.Store, "secret") { Push = message => Events.Add(JsonElement.Parse(message)) };
			Session.Handle(EditorHello.Text);
		}

		public EditorHost Host { get; }
		public ProfileStore Store => Host.Store;
		public EditorSession Session { get; }
		public List<JsonElement> Events { get; } = [];
		public string PathOf(string file) => Path.Combine(Host.Folder, file);

		public JsonElement Ask(string type, string more = "") => JsonElement.Parse(Session.Handle($$"""{ "type": "{{type}}", "id": 7{{(more.Length == 0 ? null : $", {more}")}} }""")!);

		/// <summary>What the user sees of a branch.</summary>
		public ProfileDocument Seen(string id, string? branch = null)
		{
			var reply = Ask("profile.get", $"\"profile\": \"{id}\"{(branch is null ? null : $", \"branch\": \"{branch}\"")}");
			return ProfileJson.Parse((reply.TryGetProperty("draft", out var draft) ? draft : reply).GetProperty("document").GetRawText());
		}

		/// <summary>All files of the profiles and devices, with their content.</summary>
		public string Everything() => string.Join('\n', Directory.GetFiles(Host.Folder).Order(StringComparer.Ordinal).Select(static path => $"{Path.GetFileName(path)}: {File.ReadAllText(path)}"));

		public ImmutableSortedDictionary<string, DeviceDto> InEffect(ProfileDocument profile) => DeviceLibrary.Whole(Store.ReadDeviceFile(profile.DeviceFile!).Devices, profile.Devices);

		public void Dispose()
		{
			Session.Dispose();
			Host.Dispose();
		}
	}

	private static int Join(Folder folder, string keep = Kept)
	{
		var reply = folder.Ask("library.join", $"\"keep\": \"{keep}\"");
		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Empty(reply.GetProperty("failed").EnumerateArray());
		return reply.GetProperty("join").GetInt32();
	}

	[Fact]
	public void TheProfileOfTheOtherFile_GetsWhatItLacks_AndKeepsWhatDiffers()
	{
		using var folder = new Folder(Follower("Flight"), Follower("Training"), Racing);
		Assert.Equal(Kept, folder.Store.LibraryFile());
		var (flight, training) = (folder.Store.Read("flight"), folder.Store.Read("training"));
		var before = folder.Seen("racing");
		var was = folder.InEffect(before);

		Join(folder);
		var racing = folder.Seen("racing");
		var now = folder.InEffect(racing);
		Assert.Equal(Kept, racing.DeviceFile);
		Assert.Equal(["left", "pedals", "right"], racing.Devices!.Keys);
		Assert.Equal(("Stick B", "Fire", "Thumb", "Pinky"), (now["right"].Name, now["right"].Buttons!["1"].Name, now["right"].Buttons!["6"].Name, now["right"].Buttons!["9"].Name));
		Assert.Equal((2, 1, NeutralKind.Min), (now["right"].Groups!.Count, DevicePictures.Of(now["right"]).Length, now["right"].Axes!["z"].Neutral!.Kind));
		Assert.Equal(["buttons.1", "name"], DeviceLibrary.Differences(folder.Store.ReadDeviceFile(Kept).Devices, racing.Devices, "right").Select(static difference => difference.Thing));

		// The lever would rest elsewhere in the others, so it only does here.
		Assert.Equal(NeutralKind.Min, racing.Devices["left"].Axes!["slider1"].Neutral!.Kind);
		Assert.Null(folder.Store.ReadDeviceFile(Kept).Devices!["left"].Axes!["slider1"].Neutral);

		// The routes read the same inputs as before.
		Assert.Equal(ProfileJson.Write(DeviceFileJoin.Rewrite(before, new Dictionary<string, string> { ["stick"] = "right" }) with { Devices = null, DeviceFile = null }), ProfileJson.Write(racing with { Devices = null, DeviceFile = null }));
		Assert.Equal(was.Count, now.Count);

		// What only the other file had is in the library now, and the other profiles are as they were.
		Assert.Equal(["left", "pedals", "right"], folder.Store.ReadDeviceFile(Kept).Devices!.Keys);
		Assert.Equal((flight, training), (folder.Store.Read("flight"), folder.Store.Read("training")));
		Assert.Equal(TextOf(OtherOnes), File.ReadAllText(folder.PathOf(Other)));
		Assert.Equal((Kept, Other), (folder.Store.LibraryFile(), Assert.Single(folder.Store.JoinedLibraries())));
		Assert.Contains(folder.Events, static message => message.GetProperty("type").GetString() == "deviceFile.changed" && message.GetProperty("by").ValueKind == JsonValueKind.Number);
	}

	[Fact]
	public void TheQuestion_SaysWhatWouldBecomeOfEach_AndDoesNothing()
	{
		using var folder = new Folder(Follower("Flight"), Follower("Training"), Racing);
		folder.Store.LibraryFile();
		var before = folder.Everything();
		var reply = folder.Ask("library.join", $"\"keep\": \"{Kept}\", \"preview\": true");
		Assert.Equal(before, folder.Everything());
		Assert.Empty(folder.Store.JoinedLibraries());
		Assert.Equal([(Kept, 2), (Other, 1)], reply.GetProperty("files").EnumerateArray().Select(static file => (file.GetProperty("name").GetString()!, file.GetProperty("profiles").GetInt32())));
		Assert.Equal(1, reply.GetProperty("added").GetInt32());
		var profiles = reply.GetProperty("profiles").EnumerateArray().ToDictionary(static profile => profile.GetProperty("name").GetString()!);
		var racing = profiles["Racing"];
		Assert.Equal(["axes.z.neutral", "groups.other", "groups.wheel", "ui.pictures.p1"], racing.GetProperty("gains").EnumerateArray().Select(static thing => thing.GetString()!).Order(StringComparer.Ordinal));
		Assert.Equal((3, 2, 0), (racing.GetProperty("differs").GetInt32(), racing.GetProperty("routes").GetInt32(), racing.GetProperty("choices").GetInt32()));
		foreach (var name in (string[])["Flight", "Training"])
		{
			Assert.Equal(["buttons.9"], profiles[name].GetProperty("gains").EnumerateArray().Select(static thing => thing.GetString()!));
			Assert.Equal((0, 0), (profiles[name].GetProperty("differs").GetInt32(), profiles[name].GetProperty("routes").GetInt32()));
		}

		// The other way round, two profiles follow and nothing of theirs is lost.
		reply = folder.Ask("library.join", $"\"keep\": \"{Other}\", \"preview\": true");
		Assert.Equal(["Flight", "Racing", "Training"], reply.GetProperty("profiles").EnumerateArray().Select(static profile => profile.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
		Assert.Equal(before, folder.Everything());
		Assert.Equal("deviceFile.unknown", folder.Ask("library.join", "\"keep\": \"none.devices.json\", \"preview\": true").GetProperty("code").GetString());
	}

	[Theory]
	[InlineData(Kept)]
	[InlineData(Other)]
	public void Undo_TakesAllOfItBack(string keep)
	{
		using var folder = new Folder(Follower("Flight"), Follower("Training"), Racing);
		folder.Store.CreateBranch("racing", BranchList.MainId, "Second", ProfileJson.Write(Racing), "b-000000000001");
		folder.Store.LibraryFile();
		var before = folder.Everything();
		var number = Join(folder, keep);
		Assert.Equal(keep, folder.Store.LibraryFile());
		Assert.All((string[])["flight", "training", "racing"], id => Assert.Equal(keep, folder.Seen(id).DeviceFile));
		Assert.Equal(keep, folder.Seen("racing", "b-000000000001").DeviceFile);

		Assert.Equal("reply", folder.Ask("library.unjoin", $"\"join\": {number}").GetProperty("type").GetString());
		Assert.Equal(before, folder.Everything());
		Assert.Equal((Kept, 0), (folder.Store.LibraryFile(), folder.Store.JoinedLibraries().Length));
		Assert.Null(folder.Store.ReadDraft("racing", "b-000000000001"));
		Assert.Equal(Other, folder.Seen("racing", "b-000000000001").DeviceFile);

		// Only once.
		Assert.Equal("library.changed", folder.Ask("library.unjoin", $"\"join\": {number}").GetProperty("code").GetString());
	}

	/// <summary>For a page it is one step of all profiles, so it has to know which events belong to it, also if it has missed them.</summary>
	[Fact]
	public void TheEventsAndAnswers_SayThatTheyAreOfIt_UntilItIsTakenBack()
	{
		using var folder = new Folder(Follower("Flight"), Follower("Training"), Racing);
		folder.Store.LibraryFile();
		Assert.Null(NumberIn(folder.Ask("deviceFiles.get"), "joined"));
		var number = Join(folder);
		Assert.Equal(number, NumberIn(folder.Ask("deviceFiles.get"), "joined"));
		Assert.Equal([number], OfRacing("join"));
		Assert.Equal(number, NumberIn(folder.Ask("profile.get", "\"profile\": \"racing\""), "join"));
		Assert.Null(NumberIn(folder.Ask("profile.get", "\"profile\": \"flight\""), "join"));

		folder.Events.Clear();
		Assert.Equal("reply", folder.Ask("library.unjoin", $"\"join\": {number}").GetProperty("type").GetString());
		Assert.Equal([number], OfRacing("unjoin").Distinct());
		Assert.Empty(OfRacing("join"));
		Assert.Null(NumberIn(folder.Ask("deviceFiles.get"), "joined"));
		Assert.Null(NumberIn(folder.Ask("profile.get", "\"profile\": \"racing\""), "join"));

		int[] OfRacing(string name) =>
		[
			..folder.Events.Where(static message => message.GetProperty("type").GetString() is "profile.changed" or "draft.changed" && message.GetProperty("profile").GetString() == "racing")
				.Select(message => NumberIn(message, name)).OfType<int>(),
		];

		static int? NumberIn(JsonElement message, string name) => message.TryGetProperty(name, out var number) ? number.GetInt32() : null;
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Undo_IsRefused_IfSomethingWasChangedSince(bool isLibrary)
	{
		using var folder = new Folder(Follower("Flight"), Racing);
		var number = Join(folder);
		if (isLibrary)
		{
			folder.Store.WriteDeviceFile(Kept, TextOf(KeptOnes));
		}
		else
		{
			folder.Store.Save("racing", ProfileJson.Write(folder.Seen("racing") with { Name = "Mine" }));
		}

		var before = folder.Everything();
		var refusal = folder.Ask("library.unjoin", $"\"join\": {number}");
		Assert.Equal(isLibrary ? ("library.changed", "Can’t be undone, because the device library was changed since.") : ("profile.changed", "Can’t be undone, because Mine was changed since."),
			(refusal.GetProperty("code").GetString()!, refusal.GetProperty("message").GetString()!));
		Assert.Equal(before, folder.Everything());
	}

	/// <summary>A page that was open all the time still has the number. It must not take back another joining with it.</summary>
	[Fact]
	public void AfterARestart_ItCantBeUndone_AndSaysThat()
	{
		using var folder = new Folder(Follower("Flight"), Racing);
		var number = Join(folder);
		var before = folder.Everything();
		using var next = new EditorSession(folder.Store, "secret");
		next.Handle(EditorHello.Text);
		var refusal = JsonElement.Parse(next.Handle($$"""{ "type": "library.unjoin", "id": 7, "join": {{number}} }""")!);
		Assert.Equal(("library.changed", "Can’t be undone after a restart of SharpSticks."), (refusal.GetProperty("code").GetString()!, refusal.GetProperty("message").GetString()!));
		Assert.Equal(before, folder.Everything());
		Assert.NotEqual(new EditorSessions().FirstJoin, new EditorSessions().FirstJoin);
	}

	/// <summary>It has errors until the user has chosen, so the last valid state is the profile, as after every other edit.</summary>
	[Fact]
	public void ARouteWithSettingsOfItsOwn_NeedsAChoice()
	{
		var racing = Racing with { Routes = [..Racing.Routes!.Value.Select(static route => route is AxisRouteDto { Id: "yaw" } yaw ? yaw with { Scale = 0.5 } : route)] };
		using var folder = new Folder(Follower("Flight"), Follower("Training"), racing);
		folder.Store.LibraryFile();
		var before = folder.Everything();
		var profile = folder.Ask("library.join", $"\"keep\": \"{Kept}\", \"preview\": true").GetProperty("profiles").EnumerateArray().Single(static one => one.GetProperty("name").GetString() == "Racing");
		Assert.Equal((1, 1), (profile.GetProperty("routes").GetInt32(), profile.GetProperty("choices").GetInt32()));

		var number = Join(folder);
		Assert.Equal((Other, Kept), (ProfileJson.Parse(folder.Store.Read("racing")!).DeviceFile, folder.Seen("racing").DeviceFile));
		folder.Ask("library.unjoin", $"\"join\": {number}");
		Assert.Equal(before, folder.Everything());
		Assert.Null(folder.Store.ReadDraft("racing", BranchList.MainId));
	}

	/// <summary>The twist rests at its end in the library that stays, which the raw travel doesn't depend on.</summary>
	[Theory]
	[InlineData(1, "yaw")]
	[InlineData(0, "yaw", "landing-yaw")]
	public void ARouteOnTheRawTravel_DoesNotBehaveDifferently(int others, params string[] raw)
	{
		var racing = OnRaw(Racing, raw);
		using var folder = new Folder(Follower("Flight"), Follower("Training"), racing);
		var profile = folder.Ask("library.join", $"\"keep\": \"{Kept}\", \"preview\": true").GetProperty("profiles").EnumerateArray().Single(static one => one.GetProperty("name").GetString() == "Racing");
		Assert.Equal((others, 0), (profile.GetProperty("routes").GetInt32(), profile.GetProperty("choices").GetInt32()));

		// A profile that nobody touches stays the same in everything, also while the device isn't connected.
		var follower = OnRaw(Follower("Flight"), "zoom", "landing-brake");
		Assert.Null(LibraryMove.Joining(Kept, KeptOnes, OtherOnes, [follower]).Library["left"].Axes!["slider1"].Neutral);

		static ProfileDocument OnRaw(ProfileDocument profile, params string[] routes) => profile with
		{
			Routes = [..profile.Routes!.Value.Select(route => routes.Contains(route.Id) && route is AxisRouteDto { Source: DeviceAxisSourceDto source } axis ? axis with { Source = source with { Base = AxisBase.Raw } } : route)],
		};
	}

	/// <summary>None of the routes of a follower reads the lever itself. The shared modifier says how the lever is read, so that is what needs a choice.</summary>
	[Fact]
	public void ALeverInASharedModifier_CountsForAllItsRoutes()
	{
		var blend = new BlendedCurveDto
		{
			Normal = new CurveDto { Exponent = 1.8 }, Precision = new CurveDto { Max = 0.3 },
			Factors = [new AxisValueDto { Source = new DeviceAxisSourceDto { Device = "left", Axis = SharpSticks.InputAbstractions.Axis.Slider1, Mode = SharpSticks.InputAbstractions.AxisMode.Unsigned } }],
		};
		var follower = WithBlend(Follower("Flight"));
		var users = follower.Routes!.Value.Count(static route => route is AxisRouteDto { Modifier: CurveReferenceDto { Curve: "stick" } });
		Assert.InRange(users, 2, 10);
		var with = LibraryMove.To(Kept, KeptOnes.SetItem("left", OtherOnes["left"]), KeptOnes).Apply(follower);
		Assert.Equal((0, users), (with.Routes, with.Choices));

		// The library that stays doesn't get the resting position then.
		Assert.Null(LibraryMove.Joining(Kept, KeptOnes, OtherOnes, [follower]).Library["left"].Axes!["slider1"].Neutral);
		Assert.NotNull(LibraryMove.Joining(Kept, KeptOnes, OtherOnes, []).Library["left"].Axes!["slider1"].Neutral);

		ProfileDocument WithBlend(ProfileDocument profile) => profile with
		{
			Curves = profile.Curves!.SetItem("stick", blend),
			Routes = [..profile.Routes!.Value.Where(static route => route is not AxisRouteDto { Source: DeviceAxisSourceDto { Device: "left", Axis: SharpSticks.InputAbstractions.Axis.Slider1 } })],
		};
	}

	/// <summary>The game goes on with what it has, so the change waits for Apply.</summary>
	[Fact]
	public void AProfileThatRuns_GetsItAsAnEdit()
	{
		using var folder = new Folder(true, Racing, Follower("Flight"));
		var stored = folder.Store.Read("racing");
		folder.Store.WriteDeviceFile(Kept, TextOf(KeptOnes));
		var number = Join(folder);
		Assert.Equal(stored, folder.Store.Read("racing"));
		Assert.Equal(Kept, folder.Seen("racing").DeviceFile);
		Assert.Contains(folder.Events, static message => message.GetProperty("type").GetString() == "draft.changed" && message.GetProperty("by").ValueKind == JsonValueKind.Null);

		Assert.Equal("reply", folder.Ask("library.unjoin", $"\"join\": {number}").GetProperty("type").GetString());
		Assert.Null(folder.Store.ReadDraft("racing", BranchList.MainId));
	}

	/// <summary>It has all devices of its file, which are to be those that it had until now.</summary>
	[Fact]
	public void AProfileFromBefore_GetsNoDeviceOfTheOtherFile()
	{
		using var folder = new Folder(Follower("Flight"), EditorProfiles.Change("Old", "\"routes\": []", "") with { DeviceFile = Kept, Devices = null, LayerControls = null }, Racing);
		Join(folder);
		Assert.Equal(["left", "right"], folder.Seen("old").Devices!.Keys);
	}

	[Fact]
	public void AVersionAndABranchFromBefore_ComeWithTheirDevices()
	{
		const string branch = "b-000000000001";
		using var folder = new Folder(Follower("Flight"), Racing);
		folder.Store.Write("racing", ProfileJson.Write(Racing));
		var version = folder.Store.Versions("racing").MaxBy(static one => one.Version)!.Version;
		folder.Store.CreateBranch("racing", BranchList.MainId, "Second", ProfileJson.Write(Racing), branch);
		Join(folder);

		var reply = folder.Ask("versions.get", $"\"profile\": \"racing\", \"version\": \"{version}\"");
		var then = ProfileJson.Parse(reply.GetProperty("document").GetRawText());
		Assert.Equal(ProfileJson.Write(folder.Seen("racing")), ProfileJson.Write(then));
		Assert.Equal(["left", "pedals", "right"], ProfileJson.ParseDevices(reply.GetProperty("usedDevices").GetRawText()).Devices!.Keys);
		Assert.False(reply.TryGetProperty("library", out _));

		// The file of the version is what it was.
		Assert.Equal(Other, ProfileJson.Parse(folder.Store.ReadVersion("racing", StoredVersion.Parse(version)!)!).DeviceFile);

		Assert.Equal(ProfileJson.Write(folder.Seen("racing") with { Name = null }), ProfileJson.Write(folder.Seen("racing", branch) with { Name = null }));
		reply = folder.Ask("branch.compare", $"\"profile\": \"racing\", \"branch\": \"{branch}\", \"with\": \"{BranchList.MainId}\"");
		var texts = ((string[])["base", "theirs", "applied"]).Select(name => ProfileJson.Write(ProfileJson.Parse(reply.GetProperty(name).GetRawText()))).ToList();
		Assert.Equal(ProfileJson.Write(then), Assert.Single(texts.Distinct()));

		reply = folder.Ask("branch.create", $"\"profile\": \"racing\", \"name\": \"Third\", \"version\": \"{version}\"");
		Assert.Equal(ProfileJson.Write(then), ProfileJson.Write(folder.Seen("racing", reply.GetProperty("branch").GetString())));
		Assert.Equal(Kept, folder.Store.LibraryFile());
	}

	// ---- Without joining: somebody has taken the other file away ----------------------------------

	private const string Before = "20201220-100000-000";

	/// <summary>The file was moved by hand, under a name that no copy has.</summary>
	private static void TakeAway(Folder folder)
	{
		folder.Store.LibraryFile();
		Directory.CreateDirectory(folder.PathOf("library-copies"));
		File.Move(folder.PathOf(Other), folder.PathOf(Path.Combine("library-copies", "second library of 2026-12-30.devices.json")));
		folder.Store.Refresh();
	}

	[Fact]
	public void AFileAmongTheCopies_ThatIsNone_IsNotOffered()
	{
		using var folder = new Folder(Follower("Flight"));
		TakeAway(folder);
		Assert.Equal((Kept, null), (folder.Store.LibraryFile(), folder.Store.LibraryCopy()));

		var was = File.ReadAllText(folder.PathOf(Kept));
		File.Delete(folder.PathOf(Kept));
		folder.Store.Refresh();
		Assert.Equal(was, folder.Store.LibraryCopy() is { } copy ? folder.Store.ReadLibraryCopy(copy) : null);
	}

	/// <summary>Whoever goes back to such a version gets to the one library, with the devices that it knows by their hardware.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void AVersionOfAFileThatIsGone_FollowsTheLibrary(bool isKnown)
	{
		using var folder = new Folder(Follower("Flight"), Racing);
		string version;
		if (isKnown)
		{
			// The app notes the hardware with a version.
			folder.Store.Write("racing", ProfileJson.Write(Racing with { Name = "Racing before" }));
			version = folder.Store.Versions("racing").MaxBy(static one => one.Version)!.Version;
		}
		else
		{
			folder.Host.WithVersion(Before, Racing);
			version = Before;
		}

		TakeAway(folder);
		var then = ProfileJson.Parse(folder.Ask("versions.get", $"\"profile\": \"racing\", \"version\": \"{version}\"").GetProperty("document").GetRawText());
		Assert.Equal(Kept, then.DeviceFile);
		Assert.Equal(isKnown ? ["left", "pedals", "right"] : ["left", "pedals", "stick"], then.Devices!.Keys);

		// The library doesn't have the pedals, and without the hardware nobody knows the stick. They wait for the user.
		Assert.Equal(isKnown ? ["pedals"] : ["pedals", "stick"], DeviceLibrary.Missing(KeptOnes, then.Devices).Keys);
		Assert.Equal([Kept], folder.Store.DeviceFiles());

		// If the file is back, the version is what it was.
		File.WriteAllText(folder.PathOf(Other), TextOf(OtherOnes));
		folder.Store.Refresh();
		then = ProfileJson.Parse(folder.Ask("versions.get", $"\"profile\": \"racing\", \"version\": \"{version}\"").GetProperty("document").GetRawText());
		Assert.Equal(Other, then.DeviceFile);
	}

	[Fact]
	public void ADamagedProfile_ThatBecomesSuchAVersion_FollowsTheLibraryToo()
	{
		using var folder = new Folder(Follower("Flight"), Racing);
		folder.Store.Write("racing", ProfileJson.Write(Racing));
		var path = folder.Store.Find("racing")!.Path;
		TakeAway(folder);
		File.WriteAllText(path, "{ half of");
		folder.Store.Refresh();
		var version = folder.Store.VersionFor("racing");
		Assert.NotNull(version);
		Assert.NotNull(folder.Store.Renew("racing", version));
		var racing = ProfileJson.Parse(File.ReadAllText(path));
		Assert.Equal(Kept, racing.DeviceFile);
		Assert.Equal(["left", "pedals", "right"], racing.Devices!.Keys);
		Assert.Equal([Kept], folder.Store.DeviceFiles());
	}

	/// <summary>Nothing says what is where, so everything waits for it as before.</summary>
	[Fact]
	public void WithoutAReadableLibrary_AVersionStaysAsItIs()
	{
		using var folder = new Folder(Follower("Flight"), Racing);
		folder.Host.WithVersion(Before, Racing);
		TakeAway(folder);
		File.WriteAllText(folder.PathOf(Kept), "{ half of");
		folder.Store.Refresh();
		var then = folder.Ask("versions.get", $"\"profile\": \"racing\", \"version\": \"{Before}\"").GetProperty("document").GetRawText();
		Assert.Equal(ProfileJson.Write(Racing), ProfileJson.Write(ProfileJson.Parse(then)));
	}

	[Fact]
	public void AProfileWhoseFileIsGone_IsJoinedAsWell()
	{
		using var folder = new Folder(Follower("Flight"), Racing);
		folder.Store.Write("racing", ProfileJson.Write(Racing));
		TakeAway(folder);
		var number = Join(folder);
		Assert.Equal((Kept, "left pedals right"), (folder.Seen("racing").DeviceFile, string.Join(' ', folder.Seen("racing").Devices!.Keys)));
		folder.Ask("library.unjoin", $"\"join\": {number}");
		Assert.Equal(Other, folder.Seen("racing").DeviceFile);
	}

	[Fact]
	public void AFileThatCantBeRead_IsLeftAlone_WithItsProfiles()
	{
		using var folder = new Folder(Follower("Flight"), Racing);
		folder.Store.LibraryFile();
		File.WriteAllText(folder.PathOf(Other), "{ half of");
		var before = folder.Everything();
		var reply = folder.Ask("library.join", $"\"keep\": \"{Kept}\", \"preview\": true");
		Assert.Equal([Other], reply.GetProperty("unreadable").EnumerateArray().Select(static name => name.GetString()!));
		Join(folder);
		Assert.Equal(before, folder.Everything());
		Assert.Equal("deviceFile.unknown", folder.Ask("library.join", $"\"keep\": \"{Other}\"").GetProperty("code").GetString());
	}
}

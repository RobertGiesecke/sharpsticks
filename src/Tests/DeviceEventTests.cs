using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.App;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Testing;

namespace SharpSticks.Tests;

/// <summary>What the app and a running profile say when a device is pulled out or plugged in (library design, section 6b).</summary>
public sealed class DeviceEventTests
{
	private static readonly string Hello = EditorHello.Text;
	private const string Get = """{ "type": "devices.get", "id": 2, "profile": "test" }""";
	private const string StickProduct = "00000001-0000-0000-0000-504944564944";
	private const string First = "11111111-0000-0000-0000-000000000000";
	private const string Second = "22222222-0000-0000-0000-000000000000";

	private static DeviceList List(params string[] instances) => DeviceList.Parse(
		$$"""
		{ "system": "windows", "devices": [ {{string.Join(", ", instances.Select(static (instance, index) =>
			$$"""{ "productName": "Stick", "productGuid": "{{StickProduct}}", "instanceGuid": "{{instance}}", "number": {{index}} }"""))}} ] }
		""");

	private static ImmutableSortedDictionary<string, DeviceDto> Devices(params (string Alias, string? Instance)[] devices) =>
		devices.ToImmutableSortedDictionary(static device => device.Alias, static device => new DeviceDto
		{
			Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(DeviceMatching.Windows,
				new() { ProductName = "Stick", ProductGuid = new(StickProduct), InstanceGuid = device.Instance is null ? null : new Guid(device.Instance) }),
		});

	private static string Said(ImmutableArray<DeviceChange> changes) => string.Join(' ', changes.Select(static change =>
		$"{change.Kind}:{string.Join('+', change.Aliases)}{(change.Match is { } match ? $":{match}" : "")}{(change.Candidates.IsEmpty ? "" : $"?{change.Candidates.Length}")}"));

	[Fact]
	public void The_first_look_says_nothing_and_later_ones_say_what_is_lost_and_back()
	{
		var devices = Devices(("left", First), ("right", Second));
		var changes = new DeviceChanges();

		Assert.Equal("", Said(changes.Next("test", DeviceMatch.Find(devices, List(Second)))));
		Assert.Equal("Reconnected:left:Exact", Said(changes.Next("test", DeviceMatch.Find(devices, List(First, Second)))));
		Assert.Equal("", Said(changes.Next("test", DeviceMatch.Find(devices, List(Second, First)))));
		Assert.Equal("Lost:right", Said(changes.Next("test", DeviceMatch.Find(devices, List(First)))));
		Assert.Equal("Lost:left", Said(changes.Next("test", DeviceMatch.Find(devices, List()))));
		// Another profile is looked at for the first time.
		Assert.Equal("", Said(changes.Next("other", DeviceMatch.Find(devices, List(First, Second)))));
	}

	[Fact]
	public void Two_devices_that_could_both_be_meant_are_one_question()
	{
		var devices = Devices(("left", First));
		var changes = new DeviceChanges();
		changes.Next("test", DeviceMatch.Find(devices, List(First)));
		Assert.Equal("Lost:left", Said(changes.Next("test", DeviceMatch.Find(devices, List()))));

		const string third = "33333333-0000-0000-0000-000000000000";
		Assert.Equal("NeedsChoice:left?2", Said(changes.Next("test", DeviceMatch.Find(devices, List(Second, third)))));
		// Asked once.
		Assert.Equal("", Said(changes.Next("test", DeviceMatch.Find(devices, List(Second, third)))));
		Assert.Equal("Reconnected:left:Product", Said(changes.Next("test", DeviceMatch.Find(devices, List(third)))));
	}

	[Fact]
	public void A_name_that_fits_two_devices_is_a_question_with_both()
	{
		var devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("left", new()
		{
			Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(DeviceMatching.Windows, new() { ProductName = "Stick" }),
		});
		var changes = new DeviceChanges();
		changes.Next("test", DeviceMatch.Find(devices, List()));

		Assert.Equal("NeedsChoice:left?2", Said(changes.Next("test", DeviceMatch.Find(devices, List(First, Second)))));
		Assert.Equal("Reconnected:left:Product", Said(changes.Next("test", DeviceMatch.Find(devices, List(First)))));
	}

	[Fact]
	public void A_device_that_becomes_unclear_while_it_was_found_is_lost_first()
	{
		// Without an instance, only the product says which one it is.
		var devices = Devices(("left", null));
		var changes = new DeviceChanges();
		changes.Next("test", DeviceMatch.Find(devices, List(First)));

		Assert.Equal("Lost:left NeedsChoice:left?2", Said(changes.Next("test", DeviceMatch.Find(devices, List(First, Second)))));
	}

	[Fact]
	public void What_a_found_device_reports_is_stored_but_the_time_alone_changes_nothing()
	{
		var seen = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
		var document = ProfileJson.Parse(ProfileTestData.Json(ProfileTestData.ButtonRoute)) with
		{
			Devices = Devices(("left", First), ("right", Second)).SetItem("left", new()
			{
				Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(DeviceMatching.Windows,
					new() { ProductName = "Stick", ProductGuid = new(StickProduct), InstanceGuid = new(First), ButtonCount = 8, LastSeen = seen }),
			}),
		};
		var now = seen.AddDays(3);
		DeviceList With(int buttons) => DeviceList.Parse(
			$$"""{ "system": "windows", "devices": [ { "productName": "Stick", "productGuid": "{{StickProduct}}", "instanceGuid": "{{First}}", "buttonCount": {{buttons}}, "number": 0 } ] }""");

		// As stored: the very same document, whatever the clock says.
		Assert.Same(document, DevicesEdits.Refresh(document, DeviceMatching.Windows, DeviceMatch.Find(document.Devices!, With(8)), now));

		var changed = DevicesEdits.Refresh(document, DeviceMatching.Windows, DeviceMatch.Find(document.Devices!, With(12)), now);
		var left = changed.Devices!["left"].Identities![DeviceMatching.Windows];
		Assert.Equal((12, now), (left.ButtonCount, left.LastSeen));
		// The one that isn't connected keeps what it has.
		Assert.Same(document.Devices!["right"], changed.Devices["right"]);
	}

	[Fact]
	public void A_device_that_is_found_by_its_former_id_gets_its_id_of_today_stored()
	{
		// Saved on Linux when the id still had the event file in it. Two of the product, so the product alone would be a guess.
		var document = ProfileJson.Parse(ProfileTestData.Json(ProfileTestData.ButtonRoute)) with
		{
			Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("left", new()
			{
				Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(DeviceMatching.Linux,
					new() { ProductName = "Stick", ProductGuid = new(StickProduct), InstanceGuid = new(First), ButtonCount = 8, EventPath = "/dev/input/event7" }),
			}),
		};
		var today = Guid.NewGuid();
		var list = DeviceList.Parse(
			$$"""
			{ "system": "linux", "devices": [
				{ "productName": "Stick", "productGuid": "{{StickProduct}}", "instanceGuid": "{{Guid.NewGuid()}}", "formerInstanceGuid": "{{Second}}", "buttonCount": 8, "eventPath": "/dev/input/event8", "number": 0 },
				{ "productName": "Stick", "productGuid": "{{StickProduct}}", "instanceGuid": "{{today}}", "formerInstanceGuid": "{{First}}", "buttonCount": 8, "eventPath": "/dev/input/event7", "number": 1 } ] }
			""");

		var match = Assert.Single(DeviceMatch.Find(document.Devices!, list), static match => match.Alias == "left");
		Assert.Equal((DeviceMatchKind.Exact, false, 1), (match.Match, match.Ambiguous, match.Current!.Number));

		var stored = DevicesEdits.Refresh(document, DeviceMatching.Linux, DeviceMatch.Find(document.Devices!, list), DateTimeOffset.UtcNow);
		Assert.Equal(today, stored.Devices!["left"].Identities![DeviceMatching.Linux].InstanceGuid);

		// From then on the event files may be others, and the former ids with them.
		var later = DeviceList.Parse(
			$$"""
			{ "system": "linux", "devices": [
				{ "productName": "Stick", "productGuid": "{{StickProduct}}", "instanceGuid": "{{today}}", "formerInstanceGuid": "{{Second}}", "buttonCount": 8, "eventPath": "/dev/input/event8", "number": 0 } ] }
			""");
		Assert.Equal(DeviceMatchKind.Exact, Assert.Single(DeviceMatch.Find(stored.Devices, later), static match => match.Alias == "left").Match);
		Assert.Equal(today, DeviceList.Parse(later.ToJson()).Devices!.Value[0].InstanceGuid);
		Assert.Equal(new Guid(Second), DeviceList.Parse(later.ToJson()).Devices!.Value[0].FormerInstanceGuid);
	}

	[Fact]
	public void A_device_that_is_only_found_by_its_product_keeps_what_is_stored()
	{
		var document = ProfileJson.Parse(ProfileTestData.Json(ProfileTestData.ButtonRoute)) with { Devices = Devices(("left", First)) };
		var other = DeviceList.Parse(
			$$"""{ "system": "windows", "devices": [ { "productName": "Stick 2", "productGuid": "{{StickProduct}}", "instanceGuid": "{{Second}}", "buttonCount": 12, "number": 0 } ] }""");

		// Storing it would assign the other device, which only the user does.
		Assert.Same(document, DevicesEdits.Refresh(document, DeviceMatching.Windows, DeviceMatch.Find(document.Devices!, other), DateTimeOffset.UtcNow));
	}

	private sealed class Store : IProfileStore
	{
		public string? Read(string profileId) => profileId == "test" ? ProfileTestData.Json(ProfileTestData.ButtonRoute) : null;
		public ImmutableArray<StoredProfile> List() => [new() { Id = "test", Name = "Test", File = "test.json" }];
		public DeviceFileDocument ReadDeviceFile(string name) => throw new NotSupportedException();
		public int Revision(string profileId) => 1;
		public int Write(string profileId, string json) => throw new NotSupportedException();
		public void Create(string name, string json) => throw new NotSupportedException();
		public string? ReadDraft(string profileId, string branch) => null;
		public void WriteDraft(string profileId, string branch, string text) => throw new NotSupportedException();
		public void DeleteDraft(string profileId, string branch) => throw new NotSupportedException();
		public ImmutableArray<StoredVersion> Versions(string profileId) => [];
		public string? ReadVersion(string profileId, StoredVersion version) => null;
	}

	private sealed class Source : IDeviceSource
	{
		public DeviceList Now { get; set; } = List(First);
		public event Action? Changed;
		public int Listeners => Changed?.GetInvocationList().Length ?? 0;
		public Task<DeviceList> ReadAsync() => Task.FromResult(Now);

		public void Plug(params string[] instances)
		{
			Now = List(instances);
			Changed?.Invoke();
		}
	}

	private sealed class Running : IRunningDevices
	{
		public bool Runs { get; set; }
		public List<string> Assigned { get; } = [];
		public event Action<string, string>? Reported;
		public bool IsRunning(string profileId) => Runs && profileId == "test";
		public void Assign(string profileId, string alias, Guid instanceGuid) => Assigned.Add($"{profileId} {alias} {instanceGuid}");
		public void Report(string message) => Reported?.Invoke("test", message);
	}

	private sealed class Page
	{
		public Source Source { get; } = new();
		public Running Running { get; } = new();
		public List<JsonElement> Pushed { get; } = [];
		public EditorSession Session { get; }

		public Page()
		{
			Session = new(new Store(), "secret")
			{
				Services = new() { Devices = Source, Running = Running },
				Push = text =>
				{
					using var document = JsonDocument.Parse(text);
					lock (Pushed)
					{
						Pushed.Add(document.RootElement.Clone());
					}
				},
			};
			Session.Handle(Hello);
			Session.Handle(Get);
		}

		/// <summary>The types of what was pushed since the last call, with the device they are about.</summary>
		public string Take()
		{
			lock (Pushed)
			{
				var text = string.Join(' ', Pushed.Select(static message =>
					$"{message.GetProperty("type").GetString()}{(message.TryGetProperty("alias", out var alias) ? $":{alias.GetString()}" : "")}{(message.TryGetProperty("match", out var match) ? $":{match.GetString()}" : "")}"));
				Pushed.Clear();
				return text;
			}
		}
	}

	[Fact]
	public void The_page_hears_of_a_lost_device_and_gets_the_new_list_without_asking()
	{
		var page = new Page();
		Assert.Equal("", page.Take());

		page.Source.Plug();
		Assert.Equal("device.disconnected:stick devices.changed", page.Take());

		page.Source.Plug(Second);
		Assert.Equal("device.reconnected:stick:product devices.changed", page.Take());
	}

	[Fact]
	public void What_is_pushed_names_the_profile_and_has_the_list_of_devices()
	{
		var page = new Page();
		page.Source.Plug();

		JsonElement[] pushed;
		lock (page.Pushed)
		{
			pushed = [..page.Pushed];
		}

		Assert.Equal("test", pushed[0].GetProperty("profile").GetString());
		Assert.Equal("test", pushed[1].GetProperty("profile").GetString());
		Assert.Equal("ready", pushed[1].GetProperty("state").GetString());
		Assert.Equal("missing", pushed[1].GetProperty("devices")[0].GetProperty("match").GetString());
	}

	[Fact]
	public void Only_the_profile_that_runs_says_that_its_device_works_again()
	{
		var page = new Page { Running = { Runs = true } };
		page.Source.Plug();
		Assert.Equal("device.disconnected:stick devices.changed", page.Take());

		// The app sees the device, but the profile has not read it yet.
		page.Source.Plug(First);
		Assert.Equal("devices.changed", page.Take());

		page.Running.Report(RunnerMessage.DeviceEvent(new() { Kind = DeviceEventKind.Reconnected, Aliases = ["stick"], Match = DeviceRebind.Exact }));
		Assert.Equal("device.reconnected:stick:exact", page.Take());
	}

	[Fact]
	public void A_message_of_the_running_profile_gets_the_id_of_its_profile()
	{
		var page = new Page();
		page.Running.Report(RunnerMessage.DeviceEvent(new() { Kind = DeviceEventKind.Lost, Aliases = ["stick"] }));

		JsonElement message;
		lock (page.Pushed)
		{
			message = Assert.Single(page.Pushed);
		}

		Assert.Equal("device.disconnected", message.GetProperty("type").GetString());
		Assert.Equal("test", message.GetProperty("profile").GetString());
		Assert.Equal("stick", message.GetProperty("alias").GetString());
	}

	[Fact]
	public void Two_candidates_are_a_question_with_both_and_the_answer_goes_to_the_running_profile()
	{
		var page = new Page();
		page.Source.Plug();
		page.Take();

		page.Source.Plug(First, Second);
		JsonElement question;
		lock (page.Pushed)
		{
			question = page.Pushed[0];
		}

		Assert.Equal("device.needsChoice", question.GetProperty("type").GetString());
		Assert.Equal(["stick"], question.GetProperty("aliases").EnumerateArray().Select(static alias => alias.GetString()));
		Assert.Equal([First, Second], question.GetProperty("candidates").EnumerateArray().Select(static device => device.GetProperty("instanceGuid").GetString()));

		var reply = page.Session.Handle($$"""{ "type": "device.assign", "id": 3, "profile": "test", "alias": "stick", "instanceGuid": "{{Second}}" }""");

		Assert.Contains("\"reply\"", reply, StringComparison.Ordinal);
		Assert.Equal([$"test stick {Second}"], page.Running.Assigned);
		Assert.Contains("request.invalid", page.Session.Handle("""{ "type": "device.assign", "id": 4, "profile": "test", "alias": "stick" }"""), StringComparison.Ordinal);
	}

	[Fact]
	public void A_page_that_is_closed_no_longer_listens()
	{
		var page = new Page();
		Assert.Equal(1, page.Source.Listeners);

		page.Session.Dispose();

		Assert.Equal(0, page.Source.Listeners);
	}

	[Fact]
	public void A_hint_makes_the_source_look_anew_once_the_devices_have_settled()
	{
		var clock = new ManualTimers();
		var reads = 0;
		var source = new CachedDeviceSource(() => Task.FromResult(List(Enumerable.Repeat(First, Interlocked.Increment(ref reads)).ToArray())), FromHours(1), clock);
		var changed = 0;
		source.Changed += () => changed++;
		Assert.Single(source.ReadAsync().GetAwaiter().GetResult().Devices!.Value);

		source.MayHaveChanged();
		clock.Pass(FromMilliseconds(200));
		source.MayHaveChanged();
		clock.Pass(FromMilliseconds(200));
		Assert.Equal(0, changed);
		Assert.Single(source.ReadAsync().GetAwaiter().GetResult().Devices!.Value);

		clock.Pass(FromMilliseconds(100));
		Assert.Equal(1, changed);
		Assert.Equal(2, source.ReadAsync().GetAwaiter().GetResult().Devices!.Value.Length);
	}

	[Fact]
	public void The_choice_of_a_device_survives_the_way_to_the_profile()
	{
		var instance = new Guid(Second);

		Assert.Equal(("left stick", instance), RunnerMessage.ParseAssign(RunnerMessage.AssignLine("left stick", instance)));
		Assert.Null(RunnerMessage.ParseAssign(RunnerMessage.StopCommand));
		Assert.Null(RunnerMessage.ParseAssign("assign nonsense stick"));
	}

	[Fact]
	public void What_a_profile_says_about_a_device_is_a_message_for_the_editor()
	{
		var text = RunnerMessage.DeviceEvent(new()
		{
			Kind = DeviceEventKind.NeedsChoice,
			Aliases = ["left", "right"],
			Candidates = [new() { ProductName = "Stick", ProductGuid = new(StickProduct), InstanceGuid = new(First) }],
		});

		using var message = JsonDocument.Parse(text);
		Assert.Equal("device.needsChoice", message.RootElement.GetProperty("type").GetString());
		Assert.Equal(2, message.RootElement.GetProperty("aliases").GetArrayLength());
		Assert.Equal(First, message.RootElement.GetProperty("candidates")[0].GetProperty("instanceGuid").GetString());
	}

	[Fact]
	public void A_profile_starts_without_a_device_and_uses_it_when_it_appears()
	{
		using var fakes = new FakeDeviceManager();
		var output = fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddAxis(Axis.Rz).AddButtons(16).Build();
		using var board = new FakePlugBoard();
		var stick = board.Add("Stick", new(StickProduct));
		board.Unplug(stick);
		var json = ProfileTestData.Json(ProfileTestData.AxisRoute()).Replace(
			"\"name\": \"Right stick\",",
			"""
			"name": "Right stick", "axes": { "x": { "neutral": { "kind": "value", "value": -0.5 } } },
			""", StringComparison.Ordinal);
		List<string> said = [];

		using var profile = ProfileRuntime.Build(ProfileTestData.Load(json), board, fakes.OutputDeviceFactory);
		profile.DeviceChanged += change =>
		{
			lock (said)
			{
				said.Add($"{change.Kind}:{string.Join('+', change.Aliases)}");
			}
		};
		Assert.Equal(["stick"], profile.MissingDevices);
		using var stop = new CancellationTokenSource();
		var running = Task.Run(() => profile.Run(stop.Token));
		try
		{
			// The axis stands where the profile says that it rests.
			Until(() => Math.Abs(output.GetAxisValue(Axis.X) + 0.5) < 0.001);

			stick.Axes[Axis.X] = 0.25;
			board.PlugIn(stick);
			Until(() => Has("Reconnected:stick"));
			Until(() => Math.Abs(output.GetAxisValue(Axis.X) - 0.25) < 0.001);

			board.Unplug(stick);
			Until(() => Has("Lost:stick"));
			Until(() => Math.Abs(output.GetAxisValue(Axis.X) + 0.5) < 0.001);
		}
		finally
		{
			stop.Cancel();
			running.Wait(FromSeconds(5));
		}

		bool Has(string text)
		{
			lock (said)
			{
				return said.Contains(text);
			}
		}
	}

	private static void Until(Func<bool> isTrue)
	{
		var end = Environment.TickCount64 + 5000;
		while (!isTrue())
		{
			Assert.True(Environment.TickCount64 < end, "It didn't happen within five seconds.");
			Thread.Sleep(5);
		}
	}
}

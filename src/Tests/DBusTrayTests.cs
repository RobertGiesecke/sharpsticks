using SharpSticks.App;
using SharpSticks.Profiles;
using Tmds.DBus.Protocol;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The tray icon for Linux as a desktop sees it: a made-up bus and a made-up desktop, and real messages between them.</summary>
public sealed class DBusTrayTests : IAsyncLifetime
{
	private readonly string _Folder = Path.Combine(Path.GetTempPath(), $"sharpsticks-tray-{Guid.NewGuid():N}");
	private readonly FakeBus _Bus = new();
	private readonly Desktop _Desktop;
	private readonly ProfileAutomationTests.Programs _Programs = new();
	private readonly ProfileAutomationTests.Runs _Runs = new();
	private readonly ProfileCatalog _Catalog;
	private readonly ProfileAutomation _Automation;
	private readonly TrayEditor _Editor = new(new() { HasEditor = false }, static () => throw new InvalidOperationException("It has no editor."));
	private readonly Login _Login = new();
	private DBusTray? _Tray;
	private int _Quits;
	private PackageRequests? _Requests;

	private sealed class Login : IStartAtLogin
	{
		public bool IsEnabled { get; set; }
	}

	public DBusTrayTests()
	{
		Directory.CreateDirectory(_Folder);
		Write("black", "Black & White", """ "activation": { "programs": ["InTheBlack.exe"] }, """);
		Write("hand", "By_Hand", string.Empty);
		_Desktop = new(_Bus.Address);
		_Catalog = new(_Folder);
		_Automation = new(_Catalog.Read, _Runs, _Programs, new AppSettingsInMemory(), new ProfileAutomationTests.ManualClock());
	}

	private void Write(string id, string name, string activation) => File.WriteAllText(Path.Combine(_Folder, $"{id}.json"),
		Json(ButtonRoute).Replace("\"id\": \"test\",", $"\"id\": \"{id}\", {activation}").Replace("\"name\": \"Test profile\"", $"\"name\": \"{name}\""));

	public async ValueTask InitializeAsync()
	{
		_Automation.Start();
		await _Automation.LookAsync();
		await _Desktop.ConnectAsync();
	}

	public ValueTask DisposeAsync()
	{
		_Tray?.Dispose();
		_Desktop.Dispose();
		_Bus.Dispose();
		_Automation.Dispose();
		_Editor.Dispose();
		Directory.Delete(_Folder, recursive: true);
		return ValueTask.CompletedTask;
	}

	private async Task StartAsync()
	{
		var menu = new TrayMenu(_Catalog, _Runs, _Editor, _Login, _Automation) { Requests = _Requests, Start = static _ => Task.CompletedTask, Quit = () => _Quits++ };
		_Tray = await DBusTray.ConnectAsync(_Bus.Address, menu, static () => false);
		Assert.NotNull(_Tray);
		_Automation.Changed += _Tray.Refresh;
	}

	private static Task UntilAsync(Func<bool> isSo) => UntilAsync(() => Task.FromResult(isSo()));

	/// <summary>
	/// After an answer of the bus, a test goes on inside what reads that connection. So it must not block while it waits for another one,
	/// which would never come.
	/// </summary>
	private static async Task UntilAsync(Func<Task<bool>> isSo)
	{
		for (var waited = TimeSpan.Zero; !await isSo().WaitAsync(Patience.Limit); waited += TimeSpan.FromMilliseconds(10))
		{
			Assert.True(waited < Patience.Limit, "It took too long.");
			await Task.Delay(10, TestContext.Current.CancellationToken);
		}
	}

	[Fact]
	public async Task ADesktopWithATray_GetsTheIcon_AndReadsItsPropertiesAsPixels()
	{
		await _Desktop.ShowTrayAsync();
		await StartAsync();
		await UntilAsync(() => _Desktop.Items.Count == 1);

		var all = await _Desktop.PropertiesAsync("/StatusNotifierItem", "org.kde.StatusNotifierItem");
		Assert.Equal("SharpSticks", all["Title"].GetString());
		Assert.Equal("Active", all["Status"].GetString());
		Assert.True(all["ItemIsMenu"].GetBool());
		Assert.Equal("/MenuBar", all["Menu"].GetObjectPathAsString());
		Assert.Equal("SharpSticks: no profile running", all["ToolTip"].GetItem(2).GetString());
		var pictures = all["IconPixmap"];
		Assert.Equal(7, pictures.Count);
		Assert.Equal(16, pictures.GetItem(0).GetItem(0).GetInt32());
		Assert.Equal(16 * 16 * 4, pictures.GetItem(0).GetItem(2).GetArray<byte>().Length);
		Assert.Equal("SharpSticks", (await _Desktop.PropertyAsync("/StatusNotifierItem", "org.kde.StatusNotifierItem", "Title")).GetString());
	}

	[Fact]
	public async Task ATrayThatComesLater_OrAgain_GetsTheIconToo()
	{
		await StartAsync();
		Assert.False(_Tray!.IsShown);

		await _Desktop.ShowTrayAsync();
		await UntilAsync(() => _Desktop.Items.Count == 1 && _Tray.IsShown);
		// As when the panel of the desktop is started again.
		await _Desktop.HideTrayAsync();
		await UntilAsync(() => !_Tray.IsShown);
		await _Desktop.ShowTrayAsync();
		await UntilAsync(() => _Desktop.Items.Count == 2 && _Tray.IsShown);
		Assert.Equal(_Desktop.Items[0], _Desktop.Items[1]);
	}

	[Fact]
	public async Task TheMenu_IsTheOneOfWindows_WithItsMarks()
	{
		await _Desktop.ShowTrayAsync();
		await StartAsync();
		await UntilAsync(() => _Desktop.Items.Count == 1);

		Assert.Equal(
		[
			"[ ] Black & White (waiting for InTheBlack.exe)", "[ ] By__Hand", "-", "[x] _Automatic", "(_Stop profile)", "-",
			"(Open _editor (started with --no-editor))", "(Se_ttings)", "_Open profile folder", "[ ] Start at _login", "-", "_Quit",
		], await _Desktop.MenuAsync());
	}

	[Fact]
	public async Task ExtensionsThatNobodyHasAllowed_AreAskedAboutBesideTheirLine()
	{
		var builds = new PackageRequestTests.Permissions();
		using var requests = _Requests = new(builds, _Catalog);
		builds.Tell("hand");
		await _Desktop.ShowTrayAsync();
		await StartAsync();
		await UntilAsync(() => _Desktop.Items.Count == 1);

		Assert.Equal(
		[
			"Allow extensions for “By__Hand” >", "  (These packages haven’t run on this PC yet:)", "  (Contoso.Lights 1.2.0, from nuget.org)",
			"  (My.Code has code on this PC that SharpSticks didn’t create.)", "  (A package can do everything you can do on this PC,)", "  (and its code already runs while it is built.)",
			"  -", "  Allow this on this PC, and start “By__Hand”",
		], (await _Desktop.MenuAsync())[2..10]);

		await _Desktop.ClickAsync("Allow this on this PC, and start “By__Hand”");
		await UntilAsync(() => _Runs.Running is not null);
		Assert.Contains("start hand", _Runs.Log);
		Assert.Equal(2, builds.Agreed.Count);
		await UntilAsync(async () => (await _Desktop.MenuAsync())[2] == "-");
	}

	[Fact]
	public void TheVersionWithoutAnEditor_DoesNotSpeakOfOne()
	{
		using var editor = new TrayEditor(new() { HasEditor = false }, create: null);
		var menu = new TrayMenu(_Catalog, _Runs, editor, _Login, _Automation) { Start = static _ => Task.CompletedTask, Quit = static () => { } };
		Assert.DoesNotContain(menu.Read().Lines, static line => line.Command is TrayCommand.OpenEditor or TrayCommand.Settings || line.Text.Contains("editor"));
		Assert.Equal("SharpSticks is already running. Click this icon to pick a profile.", editor.OnSecondStart(wantsEditor: false));
	}

	[Fact]
	public async Task AClick_StartsTheProfile_AndTheDesktopHearsThatTheMenuIsAnotherOne()
	{
		await _Desktop.ShowTrayAsync();
		await StartAsync();
		await UntilAsync(() => _Desktop.Items.Count == 1);
		await _Desktop.MenuAsync();

		await _Desktop.ClickAsync("By__Hand");
		await UntilAsync(() => _Desktop.Updates > 0 && _Runs.Running is not null);
		Assert.Contains("start hand", _Runs.Log);
		await UntilAsync(async () => (await _Desktop.MenuAsync()) is ["[ ] Black & White (waiting for InTheBlack.exe)", "[x] By__Hand", "-", "[ ] _Automatic", "_Stop profile", ..]);
		var tip = (await _Desktop.PropertyAsync("/StatusNotifierItem", "org.kde.StatusNotifierItem", "ToolTip")).GetItem(2).GetString();
		Assert.Equal("SharpSticks: By_Hand", tip);

		await _Desktop.ClickAsync("_Stop profile", inGroup: true);
		await UntilAsync(() => _Runs.Running is null);
	}

	[Fact]
	public async Task AClickInAnOlderMenu_StillMeansTheSameProfile()
	{
		await _Desktop.ShowTrayAsync();
		await StartAsync();
		await UntilAsync(() => _Desktop.Items.Count == 1);
		await _Desktop.MenuAsync();

		// It comes first now, in the place of the other one.
		Write("air", "Air", string.Empty);
		Assert.True(await _Desktop.AboutToShowAsync());
		Assert.False(await _Desktop.AboutToShowAsync());
		await _Desktop.ClickAsync("By__Hand");
		await UntilAsync(() => _Runs.Log.Contains("start hand"));
		Assert.DoesNotContain("start air", _Runs.Log);
	}

	[Fact]
	public async Task StartAtLoginAndQuit_Work_AndAGrayLineDoesNothing()
	{
		await _Desktop.ShowTrayAsync();
		await StartAsync();
		await UntilAsync(() => _Desktop.Items.Count == 1);
		await _Desktop.MenuAsync();

		await _Desktop.ClickAsync("Start at _login");
		await UntilAsync(() => _Login.IsEnabled && _Desktop.Updates > 0);
		Assert.Contains("[x] Start at _login", await _Desktop.MenuAsync());
		await _Desktop.ClickAsync("_Stop profile");
		await _Desktop.ClickAsync("_Quit");
		await UntilAsync(() => _Quits == 1);
		Assert.Empty(_Runs.Log);
	}

	[Fact]
	public async Task ANotification_IsShown_WithoutMarkupOfItsOwn_AndSaysIfNobodyShowsIt()
	{
		await StartAsync();
		Assert.False(await _Tray!.NotifyAsync("Hunt", "no one is there"));

		await _Desktop.ShowNotificationsAsync();
		Assert.True(await _Tray.NotifyAsync("Hunt", "a < b & c"));
		Assert.Equal(("Hunt", "a &lt; b &amp; c", true), Assert.Single(_Desktop.Notifications));
	}

	[Fact]
	public async Task WithoutABus_ThereIsNoIcon_AndTheAppGoesOn()
	{
		var menu = new TrayMenu(_Catalog, _Runs, _Editor, _Login) { Start = static _ => Task.CompletedTask, Quit = static () => { } };
		Assert.Null(await DBusTray.ConnectAsync(null, menu, static () => true));
		_Bus.Dispose();
		Assert.Null(await DBusTray.ConnectAsync(_Bus.Address, menu, static () => true));
		Assert.Null(await DBusTray.ConnectAsync("nonsense", menu, static () => true));
	}

	[Theory]
	[InlineData("&Quit", "_Quit")]
	[InlineData("Stop a&ll", "Stop a_ll")]
	[InlineData("A && B_C", "A & B__C")]
	public void Letters_AreMarkedWithAnUnderscore(string text, string label) => Assert.Equal(label, DBusTrayMenu.Label(text));

	[Fact]
	public void TheIcon_HasClearCorners_AndColorInTheMiddle()
	{
		var images = IconImages.OfThisProgram(largest: 64);
		Assert.Equal([16, 20, 24, 32, 40, 48, 64], images.Select(static image => image.Size));
		Assert.All(images, static image =>
		{
			Assert.Equal(image.Size * image.Size * 4, image.Rgba.Length);
			Assert.Equal(0, image.Rgba[3]);
			Assert.Contains(image.Rgba.Chunk(4), static pixel => pixel[3] == 255);
		});
		Assert.Equal([4, 1, 2, 3], DBusTrayItem.ToArgb([1, 2, 3, 4]));
	}

	/// <summary>A desktop with a tray and notifications, as far as an icon can tell.</summary>
	private sealed class Desktop(string address) : IPathMethodHandler, IDisposable
	{
		private readonly DBusConnection _Connection = new(address);
		private Dictionary<string, int> _Ids = [];

		/// <summary>The names that icons gave.</summary>
		public List<string> Items { get; } = [];

		public List<(string Title, string Text, bool IsSilent)> Notifications { get; } = [];

		/// <summary>How often it heard that the menu is another one.</summary>
		public int Updates;

		public string Path => "/";
		public bool HandlesChildPaths => true;

		public async Task ConnectAsync()
		{
			await _Connection.ConnectAsync();
			_Connection.AddMethodHandler(this);
			await _Connection.AddMatchAsync(new MatchRule { Type = MessageType.Signal, Interface = "com.canonical.dbusmenu", Member = "LayoutUpdated" },
				(Notification _) => Interlocked.Increment(ref Updates));
		}

		public Task ShowTrayAsync() => _Connection.RequestNameAsync(DBusTray.WatcherName);
		public Task HideTrayAsync() => _Connection.ReleaseNameAsync(DBusTray.WatcherName);
		public Task ShowNotificationsAsync() => _Connection.RequestNameAsync(DBusTray.NotificationsName);

		public ValueTask HandleMethodAsync(MethodContext context)
		{
			var reader = context.Request.GetBodyReader();
			switch (context.Request.MemberAsString)
			{
				case "RegisterStatusNotifierItem":
				{
					Items.Add(reader.ReadString());
					using var writer = context.CreateReplyWriter(null!);
					context.Reply(writer.CreateMessage());
					break;
				}
				case "GetCapabilities":
				{
					using var writer = context.CreateReplyWriter("as");
					writer.WriteArray((string[])["body", "body-markup"]);
					context.Reply(writer.CreateMessage());
					break;
				}
				case "Notify":
				{
					reader.ReadString();
					reader.ReadUInt32();
					reader.ReadString();
					var (title, text) = (reader.ReadString(), reader.ReadString());
					reader.ReadArrayOfString();
					var hints = reader.ReadDictionaryOfStringToVariantValue();
					Assert.Equal(64, hints["image-data"].GetItem(0).GetInt32());
					Notifications.Add((title, text, hints["suppress-sound"].GetBool()));
					using var writer = context.CreateReplyWriter("u");
					writer.WriteUInt32(1);
					context.Reply(writer.CreateMessage());
					break;
				}
			}

			return ValueTask.CompletedTask;
		}

		public Task<Dictionary<string, VariantValue>> PropertiesAsync(string path, string from)
		{
			using var writer = _Connection.GetMessageWriter();
			writer.WriteMethodCallHeader(Items[^1], path, "org.freedesktop.DBus.Properties", "GetAll", "s", MessageFlags.None);
			writer.WriteString(from);
			return _Connection.CallMethodAsync(writer.CreateMessage(), static (message, _) => message.GetBodyReader().ReadDictionaryOfStringToVariantValue());
		}

		public Task<VariantValue> PropertyAsync(string path, string from, string name)
		{
			using var writer = _Connection.GetMessageWriter();
			writer.WriteMethodCallHeader(Items[^1], path, "org.freedesktop.DBus.Properties", "Get", "ss", MessageFlags.None);
			writer.WriteString(from);
			writer.WriteString(name);
			return _Connection.CallMethodAsync(writer.CreateMessage(), static (message, _) => message.GetBodyReader().ReadVariantValue());
		}

		private MessageWriter Menu(string member, string signature)
		{
			var writer = _Connection.GetMessageWriter();
			writer.WriteMethodCallHeader(Items[^1], "/MenuBar", "com.canonical.dbusmenu", member, signature, MessageFlags.None);
			return writer;
		}

		/// <summary>A line with a mark begins with brackets, one that is gray is in parentheses.</summary>
		public async Task<string[]> MenuAsync()
		{
			MessageBuffer message;
			using (var writer = Menu("GetLayout", "iias"))
			{
				writer.WriteInt32(0);
				writer.WriteInt32(-1);
				writer.WriteArray(Array.Empty<string>());
				message = writer.CreateMessage();
			}

			var lines = await _Connection.CallMethodAsync(message, static (answer, _) =>
			{
				var reader = answer.GetBodyReader();
				Assert.True(reader.ReadUInt32() > 0);
				reader.AlignStruct();
				Assert.Equal(0, reader.ReadInt32());
				Assert.Equal("submenu", reader.ReadDictionaryOfStringToVariantValue()["children-display"].GetString());
				return reader.ReadArrayOfVariantValue();
			});
			_Ids = [];
			return [..lines.SelectMany(line => Lines(line, string.Empty))];

			IEnumerable<string> Lines(VariantValue line, string indent)
			{
				yield return indent + Describe(line);
				var more = line.GetItem(2);
				for (var index = 0; index < more.Count; index++)
				{
					foreach (var text in Lines(more.GetItem(index), indent + "  "))
					{
						yield return text;
					}
				}
			}

			string Describe(VariantValue line)
			{
				var all = line.GetItem(1).GetDictionary<string, VariantValue>();
				if (all.ContainsKey("type"))
				{
					return "-";
				}

				var label = all["label"].GetString();
				_Ids[label] = line.GetItem(0).GetInt32();
				var text = all.TryGetValue("toggle-state", out var state) ? $"[{(state.GetInt32() == 1 ? 'x' : ' ')}] {label}" : label;
				return all["enabled"].GetBool() ? all.ContainsKey("children-display") ? $"{text} >" : text : $"({text})";
			}
		}

		/// <summary>The number of the line is from when the menu was read last.</summary>
		public async Task ClickAsync(string label, bool inGroup = false)
		{
			MessageBuffer message;
			using (var writer = inGroup ? Menu("EventGroup", "a(isvu)") : Menu("Event", "isvu"))
			{
				var start = inGroup ? writer.WriteArrayStart(DBusType.Struct) : default;
				if (inGroup)
				{
					writer.WriteStructureStart();
				}

				writer.WriteInt32(_Ids[label]);
				writer.WriteString("clicked");
				writer.WriteVariantInt32(0);
				writer.WriteUInt32(0);
				if (inGroup)
				{
					writer.WriteArrayEnd(start);
				}

				message = writer.CreateMessage();
			}

			await _Connection.CallMethodAsync(message);
		}

		public Task<bool> AboutToShowAsync()
		{
			using var writer = Menu("AboutToShow", "i");
			writer.WriteInt32(0);
			return _Connection.CallMethodAsync(writer.CreateMessage(), static (message, _) => message.GetBodyReader().ReadBool());
		}

		public void Dispose() => _Connection.Dispose();
	}
}

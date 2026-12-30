using System.Globalization;
using SharpSticks.App;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using SharpSticks.Testing;
using SharpSticks.Tests.EditorPages;
using static SharpSticks.Tests.JoinedLibraryTests;

namespace SharpSticks.Tests;

/// <summary>What the icon in the tray starts after two device libraries became one. The process is made up, but it is told what to run as the real one is.</summary>
public sealed class JoinedLibraryStartTests : IAsyncDisposable
{
	private static readonly Axis[] _Axes = [Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz, Axis.Slider1, Axis.Slider2];
	private static readonly int[] _Buttons = [1, 2, 71, 72, 79, 80];
	private static readonly int[] _Pressed = [1, 2, 6, 11, 18, 20];

	/// <summary>One of its routes reads the twist with a scale of its own, so somebody has to choose.</summary>
	private static readonly ProfileDocument _NeedsChoice = Racing with
	{
		Routes = [..Racing.Routes!.Value.Select(static route => route is AxisRouteDto { Id: "yaw" } yaw ? yaw with { Scale = 0.5 } : route)],
	};

	private readonly DirectoryInfo _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-");
	private readonly List<string> _Played = [];
	private readonly ProfileSupervisor _Supervisor;
	private readonly ProfileStore _Store;
	private readonly EditorServices _Services;

	public JoinedLibraryStartTests()
	{
		_Supervisor = new(command =>
		{
			_Played.Add(Played(LoadedProfile.Load(command.Path, command.DeviceFolder)));
			return new CustomBuildTestBase.Runner();
		}, null);
		_Store = new(new ProfileCatalog(_Folder.FullName), () => _Supervisor.Running);
		_Services = new() { Status = _Supervisor };
	}

	public async ValueTask DisposeAsync()
	{
		await _Supervisor.DisposeAsync();
		_Folder.Delete(recursive: true);
	}

	private void Write(ProfileDocument racing)
	{
		File.WriteAllText(Path.Combine(_Folder.FullName, Kept), TextOf(KeptOnes));
		File.WriteAllText(Path.Combine(_Folder.FullName, Other), TextOf(OtherOnes));
		foreach (var profile in (ProfileDocument[])[Follower("Flight"), Follower("Training"), racing])
		{
			File.WriteAllText(Path.Combine(_Folder.FullName, $"{profile.Id}.sharpsticks.json"), ProfileJson.Write(profile));
		}

		Assert.Equal(Kept, _Store.LibraryFile());
	}

	/// <summary>A click on the profile in the menu, and another one that stops it.</summary>
	private async Task StartAsync()
	{
		var count = _Played.Count;
		await _Supervisor.SwitchToAsync(_Store.Find("racing")!).WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		Assert.Equal((count + 1, "racing"), (_Played.Count, _Supervisor.Running?.Id));
	}

	private Task StopAsync() => _Supervisor.StopAsync().WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);

	private void Join()
	{
		using var session = new EditorSession(_Store, "secret", new SupervisorControl(_Store, _Supervisor)) { Services = _Services };
		session.Handle(EditorHello.Text);
		var reply = System.Text.Json.JsonElement.Parse(session.Handle($$"""{ "type": "library.join", "id": 7, "keep": "{{Kept}}" }""")!);
		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Empty(reply.GetProperty("failed").EnumerateArray());
		Assert.Equal((Kept, Other), (_Store.LibraryFile(), Assert.Single(_Store.JoinedLibraries())));
	}

	private string FileOfRacing() => ProfileJson.Parse(_Store.Read("racing")!).DeviceFile!;

	/// <summary>Closing waits for all that is being saved, so this is what the app has done by then.</summary>
	private void Settle()
	{
		using var saver = new ProfileSaver(_Store, _Services);
	}

	[Fact]
	public async Task UntilSomebodyHasChosen_ItRunsAsBefore()
	{
		Write(_NeedsChoice);
		await StartAsync();
		await StopAsync();
		Join();
		Assert.NotNull(_Store.ReadDraft("racing", BranchList.MainId));

		await StartAsync();
		await StopAsync();

		// And after the app itself was started again.
		Settle();
		_Store.Refresh();
		await StartAsync();
		Assert.Equal(Other, FileOfRacing());
		Assert.Single(_Played.Distinct());
	}

	[Fact]
	public async Task WhileItRuns_WithAChoice_ItRunsAsBeforeAfterAStop()
	{
		Write(_NeedsChoice);
		await StartAsync();
		using (new ProfileSaver(_Store, _Services))
		{
			Join();
			await StopAsync();
		}

		Settle();
		Assert.Equal(Other, FileOfRacing());
		await StartAsync();
		Assert.Single(_Played.Distinct());
	}

	/// <summary>Edits of a profile that runs become the profile when it stops, and so does this. The question has said which routes behave differently.</summary>
	[Fact]
	public async Task WhileItRuns_WithNothingToChoose_ItFollowsTheLibraryAfterAStop()
	{
		Write(Racing);
		await StartAsync();
		Join();
		Assert.Equal(Other, FileOfRacing());
		await StopAsync();
		Settle();
		Assert.Equal(Kept, FileOfRacing());

		await StartAsync();
		var (before, after) = (Columns(_Played[0]), Columns(_Played[1]));
		Assert.Equal([Array.IndexOf(_Axes, Axis.Z)], Enumerable.Range(0, before.Length).Where(column => before[column] != after[column]));
	}

	private static string[] Columns(string played)
	{
		var rows = played.Split('\n').Select(static row => row.Split(' ')).ToList();
		return [..Enumerable.Range(0, rows[0].Length).Select(column => string.Join(' ', rows.Select(row => row[column])))];
	}

	/// <summary>What a profile sends while somebody uses the made-up hardware, always in the same way. A row for each frame.</summary>
	private static string Played(LoadedProfile profile)
	{
		using var fakes = new FakeDeviceManager();
		var products = EditorProfiles.Connected.Devices!.Value.Select(static device => device.ProductGuid).ToList();
		var inputs = Enumerable.Range(0, products.Count).Select(number =>
		{
			var device = fakes.AddInputDevice($"Device {number}", deviceId: number);
			foreach (var axis in _Axes)
			{
				device.AddAxis(axis);
			}

			return device.AddButtons(32).Build();
		}).ToArray();
		var vjoy = fakes.AddOutputDevice();
		foreach (var axis in _Axes)
		{
			vjoy.AddAxis(axis);
		}

		var output = vjoy.AddButtons(128).Build();
		var compiled = ProfileCompiler.Compile(profile, profile.Devices.ToDictionary(static device => device.Key, device => products.IndexOf(device.Value.Identities!["windows"].ProductGuid)));
		using var runtime = fakes.BuildRuntime(new()
		{
			Name = "test", ConnectedDevices = fakes.InputDevices, InputSynthesizer = new FakeInputSynthesizer(), MainLayer = compiled.MainLayer, Layers = [..compiled.Layers], Routes = [..compiled.Routes],
		});
		var random = new Random(1);
		var rows = new List<string>();
		for (var frame = 0; frame < 400; frame++)
		{
			var input = inputs[random.Next(inputs.Length)];
			input.SetAxisValue(_Axes[random.Next(_Axes.Length)], random.NextDouble() * 2 - 1);
			input.SetButtonState(_Pressed[random.Next(_Pressed.Length)], random.Next(2) == 0);
			runtime.ProcessWithDefaultFrameTime();
			rows.Add(string.Join(' ', _Axes.Select(axis => output.GetAxisValue(axis).ToString("R", CultureInfo.InvariantCulture)).Concat(_Buttons.Select(button => output.GetButtonState(button) ? "1" : "0"))));
		}

		Assert.InRange(rows.Distinct().Count(), 100, 400);
		return string.Join('\n', rows);
	}
}
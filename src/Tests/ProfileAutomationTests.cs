using SharpSticks.App;
using SharpSticks.InputSynthesis;
using SharpSticks.LinuxNative;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Programs start, pause and stop profiles (library design, section 6c). No program and no profile really runs here.</summary>
public sealed class ProfileAutomationTests : IDisposable
{
	internal sealed class Programs : IProgramWatch
	{
		private readonly HashSet<string> _Running = new(StringComparer.OrdinalIgnoreCase);
		private string? _Focused;

		public bool FocusKnown { get; set; } = true;
		public event Action? Changed;
		public IReadOnlyCollection<string> Watched { get; private set; } = [];

		public void Watch(IReadOnlyCollection<string> programs) => Watched = programs;
		public bool IsRunning(string program) => _Running.Any(running => ProgramNames.IsMeant(program, running));
		public bool IsFocused(string program) => _Focused is not null && ProgramNames.IsMeant(program, _Focused);
		public ImmutableArray<string> Running() => [.._Running.Select(static name => name + ".exe")];

		public void Start(string program, bool focus = true)
		{
			_Running.Add(ProgramNames.Key(program));
			_Focused = focus ? program : _Focused;
			Changed?.Invoke();
		}

		public void End(string program)
		{
			_Running.Remove(ProgramNames.Key(program));
			_Focused = _Focused is not null && ProgramNames.AreEqual(_Focused, program) ? null : _Focused;
			Changed?.Invoke();
		}

		public void Focus(string? program)
		{
			_Focused = program;
			Changed?.Invoke();
		}

		public void Dispose()
		{
		}
	}

	/// <summary>Time that only the test moves. Its timers never fire: the test looks again itself.</summary>
	internal sealed class ManualClock : TimeProvider
	{
		private DateTimeOffset _Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

		public override DateTimeOffset GetUtcNow() => _Now;
		public void Advance(TimeSpan time) => _Now += time;
		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new Never();

		private sealed class Never : ITimer
		{
			public bool Change(TimeSpan dueTime, TimeSpan period) => true;

			public void Dispose()
			{
			}

			public ValueTask DisposeAsync() => ValueTask.CompletedTask;
		}
	}

	internal sealed class Runs : IProfileRuns
	{
		public ProfileEntry? Running { get; private set; }
		public RunSteering Steering { get; private set; }
		public List<string> Log { get; } = [];
		public string? FailsFor { get; set; }
		public bool IsPausedByButton { get; private set; }

		/// <summary>The button that pauses the running profile is pressed, or let go.</summary>
		public void PauseButton(bool isOn)
		{
			IsPausedByButton = isOn;
			Changed?.Invoke();
		}

		public event Action? Changed;
		public event Action<ProfileEntry, string>? Failed;
		public event Action<ProfileEntry, string>? StateLost;
		public ImmutableArray<ProfileEntry> Paused { get; private set; } = [];

		/// <summary>Happens while somebody asks whether a profile is ready.</summary>
		public Action<ProfileEntry>? WhenAsked { get; set; }

		public bool IsReady(ProfileEntry entry)
		{
			WhenAsked?.Invoke(entry);
			return true;
		}

		public void Fail(ProfileEntry entry, string text) => Failed?.Invoke(entry, text);

		private readonly Dictionary<string, RunObstacle> _Obstacles = [];

		public void Fail(ProfileEntry entry, RunObstacle obstacle)
		{
			_Obstacles[entry.Path] = obstacle;
			Fail(entry, obstacle.ToText());
		}

		public RunObstacle? ObstacleOf(ProfileEntry entry) => _Obstacles.GetValueOrDefault(entry.Path);

		/// <summary>The id of a profile whose output another program has.</summary>
		public string? RefusedFor { get; set; }

		public Task<string?> PauseAndSwitchToAsync(ProfileEntry entry, RunSteering steering)
		{
			if (Running is { } running)
			{
				Log.Add($"pause {running.Id}");
				Paused = [running, ..Paused];
				Running = null;
			}

			if (entry.Id == RefusedFor)
			{
				Log.Add($"refuse {entry.Id}");
				return Task.FromResult<string?>("vJoy device 1 is in use.");
			}

			_ = SwitchToAsync(entry, steering);
			return Task.FromResult<string?>(null);
		}

		public Task StopAsync(ProfileEntry entry)
		{
			if (entry == Running)
			{
				return StopAsync();
			}

			Log.Add($"stop {entry.Id}");
			Paused = Paused.Remove(entry);
			Changed?.Invoke();
			return Task.CompletedTask;
		}

		public void Lose(ProfileEntry entry, string text) => StateLost?.Invoke(entry, text);

		public Task<string?> SwitchToAsync(ProfileEntry entry, RunSteering steering)
		{
			var isPaused = Paused.Contains(entry);
			Paused = Paused.Remove(entry);
			return SwitchToAsync(entry, steering, isPaused ? "go on" : "start");
		}

		private Task<string?> SwitchToAsync(ProfileEntry entry, RunSteering steering, string how)
		{
			if (entry.Id == FailsFor)
			{
				Running = null;
				Log.Add($"fail {entry.Id}");
				Failed?.Invoke(entry, "It has problems.");
				return Task.FromResult<string?>(null);
			}

			Running = entry;
			Steering = steering;
			Log.Add($"{how} {entry.Id}{Text(steering)}");
			Changed?.Invoke();
			return Task.FromResult<string?>(null);
		}

		public Task StopAsync()
		{
			Log.Add($"stop {Running?.Id}");
			Running = null;
			Steering = default;
			Changed?.Invoke();
			return Task.CompletedTask;
		}

		public void Steer(RunSteering steering)
		{
			Steering = steering;
			Log.Add($"steer {Running?.Id}{Text(steering)}");
		}

		private static string Text(RunSteering steering) =>
			(steering.IsPaused ? " paused" : string.Empty) + (steering.HoldsInputBack ? " held" : string.Empty);
	}

	private readonly Programs _Programs = new();
	private readonly Runs _Runs = new();
	private readonly AppSettingsInMemory _Settings = new();
	private readonly ManualClock _Clock = new();
	private readonly List<ProfileEntry> _Profiles = [];
	private readonly List<string> _Said = [];
	private readonly ProfileAutomation _Automation;

	public ProfileAutomationTests()
	{
		_Automation = new(() => [.._Profiles], _Runs, _Programs, _Settings, _Clock) { Say = _Said.Add };
		Add("black", "InTheBlack.exe");
		Add("hand");
	}

	public void Dispose() => _Automation.Dispose();

	private void Add(string id, string? program = null, bool pauses = true, bool editor = true) =>
		_Profiles.Add(new($"{id}.json", id, true, id)
		{
			Activation = program is null
				? null
				: new()
				{
					Programs = [program],
					WhenUnfocused = pauses ? null : UnfocusedBehavior.KeepRunning,
					RunWhileEditorFocused = editor ? null : false,
				},
		});

	/// <summary>Everything that was asked for is done when this returns: the fakes don't wait.</summary>
	private void Settle() => _Automation.LookAsync().GetAwaiter().GetResult();

	private void Begin()
	{
		_Automation.Start();
		Settle();
	}

	private ProfileRunState State(string id) => _Automation.StatusOf(id).State;

	/// <summary>It still runs, and its program is in front. If that is why it is paused, its button says nothing more.</summary>
	[Fact]
	public void AProfileThatItsButtonPauses_SaysSo()
	{
		_Programs.Start("InTheBlack.exe");
		_Programs.Focus("InTheBlack.exe");
		Begin();
		Assert.False(_Automation.StatusOf("black").IsPausedByButton);
		_Runs.PauseButton(true);
		Settle();
		var status = _Automation.StatusOf("black");
		Assert.Equal((ProfileRunState.Running, true), (status.State, status.IsPausedByButton));

		_Programs.Focus("notepad.exe");
		Settle();
		_Clock.Advance(TimeSpan.FromSeconds(5));
		Settle();
		status = _Automation.StatusOf("black");
		Assert.Equal((ProfileRunState.Paused, false), (status.State, status.IsPausedByButton));

		_Programs.Focus("InTheBlack.exe");
		_Runs.PauseButton(false);
		Settle();
		Assert.False(_Automation.StatusOf("black").IsPausedByButton);
	}

	/// <summary>A profile isn't tried again before its file changes. But here the PC was the reason, and that can be set up while the app runs.</summary>
	[Theory]
	[InlineData("black")]
	[InlineData("hand")]
	public void AProfileThatWasNotAllowedItsStick_CanStart_AsSoonAsItIs(string id)
	{
		var canMakeSticks = false;
		using var automation = new ProfileAutomation(() => [.._Profiles], _Runs, _Programs, _Settings, _Clock) { CanMakeSticks = () => canMakeSticks };
		automation.Start();
		_Runs.Fail(_Profiles.Single(profile => profile.Id == id), UinputAccess.Explain(UinputAccess.NoPermission, "/opt/sharpsticks"));
		_Programs.Start("InTheBlack.exe");
		automation.LookAsync().GetAwaiter().GetResult();
		var status = automation.StatusOf(id);
		Assert.Equal((ProfileRunState.Blocked, true), (status.State, status.NeedsSetup));
		Assert.Equal(("SharpSticks can’t make virtual sticks yet.", "Your profiles can’t run until that is allowed.", "\"/opt/sharpsticks\" setup uinput --yes"), (status.Reason, status.Explanation, status.Command));

		canMakeSticks = true;
		automation.LookAsync().GetAwaiter().GetResult();
		// The one with a program starts by itself, because that runs.
		Assert.Equal(id == "black" ? ProfileRunState.Running : ProfileRunState.Stopped, automation.StatusOf(id).State);
	}

	/// <summary>Otherwise it would start and fail again and again.</summary>
	[Fact]
	public void IfSticksAreAllowed_TheSameFailure_IsNotTriedAgain()
	{
		Begin();
		_Runs.Fail(_Profiles[0], UinputAccess.Explain(UinputAccess.NoPermission, "/opt/sharpsticks"));
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal(ProfileRunState.Blocked, State("black"));
		Assert.Empty(_Runs.Log);
	}

	/// <summary>Its build ends with an error right after it was decided that it is to run. The user has been told that already.</summary>
	[Fact]
	public void AProfileThatFailsWhileItIsAboutToStart_IsNotTriedAnyway()
	{
		var hasFailed = false;
		_Runs.WhenAsked = entry =>
		{
			if (!hasFailed)
			{
				hasFailed = true;
				_Runs.Fail(entry, "Pitch.cs(3): ; expected");
			}
		};
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal((ProfileRunState.Blocked, "Pitch.cs(3): ; expected"), (State("black"), _Automation.StatusOf("black").Reason));
		Assert.Empty(_Runs.Log);
	}

	[Fact]
	public void WhenNoProgramFits_TheChosenProfileRuns_AndMakesRoomForOneWithAProgram()
	{
		_Automation.SetWhenNoProgramFits("HAND");
		Begin();
		Assert.Equal(["start hand"], _Runs.Log);
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal((ProfileRunState.Running, ProfileRunState.Stopped), (State("black"), State("hand")));

		// Its program runs, it is only not in front. So it is paused, and the other one doesn't come back.
		_Programs.Focus("browser.exe");
		_Clock.Advance(TimeSpan.FromMinutes(1));
		Settle();
		Assert.Equal((ProfileRunState.Paused, ProfileRunState.Stopped), (State("black"), State("hand")));
		_Programs.End("InTheBlack.exe");
		Settle();
		Settle();
		Assert.Equal((ProfileRunState.Running, true), (State("hand"), _Automation.IsAutomatic));
		_Automation.SetWhenNoProgramFits(null);
		Settle();
		Assert.Null(_Runs.Running);
	}

	[Fact]
	public void TheProfileForNoProgram_StoppedByHand_StaysSo_UntilAProgramHasRun()
	{
		_Automation.SetWhenNoProgramFits("hand");
		Begin();
		_Automation.StopByHandAsync().GetAwaiter().GetResult();
		Settle();
		Assert.Null(_Runs.Running);
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
		_Programs.End("InTheBlack.exe");
		Settle();
		Settle();
		Assert.Equal(ProfileRunState.Running, State("hand"));
	}

	[Fact]
	public void AProfileForNoProgram_ThatIsGone_DoesNoHarm()
	{
		_Automation.SetWhenNoProgramFits("gone");
		Begin();
		Assert.Null(_Runs.Running);
	}

	[Fact]
	public void AProgramWithAFolder_FitsOnlyThere()
	{
		Add("one", "one/Game.exe");
		Begin();
		_Programs.Start("C:\\two\\Game.exe");
		Settle();
		Assert.Null(_Runs.Running);
		_Programs.Start("C:\\Games\\one\\Game.exe");
		Settle();
		Assert.Equal(ProfileRunState.Running, State("one"));
	}

	[Fact]
	public void AProfile_WaitsForItsProgram_RunsWithIt_AndStopsWithIt()
	{
		Begin();
		Assert.Equal(ProfileRunState.Waiting, State("black"));
		Assert.Equal("InTheBlack.exe", _Automation.StatusOf("black").Program);
		Assert.Equal(ProfileRunState.Stopped, State("hand"));
		Assert.Equal(["InTheBlack.exe"], _Programs.Watched);

		_Programs.Start("inTheBlack");
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));

		_Programs.End("InTheBlack.exe");
		Settle();
		Assert.Equal(ProfileRunState.Waiting, State("black"));
		Assert.Equal(["start black", "stop black"], _Runs.Log);
	}

	[Fact]
	public void OutOfFocus_ItPausesAfterAMoment_KeepsItsProcess_AndGoesOnAtOnce()
	{
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();

		_Programs.Focus("explorer.exe");
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));

		_Clock.Advance(TimeSpan.FromMilliseconds(250));
		Settle();
		Assert.Equal(ProfileRunState.Paused, State("black"));
		Assert.Equal("InTheBlack.exe", _Automation.StatusOf("black").Program);

		_Programs.Focus("InTheBlack.exe");
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.Equal(["start black", "steer black paused", "steer black"], _Runs.Log);
	}

	[Fact]
	public void FocusThatOnlyFlickers_PausesNothing()
	{
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Programs.Focus("notification.exe");
		Settle();
		_Clock.Advance(TimeSpan.FromMilliseconds(100));
		_Programs.Focus("InTheBlack.exe");
		Settle();
		_Clock.Advance(TimeSpan.FromSeconds(1));
		Settle();
		Assert.Equal(["start black"], _Runs.Log);
	}

	[Fact]
	public void AProgramThatStartsBehindAnotherWindow_GetsItsProfilePaused()
	{
		Begin();
		_Programs.Start("InTheBlack.exe", focus: false);
		Settle();
		Assert.Equal(ProfileRunState.Paused, State("black"));
		Assert.Equal(["start black paused"], _Runs.Log);
	}

	[Fact]
	public void KeepRunning_NeverPauses()
	{
		Add("always", "Other.exe", pauses: false);
		Begin();
		_Programs.Start("Other.exe", focus: false);
		Settle();
		Assert.Equal(ProfileRunState.Running, State("always"));
	}

	[Fact]
	public void WhereFocusIsUnknown_ItRunsAsLongAsItsProgram()
	{
		_Programs.FocusKnown = false;
		Begin();
		_Programs.Start("InTheBlack.exe", focus: false);
		Settle();
		Assert.False(_Automation.FocusKnown);
		Assert.Equal(ProfileRunState.Running, State("black"));
	}

	[Fact]
	public void TheEditorInFront_KeepsItRunning_WithItsKeysHeldBack()
	{
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		var editor = new object();

		_Programs.Focus("browser.exe");
		_Automation.EditorFocus(editor, "black");
		Settle();
		_Clock.Advance(TimeSpan.FromSeconds(1));
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.True(_Automation.StatusOf("black").IsEditorOnly);

		// An editor that shows another profile doesn't count, and neither does one that is gone.
		_Automation.EditorFocus(editor, "hand");
		Settle();
		_Clock.Advance(TimeSpan.FromSeconds(1));
		Settle();
		Assert.Equal(ProfileRunState.Paused, State("black"));

		_Automation.EditorFocus(editor, "black");
		Settle();
		_Programs.Focus("InTheBlack.exe");
		Settle();
		Assert.False(_Automation.StatusOf("black").IsEditorOnly);
		Assert.Equal(["start black", "steer black held", "steer black paused", "steer black held", "steer black"], _Runs.Log);
	}

	[Fact]
	public void TheEditorInFront_DoesNothing_ForAProfileThatDoesNotWantIt()
	{
		Add("strict", "Strict.exe", editor: false);
		Begin();
		_Programs.Start("Strict.exe", focus: false);
		_Automation.EditorFocus(new(), "strict");
		Settle();
		Assert.Equal(ProfileRunState.Paused, State("strict"));
	}

	[Fact]
	public void StartedByHand_WinsOverPrograms_UntilAutomatic()
	{
		Begin();
		_Automation.RunByHandAsync("hand").GetAwaiter().GetResult();
		Assert.False(_Automation.IsAutomatic);
		Assert.Equal(ProfileRunState.Running, State("hand"));

		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal(ProfileRunState.Queued, State("black"));
		Assert.Equal("hand", _Automation.StatusOf("black").Behind);

		_Automation.Automatic();
		Settle();
		Assert.True(_Automation.IsAutomatic);
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.Equal(ProfileRunState.Stopped, State("hand"));
		Assert.Equal(["start hand", "start black"], _Runs.Log);
	}

	[Fact]
	public void StoppedByHand_StaysStopped_UntilItsProgramHasEnded()
	{
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();

		_Automation.StopByHandAsync().GetAwaiter().GetResult();
		Assert.Equal(ProfileRunState.Stopped, State("black"));
		Assert.True(_Automation.IsAutomatic);

		_Programs.Focus("other.exe");
		_Programs.Focus("InTheBlack.exe");
		Settle();
		Assert.Equal(ProfileRunState.Stopped, State("black"));

		_Programs.End("InTheBlack.exe");
		Settle();
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
	}

	[Theory]
	[InlineData(true, "Open the SharpSticks editor and choose which one goes first.")]
	[InlineData(false, "Pick one in the menu of SharpSticks.")]
	public void WhereToChoose_IsAPlaceThatIsThere(bool hasEditor, string expected)
	{
		Add("training", "InTheBlack.exe");
		using var automation = new ProfileAutomation(() => [.._Profiles], _Runs, _Programs, _Settings, _Clock) { Say = _Said.Add, HasEditor = hasEditor };
		automation.Start();
		_Programs.Start("InTheBlack.exe");
		automation.LookAsync().GetAwaiter().GetResult();

		Assert.Equal($"black and training want to run now. {expected}", Assert.Single(_Said));
	}

	[Fact]
	public void TwoForOneProgram_AskOnce_AndTheOrderIsRemembered()
	{
		Add("training", "InTheBlack.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal(["black", "training"], _Automation.Asking);
		Assert.Equal(ProfileRunState.Queued, State("black"));
		Assert.Equal(ProfileRunState.Queued, State("training"));
		Assert.Empty(_Runs.Log);
		Assert.Contains("black and training want to run now", Assert.Single(_Said));

		_Automation.SetOrder("training", "black", remember: true);
		Settle();
		Assert.Empty(_Automation.Asking);
		Assert.Equal(ProfileRunState.Running, State("training"));
		Assert.Equal("training", _Automation.StatusOf("black").Behind);
		Assert.Equal(new ProfileOrder { First = "training", Second = "black" }, Assert.Single(_Automation.Orders));

		// Swapped.
		_Automation.SetOrder("black", "training", remember: true);
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.Single(_Automation.Orders);

		_Automation.ForgetOrder("training", "black");
		Settle();
		Assert.Equal(["black", "training"], _Automation.Asking);
		// Until there is an answer, the one that runs goes on.
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.Single(_Said);
	}

	[Fact]
	public void AnOrderForOnce_IsGoneWhenTheProgramEnds()
	{
		Add("training", "InTheBlack.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Automation.SetOrder("black", "training", remember: false);
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.Empty(_Automation.Orders);

		_Programs.End("InTheBlack.exe");
		Settle();
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal(["black", "training"], _Automation.Asking);
		Assert.Equal(ProfileRunState.Queued, State("black"));
	}

	[Fact]
	public void OrdersInACircle_AskAgain()
	{
		Add("b", "InTheBlack.exe");
		Add("c", "InTheBlack.exe");
		_Settings.Change(static document => document with
		{
			Order =
			[
				new() { First = "black", Second = "b" }, new() { First = "b", Second = "c" }, new() { First = "c", Second = "black" },
			],
		});
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal(3, _Automation.Asking.Length);

		_Automation.SetOrder("c", "b", remember: true);
		Settle();
		Assert.Empty(_Automation.Asking);
		Assert.Equal(ProfileRunState.Running, State("c"));
	}

	[Fact]
	public void TwoGames_DoNotCollide_TheOneInFrontRuns()
	{
		Add("elite", "Elite.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Programs.Start("Elite.exe");
		Settle();
		Assert.Empty(_Automation.Asking);
		Assert.Equal(ProfileRunState.Running, State("elite"));
		Assert.Equal(ProfileRunState.Paused, State("black"));
		Assert.Equal(["start black", "pause black", "start elite"], _Runs.Log);

		// There and back, faster than a profile pauses when nothing of ours is in front.
		_Programs.Focus("InTheBlack.exe");
		Settle();
		_Programs.Focus("Elite.exe");
		Settle();
		_Programs.Focus("InTheBlack.exe");
		Settle();
		Assert.Equal(["pause elite", "go on black", "pause black", "go on elite", "pause elite", "go on black"], _Runs.Log[3..]);
	}

	[Fact]
	public void SeveralPausedOnes_StayUntilTheirProgramsEnd()
	{
		Add("elite", "Elite.exe");
		Add("landing", "Landing.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Programs.Start("Elite.exe");
		Settle();
		_Programs.Start("Landing.exe");
		Settle();
		Assert.Equal(["elite", "black"], _Runs.Paused.Select(static entry => entry.Id));
		_Runs.Log.Clear();

		_Programs.End("InTheBlack.exe");
		Settle();
		Assert.Equal(["stop black"], _Runs.Log);
		Assert.Equal(ProfileRunState.Waiting, State("black"));
		Assert.Equal(ProfileRunState.Paused, State("elite"));

		// The one that is left stays as it is, and nobody else is started for nothing.
		_Programs.End("Landing.exe");
		Settle();
		Assert.Equal(["stop black", "stop landing"], _Runs.Log);
		Assert.Null(_Runs.Running);
		Assert.Equal(ProfileRunState.Paused, State("elite"));
		Assert.Empty(_Said);

		_Programs.Focus("Elite.exe");
		Settle();
		Assert.Equal("go on elite", _Runs.Log[^1]);
	}

	[Fact]
	public void StartedByHand_PausesTheProfileOfAProgram_AndStopsOneThatWasStartedByHandToo()
	{
		Add("other");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Automation.RunByHandAsync("hand").GetAwaiter().GetResult();
		Assert.Equal((ProfileRunState.Paused, "hand"), (State("black"), _Automation.StatusOf("black").Behind));

		_Automation.RunByHandAsync("other").GetAwaiter().GetResult();
		Assert.Equal((ProfileRunState.Paused, "other"), (State("black"), _Automation.StatusOf("black").Behind));
		Assert.Equal(ProfileRunState.Stopped, State("hand"));

		_Automation.StopByHandAsync().GetAwaiter().GetResult();
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.Equal(["start black", "pause black", "start hand", "start other", "go on black"], _Runs.Log);
	}

	[Fact]
	public void Stop_TakesTheOneThatIsMeant_AndStopAllTakesAll()
	{
		Add("elite", "Elite.exe");
		Add("landing", "Landing.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Programs.Start("Elite.exe");
		Settle();

		_Automation.StopByHandAsync("black").GetAwaiter().GetResult();
		Assert.Equal(ProfileRunState.Stopped, State("black"));
		Assert.Equal(ProfileRunState.Running, State("elite"));
		_Programs.Focus("InTheBlack.exe");
		Settle();
		_Clock.Advance(TimeSpan.FromSeconds(1));
		Settle();
		Assert.Equal(ProfileRunState.Paused, State("elite"));

		// Of paused ones only, it is the one that ran last.
		_Programs.Start("Landing.exe");
		Settle();
		_Programs.End("Landing.exe");
		Settle();
		Assert.Null(_Runs.Running);
		_Automation.StopByHandAsync().GetAwaiter().GetResult();
		Assert.Equal(ProfileRunState.Stopped, State("elite"));

		_Automation.Automatic();
		_Programs.Start("Landing.exe");
		_Programs.Focus("Elite.exe");
		Settle();
		_Programs.Focus("Landing.exe");
		Settle();
		_Runs.Log.Clear();
		_Automation.StopAllByHandAsync().GetAwaiter().GetResult();
		Assert.All(["black", "elite", "landing"], id => Assert.Equal(ProfileRunState.Stopped, State(id)));
		Assert.Empty(_Runs.Paused);
		Assert.Null(_Runs.Running);
		Assert.DoesNotContain(_Runs.Log, static line => line.StartsWith("start", StringComparison.Ordinal));
	}

	/// <summary>Another program has its output. It goes on by itself when that is free, and the user is told once.</summary>
	[Fact]
	public void AProfileThatCannotHaveItsOutput_TriesAgain_WhileItsProgramIsInFront()
	{
		Add("elite", "Elite.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Programs.Start("Elite.exe");
		Settle();
		_Runs.RefusedFor = "black";
		_Runs.Log.Clear();

		_Programs.Focus("InTheBlack.exe");
		Settle();
		Settle();
		Assert.Equal(["pause elite", "refuse black"], _Runs.Log);
		Assert.Equal((ProfileRunState.Blocked, "vJoy device 1 is in use."), (State("black"), _Automation.StatusOf("black").Reason));
		Assert.Equal(ProfileRunState.Paused, State("elite"));
		Assert.Equal("“black” can’t start: vJoy device 1 is in use.", Assert.Single(_Said));

		_Clock.Advance(TimeSpan.FromSeconds(3));
		Settle();
		Settle();
		Assert.Equal(["pause elite", "refuse black", "refuse black"], _Runs.Log);

		// Not while something else is in front, but at once when it is back.
		_Programs.Focus("explorer.exe");
		Settle();
		_Clock.Advance(TimeSpan.FromMinutes(1));
		Settle();
		Assert.Equal(3, _Runs.Log.Count);
		Assert.Equal(ProfileRunState.Paused, State("black"));
		_Programs.Focus("InTheBlack.exe");
		Settle();
		Assert.Equal(4, _Runs.Log.Count);

		_Runs.RefusedFor = null;
		_Clock.Advance(TimeSpan.FromSeconds(3));
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
		Assert.Equal("go on black", _Runs.Log[^1]);
		Assert.Single(_Said);
	}

	[Fact]
	public void InFrontOfItsEditorOnly_AProfileWithoutItsOutput_IsNotTriedAgain()
	{
		Add("elite", "Elite.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Programs.Start("Elite.exe");
		Settle();
		_Runs.RefusedFor = "black";
		_Runs.Log.Clear();
		_Programs.Focus("browser.exe");
		_Automation.EditorFocus(new(), "black");
		Settle();
		_Clock.Advance(TimeSpan.FromMinutes(1));
		Settle();
		Assert.Equal(["pause elite", "refuse black"], _Runs.Log);

		_Programs.Focus("InTheBlack.exe");
		Settle();
		Assert.Equal(["pause elite", "refuse black", "refuse black"], _Runs.Log);
	}

	[Fact]
	public void AProfileThatCannotHaveItsOutput_IsNotStartedByHandEither_AndStaysPaused()
	{
		Add("elite", "Elite.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		_Programs.Start("Elite.exe");
		Settle();
		_Runs.RefusedFor = "black";
		_Automation.RunByHandAsync("black").GetAwaiter().GetResult();
		Settle();
		Assert.True(_Automation.IsAutomatic);
		Assert.Equal(ProfileRunState.Paused, State("black"));
		Assert.Equal(ProfileRunState.Running, State("elite"));
		Assert.Single(_Said);
	}

	[Fact]
	public void ALostState_IsTold()
	{
		Begin();
		_Runs.Lose(_Profiles[0], "It is gone.");
		Assert.Equal("It is gone.", Assert.Single(_Said));
	}

	[Fact]
	public void AProfileThatCannotStart_IsBlocked_UntilItsFileChanges()
	{
		_Runs.FailsFor = "black";
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		Settle();
		Assert.Equal(ProfileRunState.Blocked, State("black"));
		Assert.Equal("It has problems.", _Automation.StatusOf("black").Reason);
		Assert.Equal(["fail black"], _Runs.Log);

		_Runs.FailsFor = null;
		_Automation.FileChanged("black");
		Settle();
		Assert.Equal(ProfileRunState.Running, State("black"));
	}

	[Fact]
	public void Programs_AreTheRunningOnes_AndThoseThatProfilesName()
	{
		Add("elite", "Elite.exe");
		Begin();
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.Equal([new ListedProgram("InTheBlack.exe", true), new ListedProgram("Elite.exe", false)], _Automation.Programs());
	}

	[Fact]
	public void AChange_IsTold()
	{
		var changes = 0;
		_Automation.Changed += () => changes++;
		Begin();
		var before = changes;
		_Programs.Start("InTheBlack.exe");
		Settle();
		Assert.True(changes > before);
	}
}

using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Made-up custom code, to work on the page without building anything. Only for <c>sharpsticks editor</c>,
/// with <see cref="Variable"/> set to a file that looks like the answer to <c>kinds.get</c>:
/// <c>{ "state": "ok", "kinds": [], "errors": [], "packagesToAgree": [] }</c>. Changing the file is like
/// a build that started or ended. With <c>"refused": { "path": "", "message": "" }</c>, the code refuses
/// the setting at that path. With <c>"newer": "building"</c>, <c>"ready"</c> or <c>"failed"</c>, files were saved
/// since the code was loaded. With <c>"throws": { "message": "", "file": "", "line": 1 }</c>, a modifier throws in its
/// first step, and so do a computed input and a macro step. The lines in <c>"writes": []</c> go to the console when one is opened.
/// With <c>"noData": { "gear": "The game isn't running." }</c>, the computed input <c>gear</c> has no data and says why.
/// With <c>"connections": { "game.server\nDemo.Game": { "text": "The game isn't running.", "fault": false } }</c>, a connection says that. An empty text is a connection that works.
/// With <c>"noPreviews": { "count": 3, "message": "" }</c>, the code throws for the first tiles of each grid. With a negative number there is no program to ask. For the colors, see <see cref="MadeUpPreviews"/>.
/// </summary>
internal sealed partial class SimulatedBuilds : ICustomBuilds, IDisposable
{
	private const string Variable = "SHARPSTICKS_KINDS_FILE";
	private static readonly TimeSpan _Interval = TimeSpan.FromMilliseconds(200);

	private readonly string _Path;
	private readonly Timer _Timer;
	private readonly Lock _Gate = new();
	private readonly Dictionary<string, LoadedProfile> _Profiles = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<object, LoadedProfile> _Followers = [];
	private readonly HashSet<string> _Agreed = new(StringComparer.OrdinalIgnoreCase);
	private CustomBuildState _State;
	private ProfileProblem? _Refused;
	private volatile ModifierFailure? _Throws;
	private string[] _Writes = [];
	private readonly HashSet<Made> _Open = [];
	private CustomBuildVersion _FirstVersion = new() { Id = "first", BuiltAt = DateTimeOffset.UtcNow, LoadedAt = DateTimeOffset.UtcNow };
	private string _Text;

	public event Action<CustomBuildReport>? Changed;

	// Everything it writes belongs to a modifier.
	public event Action<CustomOutput>? Wrote
	{
		add { }
		remove { }
	}

	/// <param name="path">See above.</param>
	/// <param name="code">Only asked for the programs on this PC.</param>
	public SimulatedBuilds(string path, ICustomCode code)
	{
		_Code = new(this, code);
		_Path = path;
		_Text = File.ReadAllText(path);
		_State = Read(_Text);
		_Timer = new(_ => Look(), null, _Interval, _Interval);
	}

	/// <summary>Null unless the environment asks for it.</summary>
	public static SimulatedBuilds? FromEnvironment(ICustomCode code) =>
		Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path ? new(path, code) : null;

	/// <summary>The types in the file. Empty without one.</summary>
	public static CustomKinds KindsFromEnvironment()
	{
		if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } path)
		{
			return CustomKinds.Empty;
		}

		using var document = JsonDocument.Parse(File.ReadAllText(path));
		return CustomKinds.ReadSchemas(document.RootElement.GetProperty("kinds"));
	}

	/// <summary>
	/// The answer of types with <see cref="OfferedForAttribute"/>: "forDevices" in the file has a list of entries, or a text as the
	/// failure, for each product name of each type.
	/// </summary>
	private static JsonElement EntriesIn(string text, CustomKinds kinds, ImmutableSortedDictionary<string, DeviceDescription> devices)
	{
		using var document = JsonDocument.Parse(text);
		var answer = new JsonArray();
		foreach (var schema in kinds.Select(static kind => kind.Schema).Where(static schema => schema.OffersForDevice))
		{
			var all = new JsonObject();
			foreach (var (alias, device) in devices.Where(device => OfferedEntries.DeviceOf(schema)!.Vendor is not { } vendor || vendor == device.Value.Vendor))
			{
				var said = document.RootElement.TryGetProperty("forDevices", out var types) && types.TryGetProperty(schema.Type, out var products) && products.TryGetProperty(device.ProductName, out var found) ? found : default;
				all[alias] = said.ValueKind == JsonValueKind.String
					? new JsonObject { ["failure"] = said.GetString(), ["entries"] = new JsonArray() }
					: new() { ["entries"] = said.ValueKind == JsonValueKind.Array ? JsonArray.Create(said.Clone()) : new JsonArray() };
			}

			answer.Add((JsonNode)new JsonObject { ["type"] = schema.Type, ["package"] = schema.Package, ["devices"] = all });
		}

		using var written = JsonDocument.Parse(answer.ToJsonString());
		return written.RootElement.Clone();
	}

	/// <summary>The same types with what they offer for these devices.</summary>
	public static CustomKinds ForDevicesFromEnvironment(CustomKinds kinds, ImmutableSortedDictionary<string, DeviceDto>? devices) =>
		Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } path && kinds.Any(static kind => kind.Schema.OffersForDevice)
			? CustomEntries.WithDevices(kinds, EntriesIn(File.ReadAllText(path), kinds, OfferedEntries.Describe(devices)))
			: kinds;

	public async Task<JsonElement> EntriesAsync(LoadedProfile profile, ImmutableSortedDictionary<string, DeviceDescription> devices, CancellationToken cancellation) =>
		EntriesIn(_Text, (await BuildAsync(profile, cancellation).ConfigureAwait(false)).Kinds, devices);

	/// <summary>The computed inputs without data, by their ids, and what they say about it. Read anew each time.</summary>
	public static ImmutableDictionary<string, string> NoDataFromEnvironment()
	{
		if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } path)
		{
			return [];
		}

		using var document = JsonDocument.Parse(File.ReadAllText(path));
		return document.RootElement.TryGetProperty("noData", out var all)
			? all.EnumerateObject().ToImmutableDictionary(static entry => entry.Name, static entry => entry.Value.GetString()!)
			: [];
	}

	/// <summary>What the connections say, by their keys. Read anew each time.</summary>
	public static ImmutableDictionary<string, (string Text, bool IsFault)> ConnectionsFromEnvironment()
	{
		if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } path)
		{
			return [];
		}

		using var document = JsonDocument.Parse(File.ReadAllText(path));
		return document.RootElement.TryGetProperty("connections", out var all)
			? all.EnumerateObject().ToImmutableDictionary(static entry => entry.Name, static entry => (entry.Value.GetProperty("text").GetString()!, entry.Value.GetProperty("fault").GetBoolean()))
			: [];
	}

	public CustomBuildState Get(LoadedProfile profile, bool retry = false)
	{
		lock (_Gate)
		{
			_Profiles[profile.Document.Id] = profile;
			return StateOf(profile);
		}
	}

	public async Task<CustomBuildState> BuildAsync(LoadedProfile profile, CancellationToken cancellation)
	{
		while (true)
		{
			switch (Get(profile))
			{
				case { Status: CustomBuildStatus.Building }:
					await Task.Delay(_Interval, cancellation).ConfigureAwait(false);
					break;
				case { Status: CustomBuildStatus.Failed }:
					throw new ProfileException(new ProfileProblem
					{
						Severity = ProblemSeverity.Error, Code = CustomBuildReport.FailedCode, Path = string.Empty, Message = "Your own code doesn't build.",
					});
				case var state:
					return state;
			}
		}
	}

	public async Task<ImmutableArray<ProfileProblem>> ValidateAsync(LoadedProfile profile, CancellationToken cancellation)
	{
		var problems = ProfileValidator.Validate(profile, (await BuildAsync(profile, cancellation).ConfigureAwait(false)).Kinds);
		return _Refused is { } refused ? problems.Add(refused) : problems;
	}

	public async Task<GridAnswer> PreviewAsync(LoadedProfile profile, GridQuestion question, CancellationToken cancellation) =>
		MadeUpPreviews.Answer((await BuildAsync(profile, cancellation).ConfigureAwait(false)).Kinds, question, _Text);

	public async Task<IOpenModifier> OpenAsync(LoadedProfile prepared, ModifierListener listener, CancellationToken cancellation)
	{
		await BuildAsync(prepared, cancellation).ConfigureAwait(false);
		var modifier = new Made(this, listener, prepared);
		lock (_Gate)
		{
			_Open.Add(modifier);
		}

		modifier.Start();
		return modifier;
	}

	public async Task<CustomBuildState> ReloadAsync(LoadedProfile profile, CancellationToken cancellation, string? branch = null)
	{
		await BuildAsync(profile, cancellation).ConfigureAwait(false);
		CustomBuildState state;
		ImmutableArray<PackageDto> moved;
		Made[] open;
		lock (_Gate)
		{
			if (_State.Newer == CustomBuildStatus.Failed)
			{
				throw new ProfileException(new ProfileProblem
				{
					Severity = ProblemSeverity.Error, Code = CustomBuildReport.FailedCode, Path = string.Empty, Message = "Your own code doesn't build.",
				});
			}

			var built = _State.Built ?? _FirstVersion;
			_State = _State with { Newer = null, Loaded = built with { LoadedAt = DateTimeOffset.UtcNow } };
			var after = Reloaded(profile);
			state = StateOf(after);
			moved = [..(after.Document.Packages ?? []).Except(profile.Document.Packages ?? [])];
			_Profiles[after.Document.Id] = after;
			foreach (var follower in _Followers.Where(follower => ProfileJson.Write(follower.Value.Document) == ProfileJson.Write(profile.Document)).Select(static follower => follower.Key).ToArray())
			{
				_Followers[follower] = after;
			}

			open = [.._Open];
		}

		foreach (var modifier in open)
		{
			modifier.Reload();
		}

		Report();
		return state with { Moved = moved, MovedFrom = [] };
	}

	/// <summary>
	/// There is no code to ask. A modifier is a cube with the setting "limit" as its height. It remembers the sum of
	/// all movements of "mouseDelta", and adds it. A computed input is the sum of its inputs, and a button is pressed
	/// while that isn't 0. A macro step holds the first button of the first output for <see cref="HoldMs"/>.
	/// </summary>
	private sealed class Made(SimulatedBuilds builds, ModifierListener listener, LoadedProfile prepared) : IOpenModifier
	{
		private const double HoldMs = 100;

		private readonly SimulatedKind _Kind = SimulatedPart.KindOf(prepared);
		private readonly Dictionary<string, double> _Settings = [];
		private readonly PartAnswerWriter _Answers = new();
		private LoadedProfile _Prepared = prepared;

		/// <summary>How long a macro step still holds its button.</summary>
		private double? _Left;

		private double _Limit = LimitOf(prepared);
		private double _Input;
		private double _Offset;

		public bool IsContinuous => false;
		public ImmutableArray<string> Inputs => SimulatedPart.InputsOf(_Prepared);
		public ModifierFailure? Failure { get; private set; }
		public int Reloads { get; private set; }

		public void Start()
		{
			foreach (var text in builds._Writes)
			{
				listener.Wrote(text);
			}
		}

		public void Reload()
		{
			Forget();
			Reloads++;
			Start();
		}

		private void Forget()
		{
			(_Offset, _Left, Failure) = (0, null, null);
			_Settings.Clear();
		}

		public void Pass(ReadOnlySpan<byte> question, IPartAsker asker)
		{
			PartHeader.TryRead(question, out var header);
			lock (_Answers)
			{
				try
				{
					_Answers.Answer(question, Inputs, Step, Sweep);
				}
				catch (ProfileException exception)
				{
					asker.Refused(header.Question, exception);
					return;
				}

				asker.Answered(_Answers.Written, header.Instance, header.Question);
			}
		}

		private SimulatedStep Step(SimulatedInputs inputs, double elapsedMs)
		{
			if (Failure is null && builds._Throws is { } throws)
			{
				Failure = throws with { Kind = _Kind };
				listener.Failed(Failure);
			}

			if (Failure is { } failure)
			{
				throw failure.ToException();
			}

			switch (_Kind)
			{
				case SimulatedKind.Source:
					return StepSource(inputs);
				case SimulatedKind.Action:
					return StepAction(inputs.Run, elapsedMs);
			}

			_Input = inputs.Value ?? _Input;
			_Offset += inputs.Settings.GetValueOrDefault("mouseDelta");
			return new(Output(_Input), null);
		}

		private SimulatedStep StepSource(SimulatedInputs inputs)
		{
			foreach (var (name, value) in inputs.Settings)
			{
				_Settings[name] = value;
			}

			var sum = _Settings.Values.Sum();
			var source = _Prepared.Document.Computed![((ComputedButtonSourceDto)((ButtonRouteDto)_Prepared.Document.Routes!.Value[0]).Source).Source];
			var isAxis = builds._State.Kinds.Find(source.Type, source.Package)?.Schema.Output == CustomOutputs.Axis;
			return new(isAxis ? Math.Clamp(sum, -1, 1) : sum != 0 != (source.Inverted == true) ? 1 : 0, null);
		}

		private SimulatedStep StepAction(bool isStart, double elapsedMs)
		{
			var output = _Prepared.Document.Outputs!.First().Key;
			var sent = ImmutableArray.CreateBuilder<MacroActionDto>();
			_Left -= elapsedMs;
			if (_Left <= 0 || isStart && _Left is not null)
			{
				_Left = null;
				sent.Add(new ReleaseDto { Output = output, Button = 1 });
			}

			if (isStart)
			{
				_Left = HoldMs;
				sent.Add(new PressDto { Output = output, Button = 1 });
			}

			return new(double.NaN, null) { IsRunning = _Left is not null, Sent = sent.ToImmutable() };
		}

		private ImmutableArray<double> Sweep(double from, double to, int points) =>
			Failure is { } failure
				? throw failure.ToException()
				: [..Enumerable.Range(0, points).Select(point => Output(from + (to - from) * point / (points - 1)))];

		public Task<SimulatedState> SetAsync(LoadedProfile prepared, CancellationToken cancellation)
		{
			(_Limit, _Prepared, _Left) = (LimitOf(prepared), prepared, null);
			if (Failure is null)
			{
				return Task.FromResult(_Kind == SimulatedKind.Modifier ? SimulatedState.Kept : SimulatedState.None);
			}

			Forget();
			return Task.FromResult(SimulatedState.Lost);
		}

		public void Close()
		{
			lock (builds._Gate)
			{
				builds._Open.Remove(this);
			}
		}

		private double Output(double input) => Math.Clamp(Math.Pow(input, 3) * _Limit + _Offset, -1, 1);

		private static double LimitOf(LoadedProfile prepared) =>
			((prepared.Document.Routes!.Value[0] as AxisRouteDto)?.Modifier as CustomModifierDto)?.Values?["limit"] is { } node
			&& node.GetValueKind() == JsonValueKind.Number ? node.GetValue<double>() : 1;
	}

	public void Follow(object follower, LoadedProfile profile)
	{
		lock (_Gate)
		{
			_Followers[follower] = profile;
		}
	}

	public void Unfollow(object follower)
	{
		lock (_Gate)
		{
			_Followers.Remove(follower);
		}
	}

	public void Agree(ImmutableArray<PackageDto> packages)
	{
		lock (_Gate)
		{
			_Agreed.UnionWith(packages.Select(static package => package.Id));
			foreach (var source in packages.Where(static package => package.Version == CustomBuildState.SourceVersion).Select(package => SourceOf(package.Id)).OfType<Source>())
			{
				_Code.Trust(source.Solution.Id, source.Solution.Folder);
			}

			_State = Read(_Text);
		}

		ReportSoon();
	}

	private void Look()
	{
		lock (_Gate)
		{
			var hasEnded = EndBuilds();
			try
			{
				var text = File.ReadAllText(_Path);
				if (text != _Text)
				{
					var before = _State.Newer;
					_State = Read(text);
					_Text = text;
					if (_State.Newer == CustomBuildStatus.Ok && before != CustomBuildStatus.Ok)
					{
						_Sources.Where(static source => source.Newest is not null).ToList().ForEach(AddVersion);
					}
				}
				else if (!hasEnded)
				{
					return;
				}
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException)
			{
				// Still being written. While another file takes its place, Windows can say that nobody may read it.
				if (!hasEnded)
				{
					return;
				}
			}
		}

		Report();
	}

	private void Report()
	{
		CustomBuildReport[] reports;
		lock (_Gate)
		{
			reports =
			[
				.._Followers.Select(follower => new CustomBuildReport { Follower = follower.Key, ProfileId = follower.Value.Document.Id, State = StateOf(follower.Value) }),
				.._Profiles.Select(profile => new CustomBuildReport { ProfileId = profile.Key, State = StateOf(profile.Value) }),
			];
		}

		foreach (var report in reports)
		{
			Changed?.Invoke(report);
		}
	}

	private CustomBuildState Read(string text)
	{
		using var document = JsonDocument.Parse(text);
		var root = document.RootElement;
		ReadExtensions(root);
		_Refused = root.TryGetProperty("refused", out var refused)
			? new()
			{
				Severity = ProblemSeverity.Error, Code = "value.refused", Path = refused.GetProperty("path").GetString()!,
				Message = refused.GetProperty("message").GetString()!,
			}
			: null;
		ImmutableArray<PackageDto> packages =
		[
			..root.GetProperty("packagesToAgree").EnumerateArray()
				.Select(static package => new PackageDto { Id = package.GetProperty("id").GetString()!, Version = package.GetProperty("version").GetString()! })
				.Where(package => !_Agreed.Contains(package.Id)),
		];
		var status = Enum.Parse<CustomBuildStatus>(root.GetProperty("state").GetString()!, ignoreCase: true);
		var hadPackages = root.GetProperty("packagesToAgree").GetArrayLength() > 0;
		_Throws = root.TryGetProperty("throws", out var throws)
			? new()
			{
				Code = ModifierFailure.ThrownCode, Exception = "System.InvalidOperationException", Message = throws.GetProperty("message").GetString()!,
				File = throws.GetProperty("file").GetString(), Line = throws.GetProperty("line").GetInt32(),
			}
			: null;
		_Writes = root.TryGetProperty("writes", out var writes) ? [..writes.EnumerateArray().Select(static text => text.GetString()!)] : [];
		CustomBuildStatus? newer = !root.TryGetProperty("newer", out var name) ? null : name.GetString() switch
		{
			"building" => CustomBuildStatus.Building,
			"ready" => CustomBuildStatus.Ok,
			"failed" => CustomBuildStatus.Failed,
			_ => null,
		};
		// The packages were all that was missing.
		status = hadPackages && packages.IsEmpty ? CustomBuildStatus.Ok : status;
		if (newer is null)
		{
			// The whole file is other code then.
			_FirstVersion = _FirstVersion with { LoadedAt = DateTimeOffset.UtcNow };
		}

		return new()
		{
			Status = status,
			Newer = newer,
			Loaded = status == CustomBuildStatus.Ok ? _FirstVersion : null,
			Built = status != CustomBuildStatus.Ok ? null
				: newer == CustomBuildStatus.Ok ? new() { Id = "second", BuiltAt = DateTimeOffset.UtcNow }
				: _FirstVersion,
			Kinds = CustomKinds.ReadSchemas(root.GetProperty("kinds")),
			PackagesToAgree = packages,
			Errors =
			[
				..root.GetProperty("errors").EnumerateArray().Select(static error => new CustomBuildError
				{
					File = error.TryGetProperty("file", out var file) ? file.GetString() : null,
					Line = error.TryGetProperty("line", out var line) ? line.GetInt32() : null,
					Code = error.GetProperty("code").GetString()!,
					Message = error.GetProperty("message").GetString()!,
				}),
			],
		};
	}

	/// <summary>Afterwards nothing reads the file anymore.</summary>
	public void Dispose()
	{
		using var stopped = new ManualResetEvent(false);
		if (_Timer.Dispose(stopped))
		{
			stopped.WaitOne(TimeSpan.FromSeconds(5));
		}
	}
}

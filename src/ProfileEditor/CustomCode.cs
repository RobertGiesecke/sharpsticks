using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// What the page asks the host about the user's own code and packages, for one profile: which types
/// there are, whether the code builds, and what a modifier does. The answers are in <see cref="Workspace.Custom"/>.
/// </summary>
/// <param name="host">The app.</param>
/// <param name="work">The profile and its branch.</param>
/// <param name="flush">Sends the last edits, because the app works on what it has.</param>
public sealed class CustomCode(HostConnection host, Workspace work, Func<Task> flush)
{
	private static readonly TimeSpan _CheckDelay = TimeSpan.FromMilliseconds(500);
	private int _Loads;
	private int _Checks;
	private ProfileDocument? _Checked;
	private ImmutableArray<PackageDto> _Packages = [];
	private ImmutableArray<PackageDto> _Replaced = [];

	/// <summary>The packages that the types come from.</summary>
	public ExtensionList Extensions { get; } = new(host, work, flush);

	/// <summary>The settings that several parts of an extension share.</summary>
	public PcConnections Connections { get; } = new(host, work);

	/// <summary>What is set for all profiles.</summary>
	public PcDefaults Defaults { get; } = new(host, work);

	/// <summary>How values look that only the code can tell.</summary>
	public PreviewAnswers Previews => field ??= new(work, PreviewAsync);

	/// <summary>How the tiles of a grid look, or a single value.</summary>
	/// <exception cref="HostException">There is no such code, or it doesn't answer.</exception>
	public async Task<GridAnswer> PreviewAsync(GridQuestion question)
	{
		var reply = await host.AskAsync("preview.get", json =>
		{
			WriteBranch(json);
			json.WritePropertyName("question");
			JsonSerializer.Serialize(json, question, ProfileJsonContext.Default.GridQuestion);
		});
		return reply.GetProperty("answer").Deserialize(ProfileJsonContext.Default.GridAnswer)!;
	}

	/// <summary>The programs on this PC that can open the code. Empty if it can't be opened from here.</summary>
	public ImmutableArray<CodeProgram> Programs { get; private set; } = [];

	/// <summary>
	/// Gets the types. The host builds the code first if it has to, and tells when that is done. Asked
	/// when a profile opens and not with the first list of modifiers, which would be empty for a minute.
	/// A PC without own code and a profile without packages build nothing.
	/// </summary>
	public async Task LoadAsync(bool retry = false)
	{
		var load = ++_Loads;
		_Packages = work.Document.Packages.OrEmpty();
		CustomBuildState state;
		try
		{
			var reply = await host.AskAsync("kinds.get", json =>
			{
				WriteBranch(json);
				if (retry)
				{
					json.WriteBoolean("retry", true);
				}
			});
			state = Read(reply) with { Kinds = CustomKinds.ReadSchemas(reply.GetProperty("kinds")) };
		}
		catch (HostException)
		{
			// A host without this part has no custom code either.
			state = CustomBuildState.None;
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			return;
		}

		// A later question or event has the newer answer.
		if (load == _Loads)
		{
			if (state.Loaded != work.Custom?.Loaded)
			{
				// Other code: nothing that the old one did counts any more. Its modifiers were made again.
				_Stopped.Clear();
				ClearOutput();
			}

			// What the devices can do is known from before, until the new code has said it.
			work.SetCustom(state with { Kinds = CustomEntries.WithDevicesOf(state.Kinds, work.Kinds) });
			_Described = null;
			SayReplaced(state);
			TellUpdated(state);
			_ = LoadEntriesAsync();

			// Other code can refuse other values.
			_Checked = null;
			CheckSoon();
			await Connections.LoadAsync();
			await Defaults.LoadAsync();
			await Extensions.LoadAsync();
		}
	}

	/// <summary>
	/// The app has the edits now. Undo and a restored version can bring other packages, which are other code. The
	/// app only tells about those that it has changed itself.
	/// </summary>
	public Task FollowPackagesAsync(ProfileDocument saved) => _Packages.SequenceEqual(saved.Packages.OrEmpty()) ? Task.CompletedTask : LoadAsync();

	/// <summary>Versions of a restored state that are gone. Said once.</summary>
	private void SayReplaced(CustomBuildState state)
	{
		if (state.Replaced.IsEmpty || state.Replaced.SequenceEqual(_Replaced))
		{
			_Replaced = state.Replaced;
			return;
		}

		_Replaced = state.Replaced;
		var packages = string.Join(" and ", _Replaced.Select(static package => $"{package.Id} {package.Version}"));
		work.Say(_Replaced.Length == 1
			? $"This version ran with {packages}, which isn’t on this PC anymore. The current one is used."
			: $"This version ran with {packages}, which aren’t on this PC anymore. The current ones are used.", NoticeKind.Bad);
	}

	/// <summary>What was asked last, and about which devices.</summary>
	private string? _Described;

	private ImmutableSortedDictionary<string, DeviceDto>? _Devices;
	private int _Questions;

	/// <summary>
	/// Asks the code what it offers for the devices of the profile. Again only if the profile knows something else of them. Nobody
	/// waits for it: what the code says about each device of a maker is there without it.
	/// </summary>
	private async Task LoadEntriesAsync()
	{
		if (work.Custom?.Status != CustomBuildStatus.Ok || _Described is not null && ReferenceEquals(_Devices, work.Document.Devices) || !work.Kinds.Any(static kind => kind.Schema.OffersForDevice))
		{
			return;
		}

		_Devices = work.Document.Devices;
		var devices = JsonSerializer.Serialize(OfferedEntries.Describe(_Devices), ProfileJsonContext.Default.ImmutableSortedDictionaryStringDeviceDescription);
		if (devices == _Described)
		{
			return;
		}

		_Described = devices;
		var question = ++_Questions;
		try
		{
			var reply = await host.AskAsync("entries.get", json =>
			{
				WriteBranch(json);
				json.WritePropertyName("devices");
				json.WriteRawValue(devices);
			});
			if (question == _Questions && work.Custom is { } state)
			{
				work.SetCustom(state with { Kinds = CustomEntries.WithDevices(work.Kinds, reply.GetProperty("answer")) });
			}
		}
		// That the code doesn't run is said elsewhere. The next change of a device asks again.
		catch (HostException)
		{
		}
		catch (Exception exception) when (IsClosed(exception))
		{
		}
	}

	/// <summary>Which programs can open the code. Not needed for anything else, so nobody waits for it.</summary>
	public async Task LoadProgramsAsync()
	{
		try
		{
			var reply = await host.AskAsync("custom.get", json => json.WriteString("profile", work.ProfileId));
			Programs =
			[
				..reply.GetProperty("programs").EnumerateArray().Select(static program => new CodeProgram
				{
					Id = program.GetProperty("id").GetString()!, Name = program.GetProperty("name").GetString()!,
				}),
			];
		}
		catch (HostException)
		{
			Programs = [];
		}
		catch (Exception exception) when (IsClosed(exception))
		{
		}
	}

	/// <summary>The event custom.build.</summary>
	public void OnBuild(JsonElement message)
	{
		if (!ProfileIds.Comparer.Equals(message.GetProperty("profile").GetString(), work.ProfileId))
		{
			return;
		}

		var state = Read(message);
		if (state.Status == CustomBuildStatus.Ok && state.Loaded != work.Custom?.Loaded)
		{
			// The types may be others now.
			_ = LoadAsync();
			return;
		}

		_Loads++;
		work.SetCustom(state with { Kinds = state.Status == CustomBuildStatus.None ? CustomKinds.Empty : work.Kinds });
		SayReplaced(state);
		TellUpdated(state);
		_ = Extensions.LoadAsync();
	}

	// ---- Updates --------------------------------------------------------------------------------

	/// <summary>The update that is being built.</summary>
	private ExtensionUpdated? _Updating;

	/// <summary>An extension has gone over to another version, and that is built now, or can't be.</summary>
	public event Action<ExtensionUpdated>? Updated;

	/// <summary>Goes over to the version that the user has just allowed. <see cref="Updated"/> says how it went.</summary>
	public async Task UpdateAsync(Extension row, ExtensionUpdate update)
	{
		_Updating = null;
		if (!await Extensions.UpdateAsync(row, update))
		{
			return;
		}

		// What the page has now can still be about the version before.
		await LoadAsync();
		_Updating = new(row, update.Version, IsBuilt: false);
		if (work.Custom is { } state)
		{
			TellUpdated(state);
		}
	}

	private void TellUpdated(CustomBuildState state)
	{
		if (_Updating is not { } updating)
		{
			return;
		}

		var isBuilt = state is { Status: CustomBuildStatus.Ok, Loaded: { } loaded }
		              && loaded.Packages.Any(package => ProfileIds.Comparer.Equals(package.Id, updating.Before.Id) && ProfileIds.Comparer.Equals(package.Version, updating.Version));
		if (!isBuilt && state is not ({ Status: CustomBuildStatus.Failed } or { Newer: CustomBuildStatus.Failed }))
		{
			return;
		}

		_Updating = null;
		Updated?.Invoke(updating with { IsBuilt = isBuilt });
	}

	/// <summary>Uses the newest build of the code from now on, here and in all other editors with it.</summary>
	/// <exception cref="HostException">That build failed or doesn't start. The old one is still in use.</exception>
	public async Task ReloadAsync()
	{
		// The versions in the profile move with it.
		await flush();
		await host.AskAsync("custom.reload", WriteBranch);
		await LoadAsync();
	}

	/// <summary>
	/// Lets the code itself look at the settings, a moment after the last change: a type can refuse a
	/// value that its description allows. Only the host can ask it.
	/// </summary>
	public void CheckSoon()
	{
		// Every change of the profile has collected the problems again, without these.
		ShowStopped();
		_ = LoadEntriesAsync();
		if (work.Custom?.Status != CustomBuildStatus.Ok || ReferenceEquals(_Checked, work.Document))
		{
			return;
		}

		_ = CheckAsync(++_Checks);
	}

	private async Task CheckAsync(int check)
	{
		await Task.Delay(_CheckDelay);
		var document = work.Document;

		// The code is only asked once everything else is right.
		if (check != _Checks || work.Custom?.Status != CustomBuildStatus.Ok || work.Errors > 0 || !CustomCodeNeed.UsesCustomTypes(SharedDevices.Load(document)))
		{
			return;
		}

		_Checked = document;
		try
		{
			var reply = await host.AskAsync("profile.validate", json =>
			{
				json.WriteString("profile", work.ProfileId);
				WriteDocument(json, document);
			});
			work.SetRefused(document,
			[
				..reply.GetProperty("problems").EnumerateArray().Select(static problem => new ProfileProblem
				{
					Severity = problem.GetProperty("severity").GetString() == "error" ? ProblemSeverity.Error : ProblemSeverity.Warning,
					Code = problem.GetProperty("code").GetString()!,
					Path = problem.GetProperty("path").GetString()!,
					Message = problem.GetProperty("message").GetString()!,
					Ids = [..problem.GetProperty("ids").EnumerateArray().Select(static id => id.GetString()!)],
				}),
			]);
		}
		catch (HostException)
		{
			// Apply asks again and says what is wrong.
		}
		catch (Exception exception) when (IsClosed(exception))
		{
		}
	}

	// ---- A modifier that the host keeps ----------------------------------------------------------

	/// <summary>Makes the modifier once and keeps it with everything it remembers, until <see cref="CloseAsync"/>.</summary>
	/// <exception cref="HostException">It has errors, or its code doesn't build.</exception>
	public async Task<OpenedModifier> OpenAsync(ModifierDto modifier)
	{
		var document = work.Document;
		return Opened(await host.AskAsync("modifier.open", json => WriteModifier(json, document, modifier)));
	}

	/// <summary>Gives it other settings. It remembers what it did before if its code allows that.</summary>
	/// <exception cref="HostException">As for <see cref="OpenAsync(ModifierDto)"/>. The old settings stay then.</exception>
	public async Task<OpenedModifier> SetAsync(long instance, ModifierDto modifier)
	{
		var document = work.Document;
		return Opened(await host.AskAsync("modifier.set", json =>
		{
			json.WriteNumber("instance", instance);
			WriteModifier(json, document, modifier);
		}));
	}

	/// <summary>The inputs of what is open, by its number. A message names one by its place in here.</summary>
	private readonly Dictionary<long, ImmutableArray<string>> _Inputs = [];

	private OpenedModifier Opened(JsonElement reply)
	{
		var opened = new OpenedModifier
		{
			Instance = reply.GetProperty("instance").GetInt64(),
			IsContinuous = reply.GetProperty("continuous").GetBoolean(),
			HasFailed = reply.GetProperty("failed").GetBoolean(),
		};
		_Inputs[opened.Instance] = [..reply.GetProperty("inputs").EnumerateArray().Select(static name => name.GetString()!)];
		if (!opened.HasFailed && _Stopped.RemoveAll(stopped => stopped.Instance == opened.Instance) > 0)
		{
			CheckAgain();
		}

		return opened;
	}

	private void WriteModifier(Utf8JsonWriter json, ProfileDocument document, ModifierDto modifier)
	{
		json.WriteString("profile", work.ProfileId);
		WriteDocument(json, document);
		json.WritePropertyName("modifier");
		JsonSerializer.Serialize(json, modifier, ProfileJsonContext.Default.ModifierDto);
	}

	/// <summary>One frame of it.</summary>
	/// <param name="instance">From <see cref="OpenAsync(ModifierDto)"/>.</param>
	/// <param name="input">What it is applied to.</param>
	/// <param name="settings">The other inputs that move, by the setting that holds them.</param>
	/// <param name="elapsedMs">Since the last one.</param>
	/// <returns>Its output. NaN if that is no number.</returns>
	/// <exception cref="HostException">Its code threw, hangs or crashed.</exception>
	public async Task<double> StepAsync(long instance, double input, IReadOnlyDictionary<string, double> settings, double elapsedMs) =>
		Finite((await StepAsync(SimulatedKind.Modifier, instance, new() { Value = input, Settings = settings.ToImmutableSortedDictionary() }, elapsedMs)).Output);

	private async Task<SimulatedStep> StepAsync(SimulatedKind kind, long instance, SimulatedInputs inputs, double elapsedMs)
	{
		var names = _Inputs.GetValueOrDefault(instance, []);
		return PartMessage.ReadStepped(await host.AskPartAsync(question => PartMessage.Step(new(PartMessageKind.Step, kind, (uint)instance, question), inputs, elapsedMs, names)));
	}

	/// <summary>What it makes of each input from <paramref name="from"/> to 1 right now. Changes nothing in it.</summary>
	/// <exception cref="HostException">Its code threw, hangs or crashed.</exception>
	public async Task<ImmutableArray<double>> SweepAsync(long instance, double from, int points)
	{
		var answer = await host.AskPartAsync(question => PartMessage.Sweep(new(PartMessageKind.Sweep, SimulatedKind.Modifier, (uint)instance, question), from, 1, points));
		return [..PartMessage.ReadSwept(answer).Select(Finite)];
	}

	public async Task CloseAsync(long instance)
	{
		_Inputs.Remove(instance);
		try
		{
			await host.AskAsync("modifier.close", json => json.WriteNumber("instance", instance));
		}
		catch (Exception exception) when (exception is HostException || IsClosed(exception))
		{
			// It is gone already.
		}
	}

	private static double Finite(double value) => double.IsFinite(value) ? value : double.NaN;

	// ---- A computed input or a step that the host keeps ------------------------------------------

	/// <summary>Makes the computed input once and keeps it, until <see cref="ClosePartAsync"/>.</summary>
	/// <param name="id">Its id under <c>computed</c>.</param>
	/// <exception cref="HostException">It has errors, or its code doesn't build.</exception>
	public Task<OpenedModifier> OpenSourceAsync(string id) => OpenPartAsync("source.open", null, "source", ComputedInputs.Path(id));

	/// <summary>Gives the open computed input its present settings.</summary>
	/// <exception cref="HostException">As for <see cref="OpenSourceAsync"/>. The old settings stay then.</exception>
	public Task<OpenedModifier> SetSourceAsync(long instance, string id) => OpenPartAsync("source.set", instance, "source", ComputedInputs.Path(id));

	/// <summary>Makes the step of a macro once and keeps it, until <see cref="ClosePartAsync"/>.</summary>
	/// <param name="path">Where it is in the profile, such as <c>routes[2].onPress[0]</c>.</param>
	/// <exception cref="HostException">It has errors, or its code doesn't build.</exception>
	public Task<OpenedModifier> OpenActionAsync(string path) => OpenPartAsync("action.open", null, "action", path);

	/// <summary>Gives the open step its present settings. A run of it ends.</summary>
	/// <exception cref="HostException">As for <see cref="OpenActionAsync"/>. The old settings stay then.</exception>
	public Task<OpenedModifier> SetActionAsync(long instance, string path) => OpenPartAsync("action.set", instance, "action", path);

	private async Task<OpenedModifier> OpenPartAsync(string type, long? instance, string name, string path)
	{
		var document = work.Document;
		return Opened(await host.AskAsync(type, json =>
		{
			if (instance is { } number)
			{
				json.WriteNumber("instance", number);
			}

			json.WriteString("profile", work.ProfileId);
			WriteDocument(json, document);
			json.WriteString(name, path);
		}));
	}

	/// <summary>One frame of a computed input.</summary>
	/// <param name="instance">From <see cref="OpenSourceAsync"/>.</param>
	/// <param name="settings">The inputs that move, by the setting that holds them. A button is 1 while it is held.</param>
	/// <param name="elapsedMs">Since the last one.</param>
	/// <returns>What it gives. NaN if that is no number.</returns>
	/// <exception cref="HostException">Its code threw, hangs or crashed.</exception>
	public async Task<double> StepSourceAsync(long instance, IReadOnlyDictionary<string, double> settings, double elapsedMs) =>
		Finite((await StepAsync(SimulatedKind.Source, instance, new() { Settings = settings.ToImmutableSortedDictionary() }, elapsedMs)).Output);

	/// <summary>One frame of a step of a macro. Nothing of what it sends reaches the PC.</summary>
	/// <param name="instance">From <see cref="OpenActionAsync"/>.</param>
	/// <param name="run">Starts it, from its beginning if it still runs. Otherwise only time passes.</param>
	/// <param name="elapsedMs">Since the last one.</param>
	/// <exception cref="HostException">Its code threw, hangs or crashed.</exception>
	public async Task<ActionFrame> StepActionAsync(long instance, bool run, double elapsedMs)
	{
		var step = await StepAsync(SimulatedKind.Action, instance, new() { Run = run }, elapsedMs);
		return new(step.IsRunning, step.WaitMs, step.Sent);
	}

	/// <summary>Closes a computed input or a step.</summary>
	/// <param name="isSource">A computed input. Otherwise a step.</param>
	public async Task ClosePartAsync(long instance, bool isSource)
	{
		_Inputs.Remove(instance);
		try
		{
			await host.AskAsync(isSource ? "source.close" : "action.close", json => json.WriteNumber("instance", instance));
		}
		catch (Exception exception) when (exception is HostException || IsClosed(exception))
		{
			// It is gone already.
		}
	}

	// ---- Errors in the code -----------------------------------------------------------------------

	private readonly List<StoppedModifier> _Stopped = [];

	/// <summary>What the page has open, so that an error can name its place. The host's message has only the number.</summary>
	private readonly Dictionary<long, (string RouteId, string Path, string Text)> _Places = [];

	/// <summary>Errors that came before the page knew the number.</summary>
	private readonly Dictionary<long, StoppedModifier> _Unplaced = [];

	/// <summary>The modifiers whose code threw, with their present path in the profile.</summary>
	public ImmutableArray<StoppedModifier> Stopped =>
	[
		.._Stopped.Select(stopped => PathNow(stopped) is { } path ? stopped with { Path = path } : null).OfType<StoppedModifier>(),
	];

	/// <summary>Says which route the page shows a modifier for.</summary>
	/// <param name="instance">From <see cref="OpenAsync(ModifierDto)"/>.</param>
	/// <param name="routeId">Is marked if its code throws.</param>
	/// <param name="path">Where the modifier is in the profile.</param>
	/// <param name="modifier">Its present settings.</param>
	public void Place(long instance, string routeId, string path, ModifierDto modifier)
	{
		_Places[instance] = (routeId, path, Serialize(modifier));
		if (_Unplaced.Remove(instance, out var stopped))
		{
			Add(stopped);
		}
	}

	/// <summary>The event modifier.failed.</summary>
	public void OnFailed(JsonElement message)
	{
		var stopped = new StoppedModifier
		{
			Instance = message.GetProperty("instance").GetInt64(),
			Code = Text(message, "code") ?? ModifierFailure.ThrownCode,
			Exception = Text(message, "exception"),
			Message = Text(message, "message") ?? string.Empty,
			File = Text(message, "file"),
			Line = Number(message, "line"),
		};
		if (_Places.ContainsKey(stopped.Instance))
		{
			Add(stopped);
		}
		else
		{
			_Unplaced[stopped.Instance] = stopped;
		}
	}

	private void Add(StoppedModifier stopped)
	{
		var place = _Places[stopped.Instance];
		_Stopped.RemoveAll(other => other.Instance == stopped.Instance || other.RouteId == place.RouteId);
		_Stopped.Add(stopped with { RouteId = place.RouteId, Path = place.Path, Settings = place.Text });
		CheckAgain();
	}

	/// <summary>Null once the modifier has other settings, was removed or is no longer used by its route.</summary>
	private string? PathNow(StoppedModifier stopped)
	{
		var document = work.Document;
		var routes = document.Routes ?? [];
		for (var index = 0; index < routes.Length; index++)
		{
			if (!ProfileIds.Comparer.Equals(routes[index].Id, stopped.RouteId))
			{
				continue;
			}

			foreach (var (slot, own) in ModifierSlots.Of(routes[index]))
			{
				var (modifier, path) = own is CurveReferenceDto reference
					? (document.Curves?.GetValueOrDefault(reference.Curve), $"curves.{reference.Curve}")
					: (own, ModifierStages.Path(document, routes[index], slot));
				if (modifier is not null && Serialize(modifier) == stopped.Settings)
				{
					return path;
				}
			}

			return null;
		}

		return null;
	}

	private static string Serialize(ModifierDto modifier) => JsonSerializer.Serialize(modifier, ProfileJsonContext.Default.ModifierDto);

	/// <summary>
	/// Shows the errors with the other problems. They are warnings, because they don't stop an Apply: only
	/// the instance of the page has stopped, and its input was perhaps one that no game ever gives.
	/// </summary>
	private void ShowStopped()
	{
		_Stopped.RemoveAll(stopped => PathNow(stopped) is null);
		if (_Stopped.Count > 0)
		{
			work.SetRefused(work.Document,
			[
				..Stopped.Select(static stopped => new ProfileProblem
				{
					Severity = ProblemSeverity.Warning, Code = ModifierFailure.ThrownCode, Path = stopped.Path, Message = stopped.Text, Ids = [stopped.RouteId],
				}),
			]);
		}
	}

	/// <summary>Collects all problems again, without those that are over.</summary>
	private void CheckAgain()
	{
		if (work.Custom is { } state)
		{
			_Checked = null;
			work.SetCustom(state);
		}
	}

	// ---- Output of the code -----------------------------------------------------------------------

	public const int MaxOutputLines = 500;
	private readonly Queue<OutputLine> _Output = [];

	/// <summary>What the code wrote to the console, the newest last. Starts empty after a reload.</summary>
	public IReadOnlyCollection<OutputLine> Output => _Output;

	/// <summary>The lines that nobody has seen yet.</summary>
	public int NewOutput { get; private set; }

	/// <summary>The log is open, so every line is seen.</summary>
	public bool ShowsOutput { get; private set; }

	public event Action? OutputChanged;

	public void ShowOutput(bool shows)
	{
		(ShowsOutput, NewOutput) = (shows, 0);
		OutputChanged?.Invoke();
	}

	public void ClearOutput()
	{
		_Output.Clear();
		NewOutput = 0;
		OutputChanged?.Invoke();
	}

	/// <summary>The event custom.output.</summary>
	public void OnOutput(JsonElement message)
	{
		if (!ProfileIds.Comparer.Equals(message.GetProperty("profile").GetString(), work.ProfileId))
		{
			return;
		}

		foreach (var line in message.GetProperty("lines").EnumerateArray())
		{
			Write(new() { At = line.GetProperty("at").GetDateTimeOffset(), Type = Text(line, "modifier"), Text = Text(line, "text") ?? string.Empty });
		}

		if (message.GetProperty("dropped").GetInt32() is > 0 and var dropped)
		{
			Write(new() { At = DateTimeOffset.Now, Text = $"… {dropped} more lines were left out." });
		}

		OutputChanged?.Invoke();

		void Write(OutputLine line)
		{
			_Output.Enqueue(line);
			if (_Output.Count > MaxOutputLines)
			{
				_Output.Dequeue();
			}

			NewOutput = ShowsOutput ? 0 : Math.Min(NewOutput + 1, MaxOutputLines);
		}
	}

	/// <summary>The user lets these packages run on this PC. The build starts with that.</summary>
	/// <exception cref="HostException">It can't be stored.</exception>
	public async Task AgreeAsync(ImmutableArray<PackageDto> packages)
	{
		await host.AskAsync("packages.agree", json =>
		{
			json.WriteString("profile", work.ProfileId);
			json.WriteStartArray("packages");
			foreach (var package in packages)
			{
				json.WriteStartObject();
				json.WriteString("id", package.Id);
				json.WriteString("version", package.Version);
				json.WriteEndObject();
			}

			json.WriteEndArray();
		});
		await LoadAsync();
	}

	/// <summary>Opens a place in the code.</summary>
	/// <param name="program">One of <see cref="Programs"/>.</param>
	/// <param name="file">As the host names it. It starts with the folder of its extension.</param>
	/// <param name="line">The line in that file.</param>
	/// <param name="copyAsync">Puts a text on the clipboard. Gets the place if the program can't be told the line.</param>
	public async Task OpenAsync(CodeProgram program, string file, int? line, Func<string, Task<bool>> copyAsync)
	{
		try
		{
			var reply = await host.AskAsync("custom.open", json =>
			{
				json.WriteString("with", program.Id);
				json.WriteString("file", file);
				if (line is { } number)
				{
					json.WriteNumber("line", number);
				}
			});
			work.Say(Text(reply, "place") is { } place && await copyAsync(place)
				// First what the user has to do something with.
				? $"Path and line copied. {file} opens in {program.Name}."
				: $"{file} opens in {program.Name}.");
		}
		catch (HostException exception)
		{
			work.Say(exception.Message, NoticeKind.Bad);
		}
		catch (Exception exception) when (IsClosed(exception))
		{
		}
	}

	/// <summary>What the app says about the packages that need a permission, by id and version.</summary>
	private readonly Dictionary<(string, string), string> _Origins = [];

	/// <summary>Where a package that needs a permission comes from. Null if the app didn't say.</summary>
	public string? OriginOf(PackageDto package) => _Origins.GetValueOrDefault((package.Id, package.Version));

	private CustomBuildState Read(JsonElement json)
	{
		if (json.TryGetProperty("packagesToAgree", out var packages))
		{
			foreach (var package in packages.EnumerateArray())
			{
				if (Text(package, "origin") is { } origin and not "source")
				{
					var isOnline = origin == "nuget";
					_Origins[(Text(package, "id")!, Text(package, "version")!)] = Text(package, "by") is { Length: > 0 } by
						? isOnline ? $"From nuget.org, by {by}." : $"A file on this PC, made by {by}."
						: isOnline ? "From nuget.org." : "A file on this PC. It doesn’t say who made it.";
				}
			}
		}

		return ReadState(json);
	}

	private static CustomBuildState ReadState(JsonElement json) => new()
	{
		Status = json.GetProperty("state").GetString() switch
		{
			"building" => CustomBuildStatus.Building,
			"ok" => CustomBuildStatus.Ok,
			"failed" => CustomBuildStatus.Failed,
			_ => CustomBuildStatus.None,
		},
		Newer = Text(json, "newer") switch
		{
			"building" => CustomBuildStatus.Building,
			"ready" => CustomBuildStatus.Ok,
			"failed" => CustomBuildStatus.Failed,
			_ => null,
		},
		Loaded = Version(json, "loaded"),
		Built = Version(json, "built"),
		Errors = ReadErrors(json),
		PackagesToAgree = ReadPackages(json, "packagesToAgree"),
		Replaced = ReadPackages(json, "replaced"),
	};

	internal static ImmutableArray<CustomBuildError> ReadErrors(JsonElement json) =>
	[
		..json.GetProperty("errors").EnumerateArray().Select(static error => new CustomBuildError
		{
			File = Text(error, "file"), Line = Number(error, "line"), Column = Number(error, "column"),
			Code = Text(error, "code") ?? string.Empty, Message = Text(error, "message") ?? string.Empty,
		}),
	];

	private static ImmutableArray<PackageDto> ReadPackages(JsonElement json, string name) => !json.TryGetProperty(name, out var packages) ? [] :
	[
		..packages.EnumerateArray().Select(static package => new PackageDto { Id = Text(package, "id")!, Version = Text(package, "version")! }),
	];

	private static CustomBuildVersion? Version(JsonElement json, string name) =>
		json.TryGetProperty(name, out var version) && version.ValueKind == JsonValueKind.Object
			? new()
			{
				Id = version.GetProperty("id").GetString()!,
				BuiltAt = version.GetProperty("builtAt").GetDateTimeOffset(),
				LoadedAt = version.TryGetProperty("loadedAt", out var loadedAt) ? loadedAt.GetDateTimeOffset() : null,
				Packages = ReadPackages(version, "packages"),
			}
			: null;

	private void WriteBranch(Utf8JsonWriter json)
	{
		json.WriteString("profile", work.ProfileId);
		json.WriteString("branch", work.Branch);
	}

	internal static string? Text(JsonElement json, string name) =>
		json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private static int? Number(JsonElement json, string name) =>
		json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

	private static void WriteDocument(Utf8JsonWriter json, ProfileDocument document)
	{
		json.WritePropertyName("document");
		json.WriteRawValue(SharedDevices.Text(document));
	}

	// The page says by itself that the connection is gone.
	private static bool IsClosed(Exception exception) => exception is WebSocketException or OperationCanceledException or ObjectDisposedException;
}

/// <summary>An extension that the user has updated.</summary>
/// <param name="Before">As it was before.</param>
/// <param name="Version">The version that it has gone over to.</param>
/// <param name="IsBuilt">Its code is in use here. Otherwise it can't be built.</param>
public sealed record ExtensionUpdated(Extension Before, string Version, bool IsBuilt);

/// <summary>What a step of a macro did in one frame.</summary>
/// <param name="IsRunning">It wants another frame.</param>
/// <param name="WaitMs">How long the macro still waits because of it.</param>
/// <param name="Sent">What it did, as steps of a macro that do the same.</param>
public sealed record ActionFrame(bool IsRunning, double? WaitMs, ImmutableArray<MacroActionDto> Sent);

public sealed record OpenedModifier
{
	public required long Instance { get; init; }

	/// <summary>Its output also moves while the input stands still.</summary>
	public bool IsContinuous { get; init; }

	/// <summary>Its code threw already.</summary>
	public bool HasFailed { get; init; }
}

/// <summary>A modifier whose code threw while the page showed it.</summary>
public sealed record StoppedModifier
{
	public required long Instance { get; init; }
	public required string Code { get; init; }

	/// <summary>The type of the exception. Null if the whole program ended or hung.</summary>
	public string? Exception { get; init; }

	public required string Message { get; init; }

	/// <summary>The first place in the user's own code, relative to the folder of all code.</summary>
	public string? File { get; init; }

	public int? Line { get; init; }
	public string RouteId { get; init; } = string.Empty;
	public string Path { get; init; } = string.Empty;

	/// <summary>The modifier as it was, to notice other settings.</summary>
	public string Settings { get; init; } = string.Empty;

	public string Text => Code switch
	{
		"custom.timeout" => "Stopped: your code took too long to answer. It may be stuck in a loop.",
		"custom.crashed" => $"Stopped: the program with your code ended. {Message}",
		_ => $"Your code threw {Exception?[(Exception.LastIndexOf('.') + 1)..] ?? "an error"}: {Message}",
	};
}

/// <summary>A line that custom code wrote to the console.</summary>
public sealed record OutputLine
{
	public required DateTimeOffset At { get; init; }

	/// <summary>The type of the modifier that wrote it. Null if that isn't known.</summary>
	public string? Type { get; init; }

	public required string Text { get; init; }
}

/// <summary>Messages of the host about custom code, for people who don't know what it does behind the page.</summary>
public static class CustomErrors
{
	/// <summary>Packages of the profile haven't been allowed to run yet, so nothing was built.</summary>
	public static bool NeedsPermission(HostException exception, Workspace? work) =>
		exception.Code == CustomBuildReport.FailedCode && work?.Custom?.PackagesToAgree.IsDefaultOrEmpty == false;

	public static string Message(HostException exception, Workspace? work) => exception.Code switch
	{
		_ when NeedsPermission(exception, work) => $"{CustomText.NeedsPermission} The problems show the packages.",
		CustomBuildReport.FailedCode => "Your code doesn’t build, so this can’t run yet. The problems show the errors.",
		"apply.busy" => "The last Apply is still waiting for your code to build.",
		"custom.timeout" => "Your code took too long to answer. It may be stuck in a loop.",
		"custom.crashed" => "Your code crashed while it was checked.",
		_ => exception.Message,
	};
}

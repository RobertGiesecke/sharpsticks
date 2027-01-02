using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A sentence about the last change or command. Each one is a new instance, also with the same text.</summary>
public sealed class WorkNotice
{
	public required string Text { get; init; }
	public required NoticeKind Kind { get; init; }

	/// <summary>The change did more than the user may expect, so its notice has a button that takes it back.</summary>
	public bool CanUndo { get; init; }

	/// <summary>What else can be done about it. Null: nothing.</summary>
	public NoticeAction? Action { get; init; }

	/// <summary>Null for no text.</summary>
	public static WorkNotice? Of(string? text, NoticeKind kind = NoticeKind.Done, bool canUndo = false) => text is null ? null : new() { Text = text, Kind = kind, CanUndo = canUndo };
}

/// <summary>
/// The profile being edited. Every change goes through <see cref="Edit"/>, so that undo, the
/// problems and the number of changes to apply stay right.
/// </summary>
public sealed class Workspace
{
	/// <summary>A change that can be taken back, or made again.</summary>
	/// <param name="Document">What the profile is then.</param>
	/// <param name="IsForeign">Another window has made it.</param>
	/// <param name="IsBranch">The edits went to a branch of their own here, see <see cref="Conflict"/>.</param>
	private readonly record struct UndoStep(ProfileDocument Document, bool IsForeign, bool IsBranch = false)
	{
		/// <summary>
		/// The device library after the step. What the step did to it is taken back from the library as it is then: others
		/// change it too, and that stays.
		/// </summary>
		public ImmutableSortedDictionary<string, DeviceDto>? Library { get; init; }

		/// <summary>The step was one of all profiles, which only the app can take back: two device libraries became one. See <see cref="JoinStep.Number"/>.</summary>
		public int? Join { get; init; }

		/// <summary>What has to be said when it is taken back, because the change did something that stays.</summary>
		public Func<string?>? Stays { get; init; }
	}

	private readonly List<UndoStep> _Undo = [];
	private readonly List<UndoStep> _Redo = [];
	private ProfileDocument _Applied;

	// The applied state as the app has it. It is another object only while the editor remembers more than that.
	private ProfileDocument _Stored;
	private int _AppliedDepth;
	private string? _LastKey;

	public Workspace(string profileId, int revision, ProfileDocument document, string branch = BranchList.MainId)
	{
		ProfileId = profileId;
		Branch = branch;
		Revision = revision;
		Activation = document.Activation;
		Document = _Applied = _Stored = document;
		Check();
	}

	public string ProfileId { get; }

	/// <summary>The branch that is edited. It doesn't have to be the one that runs.</summary>
	public string Branch { get; private set; }

	/// <summary>Names the branch among those of all profiles.</summary>
	public string Key => $"{ProfileId}/{Branch}";

	/// <summary>Another window has changed the same values, so the edits of this one are on their own branch. Null if not, or if that is settled.</summary>
	public BranchConflict? Conflict { get; private set; }

	/// <summary>Undo has reached the step that made the branch of the <see cref="Conflict"/>. Only the app can take it back.</summary>
	public event Action? ConflictUndone;

	/// <summary>Undo has reached the step that joined two device libraries, with its number. Only the app can take it back, for all profiles.</summary>
	public event Action<int>? JoinUndone;

	/// <summary>Of a branch that doesn't run it is always 0.</summary>
	public int Revision { get; private set; }

	/// <summary>
	/// How the profile starts. It belongs to the profile and to no branch or version, and the app saves it at once: it
	/// is no edit, so <see cref="Document"/> doesn't say it, and undo doesn't change it.
	/// </summary>
	public ActivationDto? Activation { get; private set; }

	/// <summary>The app has saved how the profile starts.</summary>
	/// <param name="revision">Of the stored profile, if this is the branch that has changed with it and nothing else has.</param>
	public void SetStart(ActivationDto? activation, int? revision)
	{
		Activation = activation;
		Revision = revision ?? Revision;
		if (!KnowsWindowInFront)
		{
			// Whether it pauses is what one of the warnings is about.
			Problems = Find(Document);
		}

		Changed?.Invoke();
	}

	/// <summary>
	/// False where the app says that this PC doesn't tell which window is in front, as with Wayland. What asks for a
	/// program in front then has a warning among the <see cref="Problems"/>, which is not in the profile.
	/// </summary>
	public bool KnowsWindowInFront { get; private set; } = true;

	public void SetKnowsWindowInFront(bool knows)
	{
		if (knows != KnowsWindowInFront)
		{
			KnowsWindowInFront = knows;
			_CheckedApplied = null;
			Problems = Find(Document);
			Changed?.Invoke();
		}
	}
	public ProfileDocument Document { get; private set; }
	public ImmutableArray<ProfileProblem> Problems { get; private set; } = [];
	public string LayerId { get; private set; } = LayerDto.MainId;
	public string? RouteId { get; private set; }

	/// <summary>What the last change did besides what was asked for. Gone with the next change, undo or Apply.</summary>
	public WorkNotice? Notice { get; private set; }

	/// <summary>What Undo or Redo has done just now. Gone with the next change.</summary>
	public UndoneStep? Undone { get; private set; }

	/// <summary>
	/// The part of the selected route's modifier that was asked for with the last selection. A new instance each
	/// time, so that the details can tell a second request for the same part from the first.
	/// </summary>
	public StageRequest? Stage { get; private set; }

	/// <summary>The custom step whose settings are shown. Only that kind of step has some.</summary>
	public StepPlace? Step { get; private set; }

	/// <summary>The mode whose expression is shown, see <see cref="ModeCondition"/>.</summary>
	public ConditionPlace? Condition { get; private set; }

	/// <summary>The types from the user's own code and packages, and how their build goes. Null until the host has answered.</summary>
	public CustomBuildState? Custom { get; private set; }

	public CustomKinds Kinds => Custom?.Kinds ?? CustomKinds.Empty;

	/// <summary>Those of this PC, without what is secret. Null until the app has answered.</summary>
	public StoredConnections? Connections { get; private set; }

	/// <summary>A profile can name one that isn't there, or one that lacks something.</summary>
	public void SetConnections(StoredConnections connections)
	{
		Connections = connections;
		Check();
		Changed?.Invoke();
	}

	/// <summary>What is set for all profiles. Null until the app has answered.</summary>
	public StoredDefaults? DefaultsOfThisPc { get; private set; }

	/// <summary>Why what is set for all profiles can't be read or changed. Null if it can.</summary>
	public string? DefaultsProblem { get; private set; }

	public void SetDefaults(StoredDefaults defaults, string? problem)
	{
		(DefaultsOfThisPc, DefaultsProblem) = (defaults, problem);
		Check();
		Changed?.Invoke();
	}

	/// <summary>Asks the host about custom code. Null in a page without a host.</summary>
	public CustomCode? Code { get; set; }

	/// <summary>What the steps of macros can choose on this PC. Null without an app.</summary>
	public MacroCalls? Calls { get; set; }

	/// <summary>Something that isn't in the profile looks different now.</summary>
	internal void Redraw() => Changed?.Invoke();

	public event Action? Changed;

	public bool CanUndo => _Undo.Count > 0;
	public bool CanRedo => _Redo.Count > 0;

	/// <summary>What the buttons say, because a change of another window is not one the user remembers from here.</summary>
	public string UndoText => _Undo switch
	{
		[.., { IsBranch: true }] => "Undo the new branch, and take the values from the other window",
		[.., { Join: not null }] => "Undo the one device library, for all profiles",
		[.., { IsForeign: true }] => "Undo the last change, made in another window",
		_ => "Undo the last change",
	};
	public string RedoText => _Redo is [.., { IsForeign: true }] ? "Redo the change made in another window" : "Redo";

	/// <summary>What the button would do now. Null if there is nothing to do, or only the app can do it. It is worked out each time.</summary>
	public UndoneStep? Next(bool isRedo) => (isRedo ? _Redo : _Undo) is [.., { IsBranch: false, Join: null } step]
		? new() { Before = Document, After = Reach(step, out _), IsRedo = isRedo, IsForeign = step.IsForeign }
		: null;

	/// <summary>
	/// What the last change was if the app has to know: <see cref="EditorSession.VersionCause"/> or
	/// <see cref="EditorSession.TakeOverCause"/>. It keeps what there was before as a version then. Null for all others.
	/// </summary>
	public string? Cause { get; set; }

	public int Errors => Problems.Count(static problem => problem.Severity == ProblemSeverity.Error);

	/// <summary>
	/// The profile as it is stored, which is what Start runs and what runs. Edits get there by themselves while it
	/// doesn't run, and with Apply while it does.
	/// </summary>
	public ProfileDocument Applied => _Applied;

	/// <summary><see cref="Applied"/> without what the editor remembers since then.</summary>
	public ProfileDocument Stored => _Stored;

	/// <summary>Whether Start can run the stored profile. Edits with errors are kept next to it.</summary>
	public bool CanStart
	{
		get
		{
			if (ReferenceEquals(Document, _Applied) || Errors == 0)
			{
				return Errors == 0;
			}

			if (_CheckedApplied is not { } known || !ReferenceEquals(known.Document, _Applied) || !ReferenceEquals(known.Custom, Custom))
			{
				_CheckedApplied = known = (_Applied, Custom, Find(_Applied).All(static problem => problem.Severity != ProblemSeverity.Error));
			}

			return known.IsValid;
		}
	}

	// Asked with every rendering, but only another stored profile or another build changes the answer.
	private (ProfileDocument Document, CustomBuildState? Custom, bool IsValid)? _CheckedApplied;

	/// <summary>What <see cref="ModeRoutes"/> found last.</summary>
	internal (ProfileDocument Document, string Layer, IReadOnlyList<ModeRoute> Routes)? KnownRoutes { get; set; }

	/// <summary>How many changes Apply would send. Zero if the profile is as it was applied.</summary>
	public int Pending => ReferenceEquals(Document, _Applied) ? 0 : Math.Max(1, _Undo.Count < _AppliedDepth
		? _AppliedDepth - _Undo.Count
		: _Undo.Skip(_AppliedDepth).Count(static step => !step.IsBranch));

	/// <summary>Whether the app has to keep a draft: changes that aren't applied, or only something that the editor remembers.</summary>
	public bool NeedsDraft => Pending > 0 || !ReferenceEquals(_Applied, _Stored);

	public ImmutableArray<LayerDto> Layers => Document.Layers is { IsDefaultOrEmpty: false } layers
		? layers
		: [new() { Id = LayerDto.MainId }];

	public LayerDto Layer => Layers.FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, LayerId)) ?? Layers[0];

	public RouteDto? Route => RouteId is null
		? null
		: (Document.Routes ?? []).FirstOrDefault(route => route.Id == RouteId);

	/// <param name="change">Returns the changed document, or the same one to change nothing.</param>
	/// <param name="key">Changes in a row with the same key are one step for undo, such as one drag.</param>
	/// <param name="describe">Gets the profile before and after, and returns the <see cref="Notice"/>.</param>
	/// <param name="asks">The notice is about new problems, so it is shown with a button that leads to their list.</param>
	/// <param name="canUndo">See <see cref="WorkNotice.CanUndo"/>.</param>
	public void Edit(Func<ProfileDocument, ProfileDocument> change, string? key = null, Func<ProfileDocument, ProfileDocument, string?>? describe = null,
		bool asks = false, bool canUndo = false)
	{
		var next = change(Document);
		if (!ReferenceEquals(next, Document))
		{
			Edit(SharedDevices.Current.Settle(Document, next), key, describe, asks, canUndo);
		}
	}

	/// <summary>
	/// The same for what is moved between the device library and the profile, wherever changes of a device go otherwise.
	/// Nothing happens in a profile that follows no library.
	/// </summary>
	/// <param name="change">Gets the devices of the library and what the profile has itself. See <see cref="DeviceLibrary"/>.</param>
	/// <param name="canUndo">See <see cref="WorkNotice.CanUndo"/>.</param>
	public void EditLibrary(Func<ImmutableSortedDictionary<string, DeviceDto>, ImmutableSortedDictionary<string, DeviceDto>, LibraryAndOwn> change,
		Func<ProfileDocument, ProfileDocument, string?>? describe = null, bool asks = false, bool canUndo = false) =>
		EditStored((profile, library) =>
		{
			var now = change(library, profile.Devices!);
			return (ReferenceEquals(now.Own, profile.Devices) ? profile : profile with { Devices = now.Own }, now.Library);
		}, describe, asks, canUndo: canUndo);

	/// <summary>The same for a change that is also one of the rest of the profile, such as a device that gets the id that the library has for it.</summary>
	/// <param name="change">Gets the profile as it is stored, so its devices are only what it has itself, and the library. It returns both.</param>
	/// <param name="library">For a profile that follows none yet, and does after this.</param>
	/// <param name="canUndo">See <see cref="WorkNotice.CanUndo"/>.</param>
	public void EditStored(
		Func<ProfileDocument, ImmutableSortedDictionary<string, DeviceDto>, (ProfileDocument Profile, ImmutableSortedDictionary<string, DeviceDto> Library)> change,
		Func<ProfileDocument, ProfileDocument, string?>? describe = null, bool asks = false, ImmutableSortedDictionary<string, DeviceDto>? library = null,
		bool canUndo = false)
	{
		if ((Document.DeviceFile is null ? library : Document.Followed?.Library) is not { } known)
		{
			return;
		}

		var stored = FollowedDevices.Stored(Document);
		var (next, now) = change(stored, known);
		if (!ReferenceEquals(next, stored) || !ReferenceEquals(now, known))
		{
			Edit(FollowedDevices.Of(next, now), null, describe, asks, canUndo);
		}
	}

	private readonly Dictionary<FreeKind, object> _LastOutputs = [];

	/// <summary>The output of a kind that was chosen last since the profile was opened. Null if none was.</summary>
	internal object? LastOutput(FreeKind kind) => _LastOutputs.GetValueOrDefault(kind);

	/// <summary>Remembers for <see cref="LastOutput"/> that the user has chosen an output.</summary>
	internal void Chose(object output)
	{
		if (PickerFree.KindOf(output) is { } kind)
		{
			_LastOutputs[kind] = output;
		}
	}

	/// <summary>The last change also did something that undo can't take back.</summary>
	/// <param name="what">The sentence about it, as it is when the change is undone. Null if it isn't so anymore.</param>
	internal void SayWhenUndone(Func<string?> what)
	{
		if (_Undo.Count > 0)
		{
			_Undo[^1] = _Undo[^1] with { Stays = what };
		}
	}

	/// <summary>An expression that somebody is still writing. The profile gets it when it is complete.</summary>
	public ButtonSourceDto? Draft { get; set; }

	/// <summary>Counts what the user has changed here. Undo, and what comes from elsewhere, doesn't count.</summary>
	public int Edits { get; private set; }

	private void Edit(ProfileDocument next, string? key, Func<ProfileDocument, ProfileDocument, string?>? describe, bool asks, bool canUndo = false)
	{
		Edits++;
		Undone = null;
		next = DirectSources.Tidy(ZoneLinks.Follow(Document, next, Kinds), Draft);
		Notice = WorkNotice.Of(describe?.Invoke(Document, next), asks ? NoticeKind.Ask : NoticeKind.Done, canUndo);
		if (key is null || key != _LastKey)
		{
			_Undo.Add(new(Document, IsForeign: false));
		}

		_Undo[^1] = _Undo[^1] with { Library = next.Followed?.Library };
		_LastKey = key;
		_Redo.Clear();
		Step = Step is null ? null : CustomSteps.Follow(Document, next, Step);
		Condition = Condition is null ? null : ConditionPlace.Follow(Document, next, Condition);
		Document = next;
		Check();
		Changed?.Invoke();
	}

	/// <summary>
	/// Puts facts into the profile that the user didn't edit, such as what a connected device reports about itself. No
	/// step for undo and no notice. Only call it when the profile is about to be sent anyway: it counts as not applied.
	/// </summary>
	/// <param name="goesToLibrary">Where facts about a device go that follows the device library.</param>
	public void Restate(Func<ProfileDocument, ProfileDocument> change, bool goesToLibrary)
	{
		var next = change(Document);
		if (!ReferenceEquals(next, Document))
		{
			Document = SharedDevices.Current.Settle(Document, next, goesToLibrary);
			Check();
		}
	}

	/// <summary>
	/// Another profile, window or program has changed the device library. Nothing here is done by that, so it is no step for
	/// undo. The steps that are there take back only what they did themselves, see <see cref="Reach"/>.
	/// </summary>
	/// <param name="library">With the changes made here that aren't saved yet. Null if it can't be read anymore.</param>
	/// <param name="stored">As its file has it.</param>
	/// <param name="keepsApplied">The game goes on with the devices as they were, until Apply.</param>
	public void FollowLibrary(ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? stored, bool keepsApplied)
	{
		var before = Document;
		Document = FollowedDevices.Of(before, library);
		if (!SharedDevices.IsSame(before.Followed?.Library, library))
		{
			// What it said was about the library before.
			Notice = null;
		}

		if (!keepsApplied && FollowedDevices.IsSameFile(_Applied, before))
		{
			var isStored = ReferenceEquals(_Stored, _Applied);
			_Applied = ReferenceEquals(_Applied, before) ? Document : FollowedDevices.Of(_Applied, stored);
			_Stored = isStored ? _Applied : FollowedDevices.Of(_Stored, stored);
		}

		_LastKey = null;
		Check();
		Changed?.Invoke();
	}

	/// <summary>
	/// Something that only the editor remembers, see <see cref="EditorMemory"/>. It is stored with the profile, but it is
	/// nothing to undo and nothing to apply: every state that is known here has it from now on.
	/// </summary>
	/// <param name="now">The profile with it.</param>
	public void Remember(ProfileDocument now)
	{
		KeepMemory(now);
		Changed?.Invoke();
	}

	private void KeepMemory(ProfileDocument now)
	{
		if (ReferenceEquals(EditorMemory.Keep(Document, now), Document) && ReferenceEquals(EditorMemory.Keep(_Applied, now), _Applied))
		{
			return;
		}

		// What was the same object still is, because zero changes to apply means that.
		var kept = new Dictionary<ProfileDocument, ProfileDocument>(ReferenceEqualityComparer.Instance);
		(Document, _Applied) = (With(Document), With(_Applied));
		foreach (var steps in (ReadOnlySpan<List<UndoStep>>)[_Undo, _Redo])
		{
			for (var i = 0; i < steps.Count; i++)
			{
				steps[i] = steps[i] with { Document = With(steps[i].Document) };
			}
		}

		ProfileDocument With(ProfileDocument document) =>
			kept.TryGetValue(document, out var known) ? known : kept[document] = EditorMemory.Keep(document, now);
	}

	/// <summary>The next edit starts a new undo step, even with the same key.</summary>
	public void EndStep() => _LastKey = null;

	public void Undo() => Move(_Undo, _Redo);
	public void Redo() => Move(_Redo, _Undo);

	private void Move(List<UndoStep> from, List<UndoStep> to)
	{
		if (from.Count == 0)
		{
			return;
		}

		var step = from[^1];
		if (step.IsBranch)
		{
			ConflictUndone?.Invoke();
			return;
		}

		if (step.Join is { } join)
		{
			// Without the others, this profile would follow another library than they do.
			JoinUndone?.Invoke(join);
			return;
		}

		var next = Reach(step, out var left);
		to.Add(new(Document, step.IsForeign) { Library = next.Followed?.Library, Stays = step.Stays });
		var selected = OverrideEdits.Find(this, RouteId ?? string.Empty);
		Step = Step is null ? null : CustomSteps.Follow(Document, next, Step);
		Condition = Condition is null ? null : ConditionPlace.Follow(Document, next, Condition);
		Document = next;
		from.RemoveAt(from.Count - 1);
		_LastKey = null;
		Undone = new() { Before = to[^1].Document, After = next, IsRedo = ReferenceEquals(from, _Redo), IsForeign = step.IsForeign };
		Notice = WorkNotice.Of(left, NoticeKind.Ask) ?? (ReferenceEquals(from, _Undo) ? WorkNotice.Of(step.Stays?.Invoke()) : null);
		Check();
		if (selected is not null)
		{
			// Going back over an override: from the mode's own copy to the inherited route, or the other way.
			// The row that takes the other one's place stays selected.
			var id = RouteId ?? selected.Hides.FirstOrDefault()?.Line.Route.Id;
			var rows = ModeRoutes.For(this);
			RouteId = rows.Any(row => row.Line.Route.Id == id)
				? id
				: rows.FirstOrDefault(row => row.Hides.Any(hidden => hidden.Line.Route.Id == id))?.Line.Route.Id ?? RouteId;
		}

		Changed?.Invoke();
	}

	/// <summary>
	/// The state that a step leads to. Its device library is the one of now without what the step did to it: what others
	/// have changed there since stays, also where that was the same thing.
	/// </summary>
	/// <param name="left">What to say about that. Null if there is nothing.</param>
	private ProfileDocument Reach(UndoStep step, out string? left)
	{
		left = null;
		if (step.Document.Followed is not { } then)
		{
			return step.Document;
		}

		ImmutableSortedDictionary<string, DeviceDto>? library;
		if (Document.Followed is not { } now || !FollowedDevices.IsSameFile(Document, step.Document))
		{
			library = SharedDevices.Current.Find(step.Document.DeviceFile)?.Devices ?? then.Library;
		}
		else if (now.Library is null || then.Library is null || step.Library is null)
		{
			library = now.Library;
		}
		else
		{
			(library, var kept) = DeviceLibrary.Undo(now.Library, DeviceLibrary.Changes(then.Library, step.Library));
			if (!kept.IsEmpty)
			{
				var names = kept.Select(static change => change.Device).Distinct().Select(alias => $"“{library.GetValueOrDefault(alias)?.Name ?? then.Library.GetValueOrDefault(alias)?.Name ?? alias}”");
				left = $"{string.Join(" and ", names)} was changed in the device library since, so that stays as it is there.";
			}
		}

		// Zero changes to apply means the same object, so equal states stay one.
		return SharedDevices.IsSame(library, then.Library) ? step.Document
			: FollowedDevices.Of(step.Document, library) is var next && SharedDevices.IsSame(next, _Applied) ? _Applied
			: next;
	}

	/// <param name="applied">What was sent. The profile may have been changed since.</param>
	public void MarkApplied(int revision, ProfileDocument applied)
	{
		SetApplied(revision, applied);
		_LastKey = null;
		Notice = null;
		Changed?.Invoke();
	}

	/// <summary>
	/// The app has stored this state by itself. Nothing the user could notice: undo goes on across it, and a drag or a
	/// text that is being typed stays one step. So there is no <see cref="Changed"/> either.
	/// </summary>
	/// <param name="saved">What was sent. The profile may have been changed since.</param>
	public void MarkSaved(int revision, ProfileDocument saved) => SetApplied(revision, saved);

	/// <summary>The edits are on a new branch from now on. That is one step for undo.</summary>
	/// <param name="start">What the branch begins with.</param>
	public void BranchOff(string branch, ProfileDocument start, BranchConflict conflict)
	{
		(Branch, Conflict) = (branch, conflict);
		_Undo.Add(new(Document, IsForeign: true, IsBranch: true) { Library = Document.Followed?.Library });
		SetApplied(0, start);
		_Redo.Clear();
		_LastKey = null;
		Notice = null;
		Undone = null;
		Changed?.Invoke();
	}

	/// <summary>The other window has gone on while this one took its values, and there are new conflicts.</summary>
	public void SetConflict(BranchConflict? conflict)
	{
		Conflict = conflict;
		if (conflict is null)
		{
			ForgetBranchStep();
		}

		Changed?.Invoke();
	}

	/// <summary>The conflicts are settled, and the edits go on where they began.</summary>
	/// <param name="next">The profile with the edits of both windows.</param>
	public void GoBackTo(string branch, (int Revision, ProfileDocument Document) applied, ProfileDocument next)
	{
		(Branch, Conflict) = (branch, null);
		ForgetBranchStep();
		Adopt(next, applied);
	}

	private void ForgetBranchStep()
	{
		var at = _Undo.FindIndex(static step => step.IsBranch);
		if (at >= 0)
		{
			_Undo.RemoveAt(at);
			_AppliedDepth -= at < _AppliedDepth ? 1 : 0;
		}
	}

	private void SetApplied(int revision, ProfileDocument applied)
	{
		Revision = revision;
		_Stored = _Applied = applied;
		var known = EditorMemory.Keep(applied, Document);
		if (!ReferenceEquals(known, applied))
		{
			// It was sent before the editor remembered more. The same state is one object here.
			var text = ProfileJson.Write(known);
			_Applied = _Undo.Select(static step => step.Document).Append(Document).LastOrDefault(state => ProfileJson.Write(state) == text) ?? known;
		}

		FindApplied();
	}

	private void FindApplied()
	{
		var depth = ReferenceEquals(Document, _Applied) ? -1 : _Undo.FindLastIndex(step => ReferenceEquals(step.Document, _Applied));
		_AppliedDepth = depth < 0 ? _Undo.Count : depth;
	}

	/// <summary>
	/// Another window or program has changed the profile. That is one step for undo here, so nothing it
	/// replaces is lost. What is selected stays, or its neighbor is selected if it is gone.
	/// </summary>
	/// <param name="next">The profile with its changes that aren't applied.</param>
	/// <param name="applied">The profile without them and its revision, if that is new.</param>
	/// <param name="notice">What the user couldn't see happen. Edits come in all the time and need none.</param>
	/// <param name="join">It is a part of a step of all profiles.</param>
	public void Adopt(ProfileDocument next, (int Revision, ProfileDocument Document)? applied = null, string? notice = null, JoinStep? join = null)
	{
		next = SharedDevices.Current.Settle(Document, next);
		KeepMemory(next);

		// Zero changes to apply means the same object, so equal documents become one.
		var text = ProfileJson.Write(next);
		next = IsNext(Document) ? Document : IsNext(_Applied) ? _Applied : next;

		if (!ReferenceEquals(next, Document))
		{
			var selected = RouteId;
			var rows = selected is null ? [] : ModeRoutes.For(this);
			// A page that has missed the event finds the state before the joining.
			var joined = join is { IsUndone: true } ? _Undo.FindIndex(step => step.Join == join.Number) : _Undo.FindLastIndex(step => step.Join is not null && IsNext(step.Document));
			if (join is { IsUndone: true } || joined >= 0)
			{
				ForgetJoin(joined, next, text);
			}
			else
			{
				_Undo.Add(new(Document, IsForeign: true) { Library = next.Followed?.Library, Join = join?.Number });
			}

			_Redo.Clear();
			Step = Step is null ? null : CustomSteps.Follow(Document, next, Step);
			Condition = Condition is null ? null : ConditionPlace.Follow(Document, next, Condition);
			Document = next;
			_LastKey = null;
			Cause = null;
			Notice = null;
			Undone = null;
			Check();
			if (selected is not null && RouteId is null)
			{
				RouteId = Neighbor([..rows.Select(static row => row.Line.Route.Id)], selected);
			}
		}

		if (applied is { } now)
		{
			SetApplied(now.Revision, IsNext(now.Document) ? next : now.Document);
		}
		else
		{
			if (IsNext(_Applied))
			{
				(_Stored, _Applied) = (ReferenceEquals(_Stored, _Applied) ? next : _Stored, next);
			}

			FindApplied();
		}

		if (notice is not null)
		{
			Notice = WorkNotice.Of(notice);
		}

		Changed?.Invoke();

		bool IsNext(ProfileDocument other) => ReferenceEquals(other, next) || ProfileJson.Write(other) == text;
	}

	/// <summary>
	/// The app has taken the joining back. Undo goes on with what was done before it. No step may lead to a state with the one library
	/// again: then only this profile would follow it.
	/// </summary>
	/// <param name="at">The step of the joining. Negative if this profile was opened after it.</param>
	/// <param name="text">The one of <paramref name="next"/>.</param>
	private void ForgetJoin(int at, ProfileDocument next, string text)
	{
		var before = at < 0 ? next : _Undo[at].Document;
		_Undo.RemoveRange(Math.Max(at, 0), _Undo.Count - Math.Max(at, 0));
		if (ProfileJson.Write(before) != text)
		{
			// What was edited here since then, and the app didn't have yet.
			_Undo.Add(new(before, IsForeign: false) { Library = next.Followed?.Library });
		}
	}

	/// <summary>
	/// The app doesn't take the joining back. Undo must get past it, but a step from before it holds the whole profile with the devices
	/// of the other library, so those can't be undone either. Nothing happens if something was edited since: Undo comes to that first.
	/// </summary>
	/// <param name="number">See <see cref="JoinedLibraries.Number"/>.</param>
	/// <returns>Whether there were changes before it.</returns>
	public bool GiveUpJoin(int number)
	{
		if (_Undo is not [.., { Join: { } join }] || join != number)
		{
			return false;
		}

		var hasEarlier = _Undo.Count > 1;
		_Undo.Clear();
		_LastKey = null;
		FindApplied();
		Changed?.Invoke();
		return hasEarlier;
	}

	/// <summary>The route that comes after one that is gone, or else the one before it.</summary>
	/// <param name="before">The mode's routes while it was still there.</param>
	private string? Neighbor(List<string> before, string gone)
	{
		var at = before.IndexOf(gone);
		var now = ModeRoutes.For(this).Select(static row => row.Line.Route.Id).ToHashSet();
		return at < 0 ? null : before.Skip(at + 1).Concat(before.Take(at).Reverse()).FirstOrDefault(now.Contains);
	}

	public void SelectLayer(string layerId)
	{
		LayerId = layerId;
		Step = null;
		Condition = null;
		Changed?.Invoke();
	}

	/// <param name="routeId">The route, or null for none.</param>
	/// <param name="stage">The part of its modifier that the details should show, see <see cref="Place.Stage"/>.</param>
	public void SelectRoute(string? routeId, string? stage = null)
	{
		RouteId = routeId;
		Stage = routeId is null || stage is null ? null : new(routeId, stage);
		Step = null;
		Condition = null;
		_LastKey = null;
		Changed?.Invoke();
	}

	public void SelectStep(StepPlace? step)
	{
		Step = step;
		Condition = null;
		_LastKey = null;
		Changed?.Invoke();
	}

	public void SelectCondition(ConditionPlace? place)
	{
		Condition = place;
		Step = null;
		_LastKey = null;
		Changed?.Invoke();
	}

	public void SetCustom(CustomBuildState state)
	{
		Custom = state;
		CustomNames.Use(Kinds);
		// They have the names of outputs in them.
		KnownRoutes = null;
		Check();
		Changed?.Invoke();
	}

	/// <summary>Adds what only the code of a custom type finds wrong with its settings.</summary>
	/// <param name="document">What was checked. The answer to an older state is of no use.</param>
	/// <param name="problems">Everything the host found, also what is known here.</param>
	public void SetRefused(ProfileDocument document, ImmutableArray<ProfileProblem> problems)
	{
		var added = problems.Where(problem => !Problems.Any(known => known.Code == problem.Code && known.Path == problem.Path)).ToImmutableArray();
		if (ReferenceEquals(document, Document) && Custom?.Status == CustomBuildStatus.Ok && !added.IsEmpty)
		{
			Problems = [..Problems, ..added];
			Changed?.Invoke();
		}
	}

	/// <summary>The page is drawn again, because something is known now that isn't in the profile.</summary>
	public void Refresh() => Changed?.Invoke();

	/// <summary>Shows a message as a notice, or none.</summary>
	/// <param name="message">Whole sentences.</param>
	/// <param name="kind">A failure stays until it is closed, and what was done leaves by itself.</param>
	public void Say(string? message, NoticeKind kind = NoticeKind.Done)
	{
		Notice = WorkNotice.Of(message, kind);
		Changed?.Invoke();
	}

	/// <summary>Says that something was done that isn't in the profile, with a button for it.</summary>
	/// <param name="message">Whole sentences.</param>
	internal void Say(string message, NoticeAction action)
	{
		Notice = new() { Text = message, Kind = NoticeKind.Done, Action = action };
		Changed?.Invoke();
	}

	private void Check()
	{
		// Undo can take away the mode or the route that is selected.
		if (!Layers.Any(layer => ProfileIds.Comparer.Equals(layer.Id, LayerId)))
		{
			LayerId = LayerDto.MainId;
		}

		if (RouteId is not null && Route is null)
		{
			RouteId = null;
		}

		Problems = Find(Document);
	}

	private ImmutableArray<ProfileProblem> Find(ProfileDocument document)
	{
		try
		{
			var problems = WithoutPending(ProfileValidator.Validate(SharedDevices.Load(document) with { Connections = Connections, DefaultsOfThisPc = DefaultsOfThisPc }, Kinds, KnowsWindowInFront));

			// How the profile starts is not in the document here (Activation).
			return FocusWarnings.OfStart(Activation, KnowsWindowInFront) is { } pause ? problems.Insert(0, pause) : problems;
		}
		catch (ProfileException exception)
		{
			return exception.Problems;
		}
	}

	/// <summary>
	/// A type that is unknown only because its code isn't built must not stop an Apply: the host waits for
	/// the build then and decides. While it builds there is nothing to fix, and after a failure the errors
	/// of the build say what is.
	/// </summary>
	private ImmutableArray<ProfileProblem> WithoutPending(ImmutableArray<ProfileProblem> problems) => Custom?.Status switch
	{
		null or CustomBuildStatus.Building => problems.RemoveAll(ProfileValidator.IsUnknownType),
		CustomBuildStatus.Failed => [..problems.Select(static problem => ProfileValidator.IsUnknownType(problem) ? problem with { Severity = ProblemSeverity.Warning } : problem)],
		_ => problems,
	};
}

/// <summary>An inherited route that doesn't work in this mode, because of a nearer route or a block.</summary>
/// <param name="SameOutput">It is replaced because of its output; otherwise by name or because of its input.</param>
/// <param name="WasBlocked">A mode in between had already blocked it.</param>
public sealed record HiddenRoute(RouteLine Line, LayerDto From, bool SameOutput = false, bool WasBlocked = false)
{
	/// <summary>The row is a block of this very route. Nothing took its place then.</summary>
	public bool IsBlock { get; init; }

	/// <summary>What the list says after the struck-out route.</summary>
	/// <param name="mode">The name of <see cref="From"/>.</param>
	public string Why(string mode) => SameOutput ? "hidden, same output" : IsBlock ? $"blocked, from {mode}" : $"replaced from {mode}";
}

/// <summary>One line of the route list of a mode.</summary>
/// <param name="From">The mode an inherited route or block comes from. Null for the mode's own.</param>
public sealed record ModeRoute(RouteLine Line, LayerDto? From)
{
	/// <summary>The block that switches off the route of this line. <see cref="From"/> is then the mode with the block.</summary>
	public BlockDto? Block { get; init; }

	/// <summary>The inherited routes this one replaces.</summary>
	public List<HiddenRoute> Hides { get; } = [];
}

public static class ModeRoutes
{
	/// <summary>
	/// The routes that work in the mode, and those that it or a parent blocks. Which ones work comes
	/// from the same report as the profile's checks; one that is replaced is listed under the route
	/// that replaces it. A row keeps its place when the mode changes: inherited routes stay in the
	/// order of their own mode, from the root mode down; a route that replaces inherited ones sits
	/// where the first of them was; the mode's routes that replace nothing come last. One that will replace some with its first
	/// output stands below the first of them until then.
	/// </summary>
	/// <remarks>Every pane asks for them on every selection, so they are kept until the document or the mode is another one.</remarks>
	public static IReadOnlyList<ModeRoute> For(Workspace workspace)
	{
		var (document, layer) = (workspace.Document, workspace.Layer.Id);
		if (workspace.KnownRoutes is not { } known || !ReferenceEquals(known.Document, document) || known.Layer != layer)
		{
			workspace.KnownRoutes = known = (document, layer, WithWaiting(document, workspace.Layer, Find(document, workspace.Layer)));
		}

		return known.Routes;
	}

	/// <summary>Where the selected route gets its name, if that is in another mode: a macro that is inherited or blocked here. Null for all others.</summary>
	public static CardStep? NameElsewhere(Workspace workspace) =>
		workspace.RouteId is { } id && For(workspace).FirstOrDefault(row => row.Line.Route.Id == id) is { Line.Route: MacroRouteDto macro } row && (row.From is not null || row.Block is not null)
			? new(new() { Profile = workspace.ProfileId, Mode = macro.Layer, Route = macro.Id }, CardField.RouteName)
			: null;

	/// <summary>
	/// The inherited routes that go on beside a route of this mode because none of its zones has an output yet. The first output
	/// replaces them. Empty for every other route.
	/// </summary>
	public static ImmutableArray<HiddenRoute> UntilOutput(Workspace workspace, RouteDto route)
	{
		var layer = workspace.Layer;
		return ProfileIds.Comparer.Equals(route.Layer, layer.Id) ? UntilOutput(workspace.Document, layer, route) : [];
	}

	private static ImmutableArray<HiddenRoute> UntilOutput(ProfileDocument document, LayerDto layer, RouteDto route)
	{
		if (route is not ZonesRouteDto { Zones: { IsDefaultOrEmpty: false } zones } waiting || !route.SendsNothing())
		{
			return [];
		}

		// As if it had one that no other route has.
		var sending = waiting with { Zones = zones.SetItem(0, zones[0] with { Target = new OutputButtonTargetDto { Output = string.Empty, Button = 0 } }) };
		var row = Find(document with { Routes = document.Routes.OrEmpty().Replace(route, sending) }, layer).First(row => ReferenceEquals(row.Line.Route, sending));
		return [..row.Hides.Where(static hidden => hidden is { WasBlocked: false, IsBlock: false } && !hidden.Line.Route.SendsNothing())];
	}

	/// <summary>So that a route stays where it is when it gets its first output.</summary>
	private static List<ModeRoute> WithWaiting(ProfileDocument document, LayerDto layer, List<ModeRoute> rows)
	{
		var below = new Dictionary<ModeRoute, List<ModeRoute>>(ReferenceEqualityComparer.Instance);
		foreach (var row in rows.Where(static row => row.Block is null && row.Hides.Count == 0 && row.Line.Route.SendsNothing()))
		{
			var waitsFor = UntilOutput(document, layer, row.Line.Route);
			if (!waitsFor.IsEmpty && rows.Find(other => waitsFor.Any(hidden => ReferenceEquals(hidden.Line.Route, other.Line.Route))) is { } first)
			{
				(below.TryGetValue(first, out var others) ? others : below[first] = []).Add(row);
			}
		}

		return below.Count == 0 ? rows
			: [..rows.Except(below.Values.SelectMany(static waiting => waiting), ReferenceEqualityComparer.Instance).Cast<ModeRoute>().SelectMany(row => below.TryGetValue(row, out var waiting) ? waiting.Prepend(row) : [row])];
	}

	private static List<ModeRoute> Find(ProfileDocument document, LayerDto layer)
	{
		var text = new RouteText(document);
		var result = new List<ModeRoute>();
		var rows = new Dictionary<RouteDto, ModeRoute>(ReferenceEqualityComparer.Instance);
		var places = new Dictionary<string, (int Depth, int Index)>();

		// The nearest mode comes first, so the row of a route that hides others is there before them. A
		// route with several parts, such as zones, is gone only if all of them are. Those that send nothing count only alone.
		foreach (var parts in LayerReport.For(document, layer).Routes
			         .GroupBy(static status => status.Route, ReferenceEqualityComparer.Instance))
		{
			var status = parts.OrderBy(static part => part.Zone is { Target: null }).ThenBy(static part => !part.IsActive).First();
			var route = status.Route;
			// The nearest mode has distance 0, so the root mode comes first.
			places[route.Id] = (-status.Distance, places.Count);
			var line = text.Line(route);
			if (status.IsActive)
			{
				Add(new(line, status.Distance == 0 ? null : status.From));
				continue;
			}

			var reason = status.HiddenBy[0];
			if (reason.Block is { } block)
			{
				var row = new ModeRoute(line, reason.Distance == 0 ? null : reason.Layer) { Block = block };
				row.Hides.Add(new(line, status.From) { IsBlock = true });
				Add(row);
			}
			else if (reason.By is { } by && rows.TryGetValue(by, out var owner))
			{
				// The route that hides this one can itself be replaced. Then this is the row that replaced it.
				rows[route] = owner;
				owner.Hides.Add(new(line, status.From,
					reason.Kind is HideKind.SameTarget or HideKind.OutputAxisTaken,
					status.HiddenBy.Any(static other => other.Block is not null)));
			}

			void Add(ModeRoute row)
			{
				rows[route] = row;
				result.Add(row);
			}
		}

		// List.Sort is not stable, and the places are unique, so OrderBy with them is enough.
		return
		[
			..result.OrderBy(row => row.Hides.Count == 0
				? places[row.Line.Route.Id]
				: row.Hides.Min(hidden => places[hidden.Line.Route.Id])),
		];
	}
}

/// <summary>The value of an axis at each step from the device to the output.</summary>
/// <param name="Raw">What the device reports, -1 to 1 over its travel.</param>
/// <param name="Normalized">After range, invert and deadzone.</param>
/// <param name="Scaled">After scale and offset. This goes into the curve.</param>
/// <param name="Curved">What comes out of the curve. NaN if the modifier can't be worked out in the page.</param>
/// <param name="Output">What the game receives.</param>
public readonly record struct AxisStages(double Raw, double Normalized, double Scaled, double Curved, double Output)
{
	/// <summary>Of an input that nobody knows the position of.</summary>
	public static AxisStages Unknown => new(double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
}

public static class AxisMath
{
	/// <summary>What a source makes of a position of its axis: the library's own arithmetic for range, invert and deadzone.</summary>
	/// <param name="raw">-1 to 1.</param>
	/// <param name="source">As the profile reads it, see <see cref="RouteReading"/>.</param>
	public static double Normalize(double raw, AxisSourceDto source)
	{
		if (source is MouseAxisSourceDto mouse)
		{
			return mouse.Invert == true ? -raw : raw;
		}

		if (source is not DeviceAxisSourceDto axis)
		{
			return raw;
		}

		var mode = axis.Mode ?? AxisMode.Signed;
		return AxisArithmetic.Read(AxisArithmetic.FromTravel(raw, mode), mode, axis.Invert == true, axis.Deadzone ?? 0.0);
	}

	/// <summary>
	/// The route in the library's simulator, with every other input at rest. Where the page can't run the route
	/// (a computed input, a custom modifier), the stages up to the curve are worked out here and the rest is NaN.
	/// </summary>
	public static AxisStages Stages(ProfileDocument document, RouteDto route, double raw, CustomKinds? kinds)
	{
		if (RouteSimulation.For(document, route, kinds) is { } simulation)
		{
			return simulation.Stages(raw);
		}

		if (!RouteModifier.Has(route) || RouteReading.Source(document, route, kinds) is not { } source)
		{
			return new(raw, raw, raw, double.NaN, double.NaN);
		}

		var normalized = Normalize(raw, source);
		var scaled = route is AxisRouteDto axis ? AxisArithmetic.Route(normalized, axis.Scale ?? 1.0, axis.Offset ?? 0.0) : normalized;
		var curved = RouteModifier.Curve(document, RouteModifier.Get(route)) is { } curve
			? Curves.Runtime(Curves.ToCurve(curve.Dto)).Apply(scaled, null!, ApplyMode.Peek)
			: double.NaN;
		return new(raw, normalized, scaled, curved, AxisArithmetic.Output(curved));
	}
}

/// <summary>The modifier of a route and how to put a changed one back.</summary>
public static class RouteModifier
{
	public static bool Has(RouteDto route) => route is AxisRouteDto or AxisToMouseRouteDto or AxisToScrollRouteDto;

	public static ModifierDto? Get(RouteDto route) => route switch
	{
		AxisRouteDto axis => axis.Modifier,
		AxisToMouseRouteDto mouse => mouse.Modifier,
		AxisToScrollRouteDto scroll => scroll.Modifier,
		_ => null,
	};

	public static RouteDto Set(RouteDto route, ModifierDto? modifier) => route switch
	{
		AxisRouteDto axis => axis with { Modifier = modifier },
		AxisToMouseRouteDto mouse => mouse with { Modifier = modifier },
		AxisToScrollRouteDto scroll => scroll with { Modifier = modifier },
		_ => route,
	};

	/// <summary>
	/// The plain curve behind a modifier, if it is one: the route's own, or a shared one by its id.
	/// "No modifier" is a straight line of the route's own. Null for every other kind of modifier.
	/// </summary>
	public static (CurveDto? Dto, string? SharedId)? Curve(ProfileDocument document, ModifierDto? modifier) => modifier switch
	{
		null => (null, null),
		CurveDto curve => (curve, null),
		CurveReferenceDto reference when document.Curves?.GetValueOrDefault(reference.Curve) is CurveDto shared => (shared, reference.Curve),
		_ => null,
	};

	/// <summary>The axis the route reads, if its range, direction and deadzone can be set here.</summary>
	public static AxisSourceDto? Source(RouteDto route) => route switch
	{
		AxisRouteDto axis => axis.Source,
		AxisToMouseRouteDto mouse => mouse.Source,
		AxisToScrollRouteDto scroll => scroll.Source,
		_ => null,
	};

	public static RouteDto WithSource(RouteDto route, AxisSourceDto source) => route switch
	{
		AxisRouteDto axis => axis with { Source = source },
		AxisToMouseRouteDto mouse => mouse with { Source = source },
		AxisToScrollRouteDto scroll => scroll with { Source = source },
		_ => route,
	};

	public static ProfileDocument Replace(ProfileDocument document, string routeId, Func<RouteDto, RouteDto> change)
	{
		var routes = document.Routes ?? [];
		for (var index = 0; index < routes.Length; index++)
		{
			if (routes[index].Id == routeId)
			{
				var changed = change(routes[index]);
				return Equals(changed, routes[index]) ? document : document with { Routes = routes.SetItem(index, changed) };
			}
		}

		return document;
	}

	/// <summary>A few words for the list: what the modifier does to the axis.</summary>
	public static string Shape(ProfileDocument document, ModifierDto? modifier) => modifier switch
	{
		null => "Linear",
		CurveDto curve => curve.Name ?? Shape(curve),
		// Without a name of its own a shared modifier is described like any other, not by its id. One that only leads to
		// another could lead back to itself.
		CurveReferenceDto reference => document.Curves?.GetValueOrDefault(reference.Curve) switch
		{
			null => "Missing curve",
			{ Name: { } name } => name,
			CurveReferenceDto => "Shared curve",
			ModifierChainDto chain when chain.Steps.OrEmpty().Length == 1 => "Shared curve",
			var shared => Shape(document, shared),
		},
		BlendedCurveDto => "Blended",
		SmoothingDto => modifier.Name ?? SmoothingFields.Name,
		WhenPressedDto or AxisValueDto => ModifierStages.Name(document, modifier, new(document)),
		ModifierChainDto chain => chain.Name ?? Steps(chain, step => Part(document, step)),
		CustomModifierDto custom => custom.Name ?? CustomText.Name(custom.Type),
		IUnsupportedDto => "Not supported",
		_ => modifier.Name ?? AxisModifierFields.NameOf(modifier) ?? string.Empty,
	};

	/// <summary>The two sides of a blend, such as "Stick + Precision".</summary>
	internal static string Sides(ProfileDocument document, BlendedCurveDto blend) => $"{Part(document, blend.Normal)} + {Part(document, blend.Precision)}";

	/// <summary>One of the modifiers inside another.</summary>
	private static string Part(ProfileDocument document, ModifierDto? modifier) =>
		Count(document, modifier) ?? InRow(document, modifier) ?? (modifier is BlendedCurveDto blend ? Sides(document, blend) : Shape(document, modifier));

	/// <summary>"6 points" for a curve through them, where the room is for what it is like and not for what it is.</summary>
	/// <returns>Null for everything else, and for one with a name.</returns>
	internal static string? InRow(ProfileDocument document, ModifierDto? modifier) =>
		SharedModifiers.Resolve(document, modifier) is PointCurveDto { Name: null } points ? SharedUses.Count(points.Points.OrEmpty().Length, "point") : null;

	/// <summary>Several modifiers in a few words: "Stick, then Soft center", and from three steps on "Stick, then 2 more".</summary>
	internal static string Steps(ModifierChainDto chain, Func<ModifierDto, string> name) => chain.Steps.OrEmpty() switch
	{
		[] => "Linear",
		[var only] => name(only),
		[var first, var second] => $"{name(first)}, then {name(second)}",
		[var first, .. var others] => string.Create(CultureInfo.InvariantCulture, $"{name(first)}, then {others.Length} more"),
	};

	/// <summary>
	/// "2 steps" for a list without a name inside another modifier. With the steps themselves, nobody could tell which of them
	/// are still inside.
	/// </summary>
	/// <returns>Null if it is something else.</returns>
	internal static string? Count(ProfileDocument document, ModifierDto? modifier) =>
		SharedModifiers.Resolve(document, modifier) is ModifierChainDto { Name: null } chain && chain.Steps.OrEmpty().Length is > 1 and var count
			? string.Create(CultureInfo.InvariantCulture, $"{count} steps")
			: null;

	/// <summary>What differs from a straight line, the first two of it.</summary>
	private static string Shape(CurveDto curve) => CardFacts.Differences(curve) switch
	{
		[] => "Linear",
		[var first, var second, _, ..] => $"{first}, {second} and more",
		var all => string.Join(", ", all),
	};
}

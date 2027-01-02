using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The versions of the branch that a workspace shows, and what the selected one is compared with. The list in the
/// middle of the page and the details beside it both show this.
/// </summary>
public sealed class VersionsView
{
	/// <summary>For <see cref="CompareWith"/>: the version before the selected one, so that the differences are what that one changed.</summary>
	public const string Previous = CompareChoices.Previous;

	/// <summary>For <see cref="CompareWith"/>: what there is now.</summary>
	public const string Now = CompareChoices.Now;

	/// <summary>A drag changes the profile all the time. The numbers in the list follow when it rests.</summary>
	private static readonly TimeSpan _CountDelay = TimeSpan.FromMilliseconds(300);

	/// <summary>For the moment until the counting starts, and the pauses in it.</summary>
	public TimeProvider Clock { get; set; } = TimeProvider.System;

	private static readonly ConditionalWeakTable<Workspace, VersionsView> Views = [];

	private readonly Workspace _Work;

	// A version never changes, so each is asked for once. Null for one that can't be read.
	private readonly Dictionary<string, Task<ProfileDocument?>> _Documents = [];
	private readonly Dictionary<string, string> _Unreadable = [];

	// By the version and the one before it, which can be another one after some were deleted.
	private readonly Dictionary<(string Version, string Before), int> _Changed = [];
	private readonly Dictionary<string, int> _ToNow = [];
	private ProfileDocument? _CountedFor;
	private (CancellationTokenSource Stop, ProfileDocument Now, ImmutableArray<ListedVersion> Versions)? _Counting;
	private (string Branch, int Revision, bool IsRunning, int Stamp, int Changes)? _Loaded;

	/// <summary>What was kept or named in this window. The other branches of a profile list it too, and nobody tells them.</summary>
	private static int _Changes;

	// Comparing writes both documents as text, so the answer is kept until one of them is another.
	private (ProfileDocument Now, ProfileDocument Before, ProfileDocument After, ImmutableArray<ChangedItem> Items)? _Compared;
	private (ProfileDocument Now, ProfileDocument Then, HashSet<(string, string)> Keys)? _Since;

	private VersionsView(Workspace work) => _Work = work;

	public static VersionsView Of(Workspace work) => Views.GetValue(work, static work => new(work));

	/// <summary>All that the app has, newest first. Also the states that branches were started with.</summary>
	private ImmutableArray<ListedVersion> _Stored = [];

	/// <summary>The versions of all branches, newest first.</summary>
	public ImmutableArray<ListedVersion> All { get; private set; } = [];

	/// <summary>Those of the shown branch, newest first.</summary>
	public ImmutableArray<ListedVersion> Versions { get; private set; } = [];

	public bool IsListed { get; private set; }

	/// <summary>What didn't work last.</summary>
	public (string Text, string Why)? Error { get; private set; }

	/// <summary>
	/// <see cref="Previous"/> unless the user chooses <see cref="Now"/> or the id of a version. It stays when another version
	/// is selected, so that the arrow keys walk through what each one changed.
	/// </summary>
	public string CompareWith { get; private set; } = Previous;

	public event Action? Changed;

	// ---- Other branches --------------------------------------------------------------------------

	private const string BranchPrefix = "branch:";

	/// <summary>The branches of the profile as the app lists them.</summary>
	public ImmutableArray<ListedBranch> Branches { get; set; } = [];

	/// <summary>The versions of the other branches, newest first.</summary>
	private ImmutableArray<ListedVersion> _Foreign = [];

	private readonly Dictionary<string, Task<BranchState?>> _States = [];
	private readonly Dictionary<string, string> _BranchFailures = [];
	private readonly Dictionary<string, int> _NotHere = [];
	private readonly Dictionary<string, int> _NotApplied = [];

	/// <summary>Those whose number in <see cref="_NotHere"/> is about what is known now.</summary>
	private readonly HashSet<string> _CountedBranches = [];

	public ImmutableArray<ListedBranch> OtherBranches => [..Branches.Where(branch => branch.Id != _Work.Branch)];

	/// <summary>What <see cref="PaneSelection.Version"/> is for the line of a branch.</summary>
	public static string KeyOf(string branch) => BranchPrefix + branch;

	public ImmutableArray<ListedVersion> VersionsOf(string branch) => [.._Foreign.Where(version => version.Branch == branch)];

	/// <summary>The selected line is another branch, or a version of one.</summary>
	public (ListedBranch Branch, ListedVersion? Version)? SelectedOther
	{
		get
		{
			var key = PaneSelection.Of(_Work).Version;
			var version = _Foreign.FirstOrDefault(version => version.Id == key);
			var id = version?.Branch ?? (key?.StartsWith(BranchPrefix, StringComparison.Ordinal) == true ? key[BranchPrefix.Length..] : null);
			return OtherBranches.FirstOrDefault(branch => branch.Id == id) is { } branch ? (branch, version) : null;
		}
	}

	/// <summary>What was done on a branch, up to one of its versions or until now. Null while it isn't known.</summary>
	public BranchState? StateOf(string branch, ListedVersion? version)
	{
		if (!_States.TryGetValue(branch, out var asked) || !asked.IsCompletedSuccessfully || asked.Result is not { } state)
		{
			return null;
		}

		// The same object each time, so that what is worked out from it can be kept.
		return version is null ? state : DocumentOf(version) is not { } document ? null
			: _VersionState is { } known && ReferenceEquals(known.Start, state.Start) && ReferenceEquals(known.Theirs, document) ? known
			: _VersionState = state with { Theirs = document };
	}

	private BranchState? _VersionState;

	/// <summary>Why a branch or version can't be shown.</summary>
	/// <param name="key">As in <see cref="PaneSelection.Version"/>.</param>
	public string? BranchFailure(string key) => _BranchFailures.GetValueOrDefault(key) ?? _Unreadable.GetValueOrDefault(key);

	/// <summary>How many items of a branch aren't here. Null while that isn't known.</summary>
	public int? NotHere(string branch) => _NotHere.TryGetValue(branch, out var count) ? count : null;

	/// <summary>How many items of a branch have edits that aren't applied. 0 while that isn't known.</summary>
	public int NotApplied(string branch) => _NotApplied.GetValueOrDefault(branch);

	/// <summary>Asks for the state in a version that a branch is compared with.</summary>
	public async Task LoadVersionAsync(HostConnection host, ListedVersion version)
	{
		if (_Documents.ContainsKey(version.Id))
		{
			return;
		}

		try
		{
			await AskAsync(host, version);
		}
		catch (Exception exception) when (exception is System.Net.WebSockets.WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself.
			return;
		}

		Changed?.Invoke();
	}

	/// <param name="isAgain">Also if it is known, because it can have changed.</param>
	public async Task LoadBranchAsync(HostConnection host, string branch, bool isAgain = false)
	{
		if (isAgain)
		{
			_States.Remove(branch);
			_CountedBranches.Remove(branch);
		}

		var isNew = !_States.ContainsKey(branch);
		try
		{
			await AskStateAsync(host, branch);
			if (SelectedOther?.Version is { } version)
			{
				foreach (var needed in new[] { version, Before(version) })
				{
					if (needed is not null && !_Documents.ContainsKey(needed.Id))
					{
						isNew = true;
						await AskAsync(host, needed);
					}
				}
			}
		}
		catch (Exception exception) when (exception is System.Net.WebSockets.WebSocketException or OperationCanceledException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself.
			return;
		}

		if (isNew)
		{
			Changed?.Invoke();
			CountSoon(host);
		}
	}

	private Task<BranchState?> AskStateAsync(HostConnection host, string branch)
	{
		return _States.TryGetValue(branch, out var known) ? known : _States[branch] = Ask();

		async Task<BranchState?> Ask()
		{
			_BranchFailures.Remove(KeyOf(branch));
			try
			{
				return await ProfileVersions.CompareAsync(host, _Work.ProfileId, branch, _Work.Branch);
			}
			catch (Exception exception) when (exception is HostException or ProfileException)
			{
				_BranchFailures[KeyOf(branch)] = exception.Message;
				return null;
			}
			catch
			{
				_States.Remove(branch);
				throw;
			}
		}
	}

	// ---- Versions of the shown branch -------------------------------------------------------------

	/// <summary>Null for the line "Now", also without a choice of the user.</summary>
	public ListedVersion? Selected => Find(PaneSelection.Of(_Work).Version);

	/// <summary>The version before the selected one. The oldest has none.</summary>
	public ListedVersion? BeforeSelected => Selected is { } selected ? Before(selected) : null;

	/// <summary>
	/// The last version of the shown branch, so that the differences to it are what was changed since. On a branch without one,
	/// that is where the branch starts. Null if the profile has no version yet.
	/// </summary>
	public ListedVersion? BeforeNow => _Stored.FirstOrDefault(version => version.Branch == _Work.Branch)
		?? FindStored(Branches.FirstOrDefault(branch => branch.Id == _Work.Branch)?.From) ?? Versions.FirstOrDefault();

	/// <summary>The version that the user has chosen to compare with, if it isn't the selected one itself.</summary>
	private ListedVersion? Chosen => Find(CompareWith) is { } chosen && chosen.Id != Selected?.Id ? chosen : null;

	/// <summary>
	/// What the selected line is compared with. Null for what there is now, which the oldest version is compared with too. For
	/// the line "Now" itself, null means that there is nothing to compare it with.
	/// </summary>
	public ListedVersion? Other => Chosen ?? (Selected is null ? BeforeNow : CompareWith == Now ? null : BeforeSelected);

	/// <summary>The differences are what the selected version changed, or what was changed since the last one.</summary>
	public bool ComparesWithPrevious => Chosen is null && Other is not null;

	/// <summary>Why the selected version, or the one it is compared with, can't be shown.</summary>
	public (string Text, string Why)? Failure =>
		new[] { Selected, Other }.FirstOrDefault(version => version is not null && _Unreadable.ContainsKey(version.Id)) is { } unreadable
			? ("This version can’t be read.", _Unreadable[unreadable.Id])
			: null;

	/// <summary>The state in the selected version. Null while it isn't known.</summary>
	public ProfileDocument? Document => DocumentOf(Selected);

	/// <summary>What changed from the older to the newer of the two that are compared. Null while that isn't known.</summary>
	public ImmutableArray<ChangedItem>? Differences
	{
		get
		{
			if ((Selected is null ? DocumentOf(Other) : Document) is not { } document)
			{
				return null;
			}

			var (before, after) = (document, _Work.Document);
			if (Selected is { } selected && Other is { } other)
			{
				if (DocumentOf(other) is not { } otherDocument)
				{
					return null;
				}

				// The names sort by time.
				(before, after) = string.CompareOrdinal(other.Id, selected.Id) < 0 ? (otherDocument, document) : (document, otherDocument);
			}

			if (_Compared is not { } known || !ReferenceEquals(known.Now, _Work.Document) || !ReferenceEquals(known.Before, before) || !ReferenceEquals(known.After, after))
			{
				_Compared = known = (_Work.Document, before, after, VersionChanges.Compare(_Work, before, after));
			}

			return known.Items;
		}
	}

	/// <summary>
	/// The state from which "Take back" gets the item, which undoes the shown change in the profile as it is now. Null if
	/// that can't be done: something uses it, or the item was changed again since the selected version.
	/// </summary>
	public ProfileDocument? TakesBackFrom(ChangedItem item)
	{
		// What is there now has the change, so any version can be the one that it is taken back to.
		if (item.IsUsed || (Selected is null ? DocumentOf(Other) : Document) is not { } document)
		{
			return null;
		}

		if (Selected is null || Other is not { } other)
		{
			return CanRestore(document) ? document : null;
		}

		if (!ComparesWithPrevious)
		{
			return null;
		}

		if (_Since is not { } since || !ReferenceEquals(since.Now, _Work.Document) || !ReferenceEquals(since.Then, document))
		{
			_Since = since = (_Work.Document, document, VersionChanges.Keys(document, _Work.Document, _Work.Kinds));
		}

		return since.Keys.Contains(item.Key) || DocumentOf(other) is not { } then || !CanRestore(then) ? null : then;

		// Without a library here, a device that came from one can only get the settings it had, and may have them already.
		bool CanRestore(ProfileDocument state) => item.Key is not ("devices", { Length: > 0 } alias) || !ShownChanges.IsWhole(_Work.Document, state, alias)
			|| ShownChanges.Restore(_Work.Document, state, alias) is not null;
	}

	public ListedVersion? Find(string? id) => id is null ? null : Versions.FirstOrDefault(version => version.Id == id);

	/// <summary>Any version that the app has, also the state that a branch was started with.</summary>
	public ListedVersion? FindStored(string? id) => id is null ? null : _Stored.FirstOrDefault(version => version.Id == id);

	/// <summary>The one it was made from. For the first version of a branch, that is where the branch starts.</summary>
	public ListedVersion? Before(ListedVersion version) => FindStored(version.Parent);

	/// <summary>What a version changed since the one before it. Null while that isn't known.</summary>
	public ImmutableArray<ChangedItem>? ChangesOf(ListedVersion version) =>
		DocumentOf(version) is { } after && DocumentOf(Before(version)) is { } before ? VersionChanges.Compare(_Work, before, after) : null;

	/// <summary>The branch whose changes were merged into a version. Null if nothing was, or empty if the branch is gone.</summary>
	public string? MergedInto(ListedVersion version) => version.MergedFrom is null ? null
		: Branches.FirstOrDefault(branch => branch.Id == FindStored(version.MergedFrom)?.Branch)?.Name ?? string.Empty;

	private (ImmutableArray<ListedBranch> Branches, ImmutableArray<ListedVersion> Versions, VersionGraph Graph)? _Graph;

	/// <summary>For the lines "Now", <see cref="OtherBranches"/> and <see cref="All"/>, in this order.</summary>
	public VersionGraph Graph
	{
		get
		{
			if (_Graph is not { } known || known.Branches != Branches || known.Versions != All)
			{
				_Graph = known = (Branches, All, new(Branches,
				[
					new(_Work.Branch, null),
					..OtherBranches.Select(static branch => new GraphLine(branch.Id, null)),
					..All.Select(static version => new GraphLine(version.Branch, version.Id)),
				], version => FindStored(version)?.Parent));
			}

			return known.Graph;
		}
	}

	/// <summary>The state in a version. Null while it isn't known.</summary>
	public ProfileDocument? DocumentOf(ListedVersion? version) =>
		version is not null && _Documents.TryGetValue(version.Id, out var asked) && asked.IsCompletedSuccessfully ? WithDevicesOfNow(version.Id, asked.Result) : null;

	/// <summary>
	/// A version that follows the same device library as the profile has it as it is now, also after it was changed: the
	/// library is not part of a version, so it is never a difference to it.
	/// </summary>
	private ProfileDocument? WithDevicesOfNow(string id, ProfileDocument? document)
	{
		var now = _Work.Document;
		if (document is null || !FollowedDevices.IsSameFile(document, now) || ReferenceEquals(document.Followed?.Library, now.Followed?.Library))
		{
			return document;
		}

		var current = SharedDevices.Current.WithLibraryOf(document, now);
		_Documents[id] = Task.FromResult<ProfileDocument?>(current);
		return current;
	}

	/// <summary>How many items a version changed since the one before it. Null if that isn't known or there is none.</summary>
	public int? ChangedIn(ListedVersion version) => Before(version) is { } before && _Changed.TryGetValue((version.Id, before.Id), out var count) ? count : null;

	/// <summary>How many items are different now. Null while that isn't known.</summary>
	public int? DifferencesToNow(ListedVersion version) => _ToNow.TryGetValue(version.Id, out var count) ? count : null;

	public void Compare(string? with)
	{
		CompareWith = string.IsNullOrEmpty(with) ? Previous : with;
		Changed?.Invoke();
	}

	/// <summary>From the version before to now, and back.</summary>
	public void SwitchCompare() => Compare(ComparesWithPrevious ? Now : Previous);

	/// <summary>Asks for the list if it can be another one than before.</summary>
	/// <param name="stamp">Another number says that the app has kept or named a version.</param>
	public async Task LoadAsync(HostConnection host, bool isRunning, int stamp)
	{
		var wanted = (_Work.Branch, _Work.Revision, isRunning, stamp, _Changes);
		if (_Loaded == wanted)
		{
			return;
		}

		if (_Loaded?.Branch != _Work.Branch)
		{
			(_Stored, All, Versions, _Foreign, IsListed) = ([], [], [], [], false);
		}

		_Loaded = wanted;
		Error = null;
		try
		{
			var versions = await ProfileVersions.ListAsync(host, _Work.ProfileId);
			if (_Loaded == wanted)
			{
				_Stored = versions;
				All = [.._Stored.Where(static version => !version.IsStart)];
				Versions = [..All.Where(version => version.Branch is null || version.Branch == _Work.Branch)];
				_Foreign = [..All.Where(version => version.Branch is not null && version.Branch != _Work.Branch)];
				IsListed = true;

				// Something was kept, maybe on another branch, or the last state in common is another one.
				_States.Clear();
				_CountedBranches.Clear();
			}
		}
		catch (HostException exception)
		{
			Error = ("The versions can’t be read.", exception.Message);
		}

		Changed?.Invoke();
	}

	/// <summary>Asks for the states that the details need and that aren't known yet.</summary>
	public async Task LoadSelectedAsync(HostConnection host)
	{
		foreach (var version in Range is [var newest, .., var oldest] ? new ListedVersion?[] { Before(oldest) ?? oldest, newest } : [Selected, Other])
		{
			if (version is not null && !_Documents.ContainsKey(version.Id))
			{
				await AskAsync(host, version);
				Changed?.Invoke();
			}
		}
	}

	private Task<ProfileDocument?> AskAsync(HostConnection host, ListedVersion version)
	{
		return _Documents.TryGetValue(version.Id, out var known) ? known : _Documents[version.Id] = Ask();

		async Task<ProfileDocument?> Ask()
		{
			try
			{
				return await ProfileVersions.GetAsync(host, _Work.ProfileId, version.Stored);
			}
			catch (Exception exception) when (exception is HostException or ProfileException)
			{
				_Unreadable[version.Id] = exception.Message;
				return null;
			}
			catch
			{
				// The connection is gone. The next one can be asked again.
				_Documents.Remove(version.Id);
				throw;
			}
		}
	}

	/// <summary>
	/// Counts what is different in each version, a moment after the last change of the profile. The page stays usable
	/// meanwhile, and shows the numbers from before.
	/// </summary>
	public void CountSoon(HostConnection host)
	{
		if (ReferenceEquals(_CountedFor, _Work.Document) && All.All(IsCounted)
		    && OtherBranches.All(branch => _CountedBranches.Contains(branch.Id)))
		{
			return;
		}

		if (_Counting is { } running && ReferenceEquals(running.Now, _Work.Document) && running.Versions == All)
		{
			return;
		}

		StopCounting();
		var stop = new CancellationTokenSource();
		_Counting = (stop, _Work.Document, All);
		_ = CountAsync(host, stop.Token);
	}

	/// <summary>Both numbers of a version are known, or can't be. The version before it is another one after some were merged or deleted.</summary>
	private bool IsCounted(ListedVersion version) => _Unreadable.ContainsKey(version.Id)
		|| _ToNow.ContainsKey(version.Id) && (Before(version) is not { } before || _Unreadable.ContainsKey(before.Id) || _Changed.ContainsKey((version.Id, before.Id)));

	public void StopCounting()
	{
		_Counting?.Stop.Cancel();
		_Counting = null;
	}

	private async Task CountAsync(HostConnection host, CancellationToken cancellation)
	{
		try
		{
			await Task.Delay(_CountDelay, Clock, cancellation);
			var now = _Work.Document;
			var isNew = !ReferenceEquals(_CountedFor, now);
			foreach (var version in All)
			{
				if (await AskAsync(host, version) is not { } document || !isNew && IsCounted(version))
				{
					continue;
				}

				// Lets the browser draw and take keys in between. A page has only one thread.
				await Task.Delay(TimeSpan.FromMilliseconds(1), Clock, cancellation);
				_ToNow[version.Id] = VersionChanges.Keys(document, now, _Work.Kinds).Count;
				if (Before(version) is { } before && !_Changed.ContainsKey((version.Id, before.Id)) && await AskAsync(host, before) is { } former)
				{
					_Changed[(version.Id, before.Id)] = VersionChanges.Keys(former, document, _Work.Kinds).Count;
				}

				cancellation.ThrowIfCancellationRequested();
				Changed?.Invoke();
			}

			foreach (var branch in OtherBranches)
			{
				if (!isNew && _CountedBranches.Contains(branch.Id))
				{
					continue;
				}

				var state = await AskStateAsync(host, branch.Id);
				await Task.Delay(TimeSpan.FromMilliseconds(1), Clock, cancellation);
				if (state is not null)
				{
					_NotHere[branch.Id] = BranchMerge.Compare(_Work, state).Length;
					_NotApplied[branch.Id] = state.NotApplied;
				}

				_CountedBranches.Add(branch.Id);
				Changed?.Invoke();
			}

			(_CountedFor, _Counting) = (now, null);
		}
		catch (OperationCanceledException)
		{
			// It starts again, or nobody sees the list anymore.
		}
		catch (Exception exception) when (exception is System.Net.WebSockets.WebSocketException or ObjectDisposedException)
		{
			// The connection is gone, which the page says by itself.
		}
	}

	/// <summary>Gives a version another name, or takes it away.</summary>
	public Task NameAsync(HostConnection host, ListedVersion version, string name) => ChangeAsync(host, "The version can’t be named.", async () =>
	{
		await ProfileVersions.NameAsync(host, _Work.ProfileId, version.Id, name);
		return static () => { };
	});

	/// <summary>Gives a version another note, or takes it away.</summary>
	public Task NoteAsync(HostConnection host, ListedVersion version, string note) => ChangeAsync(host, "The note can’t be kept.", async () =>
	{
		await ProfileVersions.NoteAsync(host, _Work.ProfileId, version.Id, note);
		return static () => { };
	});

	/// <summary>Deletes a version. The app refuses that if something needs it, and says what.</summary>
	/// <returns>Whether it is gone.</returns>
	public async Task<bool> DeleteAsync(HostConnection host, ListedVersion version)
	{
		var isGone = false;
		await ChangeAsync(host, null, async () =>
		{
			await ProfileVersions.DeleteAsync(host, _Work.ProfileId, version.Id);
			return () =>
			{
				isGone = true;
				PaneSelection.Of(_Work).SelectVersion(null);
			};
		});
		return isGone;
	}

	/// <summary>Brings a deleted version back.</summary>
	public Task UndeleteAsync(HostConnection host, ListedVersion version) => ChangeAsync(host, null, async () =>
	{
		await ProfileVersions.RestoreAsync(host, _Work.ProfileId, version.Id);
		return () => PaneSelection.Of(_Work).SelectVersion(version.Id);
	});

	// ---- Several neighbors ------------------------------------------------------------------------

	/// <summary>The range is only there as long as its first version is the selected one.</summary>
	private (string Anchor, string End)? _RangeEnds;

	/// <summary>The selected version, of whatever branch.</summary>
	private ListedVersion? SelectedAny => Selected ?? SelectedOther?.Version;

	/// <summary>The end of the range that the arrow keys move. Null for the selected version itself.</summary>
	public string? RangeEnd => Range.IsEmpty ? null : _RangeEnds!.Value.End;

	/// <summary>Neighboring versions of one branch that are selected together, newest first. Empty if there is only one.</summary>
	public ImmutableArray<ListedVersion> Range
	{
		get
		{
			if (_RangeEnds is not var (anchor, end) || SelectedAny is not { } selected || selected.Id != anchor)
			{
				return [];
			}

			ImmutableArray<ListedVersion> siblings = [..Siblings(selected)];
			var (one, other) = (siblings.IndexOf(selected), siblings.IndexOf(siblings.FirstOrDefault(version => version.Id == end)!));
			return one < 0 || other < 0 || one == other ? [] : siblings[Math.Min(one, other)..(Math.Max(one, other) + 1)];
		}
	}

	/// <summary>The versions of the same branch. Those of a removed branch are no neighbors of each other: they could be of different ones.</summary>
	private IEnumerable<ListedVersion> Siblings(ListedVersion version) => version.Branch is null ? [] : All.Where(other => other.Branch == version.Branch);

	/// <summary>Selects everything from the selected version to another one of its branch.</summary>
	/// <returns>False if they don't belong together.</returns>
	public bool ExtendTo(string? id)
	{
		if (SelectedAny is not { } selected || !Siblings(selected).Any(version => version.Id == id))
		{
			return false;
		}

		_RangeEnds = (selected.Id, id!);
		Changed?.Invoke();
		return true;
	}

	/// <summary>Only one version is selected again.</summary>
	public void EndRange()
	{
		if (_RangeEnds is not null)
		{
			_RangeEnds = null;
			Changed?.Invoke();
		}
	}

	/// <summary>Moves the end of the range to the next version of the branch.</summary>
	/// <returns>The new end, or null if there is none.</returns>
	public string? ExtendBy(int step)
	{
		if (SelectedAny is not { } selected)
		{
			return null;
		}

		var siblings = Siblings(selected).ToList();
		var end = RangeEnd ?? selected.Id;
		var next = siblings.FindIndex(version => version.Id == end) + step;
		return next >= 0 && next < siblings.Count && ExtendTo(siblings[next].Id) ? siblings[next].Id : null;
	}

	/// <summary>The names of the branches that start from one of the older versions in the range, which has to stay then.</summary>
	public ImmutableArray<string> StartingInRange => [..Branches.Where(branch => Range.Skip(1).Any(version => version.Id == branch.From)).Select(static branch => branch.Name)];

	/// <summary>Whether there are two neighbors that can become one, see <see cref="MergeRangeAsync"/>.</summary>
	public bool CanMerge => All.Where(static version => version.Branch is not null).GroupBy(static version => version.Branch)
		.Any(own => own.Skip(1).Any(older => !Branches.Any(branch => branch.From == older.Id)));

	/// <summary>
	/// What the versions of the range changed together, which is what one version of them would have changed. The first of all
	/// versions has none before it, so then it is what changed after it. Null while that isn't known.
	/// </summary>
	public ImmutableArray<ChangedItem>? RangeChanges => Range is [var newest, .., var oldest] && DocumentOf(Before(oldest) ?? oldest) is { } before && DocumentOf(newest) is { } after
		? VersionChanges.Compare(_Work, before, after)
		: null;

	public Task MergeRangeAsync(HostConnection host)
	{
		if (Range is not [var newest, .., var oldest])
		{
			return Task.CompletedTask;
		}

		return ChangeAsync(host, null, async () =>
		{
			await ProfileVersions.MergeAsync(host, _Work.ProfileId, oldest.Id, newest.Id);
			return () =>
			{
				_RangeEnds = null;
				PaneSelection.Of(_Work).SelectVersion(newest.Id);
			};
		});
	}

	/// <summary>Brings back the versions that were merged into one.</summary>
	public Task UndoMergeAsync(HostConnection host, ListedVersion version) => ChangeAsync(host, null, async () =>
	{
		await ProfileVersions.RestoreAsync(host, _Work.ProfileId, version.Id);
		return static () => { };
	});

	/// <summary>Keeps the branch as it is now, and selects that version.</summary>
	public Task KeepAsync(HostConnection host, string name) => ChangeAsync(host, "The version can’t be kept.", async () =>
	{
		var version = await ProfileVersions.KeepAsync(host, _Work.ProfileId, _Work.Branch, name);
		return () => PaneSelection.Of(_Work).SelectVersion(version, leadsThere: false);
	});

	/// <param name="failure">What didn't work. Null if the app's answer says it.</param>
	/// <param name="change">Gives what is to be done once the list has the change.</param>
	private async Task ChangeAsync(HostConnection host, string? failure, Func<Task<Action>> change)
	{
		Error = null;
		try
		{
			var then = await change();
			_Changes++;

			// The app tells the other windows, but not the one that has asked.
			if (_Loaded is { } loaded)
			{
				await LoadAsync(host, loaded.IsRunning, loaded.Stamp);
				CountSoon(host);
			}

			then();
		}
		catch (HostException exception)
		{
			Error = (failure ?? exception.Message, exception.Message);
		}

		Changed?.Invoke();
	}
}

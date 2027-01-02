using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Says of profiles that they run, are paused or wait, as a test wants it. There are no processes and no programs.</summary>
internal sealed class MadeUpRuns : IProfilePrograms, IProfileStatus, IProfileControl
{
	private readonly Dictionary<string, ProfileRunStatus> _Statuses = new(ProfileIds.Comparer);
	private EditorHost? _Host;

	public event Action? Changed;

	/// <summary>What the page asked for: "run", "stop" or "automatic", and the profile.</summary>
	public List<string> Asked { get; } = [];

	/// <summary>An app with these profiles, of which nothing runs yet.</summary>
	public EditorHost Host(params ProfileDocument[] profiles)
	{
		_Host = new(profiles) { Control = this };
		_Host.Services = _Host.Services with { Status = this, Programs = this };
		return _Host;
	}

	/// <param name="hasProcess">Null: if it runs or is paused.</param>
	public void Set(string profileId, ProfileRunStatus status, bool? hasProcess = null)
	{
		_Statuses[profileId] = status;
		var others = _Host!.Open.Remove(profileId);
		_Host.Open = hasProcess ?? status.State is ProfileRunState.Running or ProfileRunState.Paused ? [..others, profileId] : others;
		Changed?.Invoke();
	}

	public bool FocusKnown => true;
	public bool IsAutomatic { get; set; } = true;
	public ImmutableArray<string> Asking => [];
	public ImmutableArray<ProfileOrder> Orders => [];
	public ProfileRunStatus StatusOf(string profileId) => _Statuses.GetValueOrDefault(profileId, ProfileRunStatus.Stopped);
	public ImmutableArray<ListedProgram> Programs() => [];
	public void SetOrder(string first, string second, bool remember) => throw new NotSupportedException();
	public void ForgetOrder(string one, string other) => throw new NotSupportedException();
	public string? WhenNoProgramFits { get; private set; }
	public void SetWhenNoProgramFits(string? profileId) => WhenNoProgramFits = profileId;

	public void Automatic() => Asked.Add("automatic");

	public void EditorFocus(object editor, string? profileId)
	{
	}

	public bool RestartIfRunning(string profileId) => _Host!.Open.Contains(profileId);
	public void Run(string profileId) => Asked.Add($"run {profileId}");
	public void Stop(string profileId) => Asked.Add($"stop {profileId}");
	public void Stop() => Asked.Add("stop");
}

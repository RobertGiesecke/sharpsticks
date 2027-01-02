namespace SharpSticks.Profiles;

// What is set for all profiles, whoever changes it: a page, or somebody in the file.
public sealed partial class EditorSessions
{
	private StoredDefaults? _KnownDefaults;
	private bool _KnowsDefaults;

	internal IEditorDefaults? Defaults { get; set; }

	/// <summary>
	/// This profile may have other values now, because what is set for all profiles has changed. One that runs should go on with the new ones.
	/// Raised on any thread, and must not take long.
	/// </summary>
	public event Action<string>? DefaultsChanged;

	/// <summary>Looks whether they are others than the last time, and tells everyone.</summary>
	internal void NoticeDefaults(IProfileStore store)
	{
		if (Defaults is not { } defaults)
		{
			return;
		}

		lock (Gate)
		{
			StoredDefaults? now = null;
			ProfileProblem? problem = null;
			try
			{
				now = defaults.Read();
			}
			catch (ProfileException exception)
			{
				// Half written, or broken by hand. What runs goes on as it is.
				problem = exception.Problems[0];
			}

			if (_KnowsDefaults && Equals(now, _KnownDefaults))
			{
				return;
			}

			var isFirst = !_KnowsDefaults;
			(_KnowsDefaults, _KnownDefaults) = (true, now);
			if (isFirst)
			{
				return;
			}

			EditorSession.TellDefaults(this, now, problem);
			if (now is not null)
			{
				foreach (var profile in store.List())
				{
					DefaultsChanged?.Invoke(profile.Id);
				}
			}
		}
	}
}

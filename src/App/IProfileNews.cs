using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Says when the files of the profiles are others than before.</summary>
internal interface IProfileNews
{
	/// <summary>As <see cref="EditorSessions.FileChanged"/>.</summary>
	event Action<string>? FileChanged;

	/// <summary>As <see cref="EditorSessions.ListChanged"/>.</summary>
	event Action? ListChanged;

	/// <summary>As <see cref="EditorSessions.DefaultsChanged"/>.</summary>
	event Action<string>? DefaultsChanged;

	/// <summary>Compares the files with those of the last time.</summary>
	void Look();
}

/// <summary>For the app without the editor: only other programs change a file there.</summary>
internal sealed class PlainProfileNews(IProfileStore store) : IProfileNews
{
	public event Action<string>? FileChanged;
	public event Action? ListChanged;
	public event Action<string>? DefaultsChanged;

	private readonly DefaultsStore _Store = new();
	private StoredDefaults? _Defaults;

	public void Look()
	{
		LookAtDefaults();
		var changes = store.Refresh();
		foreach (var profileId in changes.Changed)
		{
			FileChanged?.Invoke(profileId);
		}

		if (changes.IsListChanged || !changes.Removed.IsEmpty)
		{
			ListChanged?.Invoke();
		}
	}

	private void LookAtDefaults()
	{
		try
		{
			var now = _Store.Read();
			(var before, _Defaults) = (_Defaults, now);
			if (before is not null && !before.Equals(now))
			{
				foreach (var profile in store.List())
				{
					DefaultsChanged?.Invoke(profile.Id);
				}
			}
		}
		catch (ProfileException)
		{
			// Half written, or broken by hand. What runs goes on as it is.
		}
	}
}

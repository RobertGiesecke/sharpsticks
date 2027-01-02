namespace SharpSticks.App;

/// <summary>Says when the files of the profiles are others than before.</summary>
internal interface IProfileNews
{
	/// <summary>As <see cref="EditorSessions.FileChanged"/>.</summary>
	event Action<string>? FileChanged;

	/// <summary>As <see cref="EditorSessions.ListChanged"/>.</summary>
	event Action? ListChanged;

	/// <summary>Compares the files with those of the last time.</summary>
	void Look();
}

/// <summary>For the app without the editor: only other programs change a file there.</summary>
internal sealed class PlainProfileNews(IProfileStore store) : IProfileNews
{
	public event Action<string>? FileChanged;
	public event Action? ListChanged;

	public void Look()
	{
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
}

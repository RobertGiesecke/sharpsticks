namespace SharpSticks.App;

/// <summary>The editor as the icon and the menus know it. Behind an interface, so that the version without it has nothing of <see cref="EditorServer"/>.</summary>
internal interface IEditorPage : IDisposable
{
	/// <summary>As <see cref="EditorServer.SettingsPage"/>.</summary>
	const string Settings = "settings";

	/// <summary>False when the exe was published without the page.</summary>
	bool IsAvailable { get; }

	string Url { get; }

	/// <summary><see cref="Url"/> is another one now.</summary>
	event Action? UrlChanged;

	/// <summary>Starts listening if it doesn't yet.</summary>
	void Start();

	/// <summary>The same, but only if the editor was opened here before.</summary>
	void StartIfKnown();

	/// <param name="page">A page that belongs to no profile, such as <see cref="Settings"/>.</param>
	void Open(string? page = null);

	/// <summary>Ends the connections of the pages.</summary>
	Task EndAsync();
}

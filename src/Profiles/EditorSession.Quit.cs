namespace SharpSticks.Profiles;

public sealed partial class EditorSession
{
	/// <summary>The app ends now, because somebody wants it. So there is nothing to connect to again.</summary>
	public const string EndedMessage = """{"type":"app.ended"}""";

	private string? Quit(string type, long? id)
	{
		if (type != "app.quit")
		{
			return null;
		}

		if (Services.Quit is not { } quit)
		{
			return Error(id, "app.icon", "Quit SharpSticks with its icon in the tray.");
		}

		quit();
		return Reply(id, static _ => { });
	}
}

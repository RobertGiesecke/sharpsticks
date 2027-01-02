using System.Text.Json;

namespace SharpSticks.Profiles;

public sealed partial class EditorSession
{
	/// <summary>Says that there is more to read. Once, until the page has read it: something can be said many times a second.</summary>
	public const string LogChanged = "log.changed";

	private bool _WatchesLog;
	private int _HasToldLog;

	private string? Log(string type, long? id)
	{
		if (type != "log.get")
		{
			return null;
		}

		if (Services.Log is not { } log)
		{
			return Error(id, "log.unavailable", "There is no log here.");
		}

		if (!_WatchesLog && Push is not null)
		{
			_WatchesLog = true;
			log.Changed += TellLog;
			OnClose(() => log.Changed -= TellLog);
		}

		// Before it is read: what comes in between is told.
		Volatile.Write(ref _HasToldLog, 0);
		var entries = log.Read();
		return Reply(id, json =>
		{
			json.WriteNumber("dropped", log.Dropped);
			json.WriteStartArray("entries");
			foreach (var entry in entries)
			{
				json.WriteStartObject();
				json.WriteString("at", entry.At);
				if (entry.Source is { } source)
				{
					json.WriteString("source", source);
				}

				json.WriteString("text", entry.Text);
				if (entry.Times > 1)
				{
					json.WriteNumber("times", entry.Times);
				}

				json.WriteEndObject();
			}

			json.WriteEndArray();
		});
	}

	private void TellLog()
	{
		if (Interlocked.Exchange(ref _HasToldLog, 1) == 0)
		{
			Push!(Message(LogChanged, null, static _ => { }));
		}
	}
}
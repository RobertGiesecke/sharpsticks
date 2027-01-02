using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// What is set for all profiles of this PC. Like the connections it is in no profile: a change counts at once, and there is no undo.
/// </summary>
public sealed class PcDefaults(HostConnection host, Workspace work)
{
	public async Task LoadAsync()
	{
		try
		{
			Take(await host.AskAsync("defaults.get", static _ => { }));
		}
		catch (HostException exception)
		{
			// An app without this part has none. Why a file can't be read is said where its values would be.
			work.SetDefaults(StoredDefaults.Empty, exception.Code is "defaults.unavailable" or "request.unknown" or "connection.closed" ? NotHere : exception.Message);
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			// The page asks again when the app is back.
		}
	}

	private const string NotHere = "What counts for all profiles can’t be changed from here.";

	/// <param name="message">From the app, with all of them.</param>
	public void Take(JsonElement message)
	{
		try
		{
			work.SetDefaults(DefaultsFile.Parse(message.GetProperty("defaults").GetRawText()), message.TryGetProperty("problem", out var problem) ? problem.GetString() : null);
		}
		catch (JsonException exception)
		{
			work.SetDefaults(StoredDefaults.Empty, exception.Message);
		}
	}

	/// <param name="type">The type of the settings.</param>
	/// <param name="setting">Its name in the file.</param>
	/// <param name="value">Null for the usual value.</param>
	/// <returns>False if it couldn't be stored, which is said then.</returns>
	public async Task<bool> SetAsync(CustomSchema type, string setting, JsonNode? value)
	{
		try
		{
			await host.AskAsync("defaults.set", json =>
			{
				json.WriteString("of", type.Type);
				json.WriteString("package", type.Package);
				json.WriteString("setting", setting);
				json.WritePropertyName("value");
				if (value is null)
				{
					json.WriteNullValue();
				}
				else
				{
					value.WriteTo(json);
				}
			});
			return true;
		}
		catch (HostException exception)
		{
			work.Say(exception.Message, NoticeKind.Bad);
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			work.Say("SharpSticks can’t be reached, so nothing was changed.", NoticeKind.Bad);
		}

		return false;
	}

	private static bool IsClosed(Exception exception) => exception is WebSocketException or InvalidOperationException or OperationCanceledException or ObjectDisposedException;
}

using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>What the address of the editor has to contain, so that only somebody who was given the address can open it.</summary>
public interface IEditorKey
{
	/// <summary>The one that is valid now. It goes into the address and nowhere else.</summary>
	string Current { get; }

	/// <summary>There is a new one each time the app starts.</summary>
	bool IsNewAtStart { get; }

	/// <param name="isOn">Off keeps the one that is valid now.</param>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	void RenewAtStart(bool isOn);

	/// <returns>The new one. The old one opens nothing anymore.</returns>
	/// <exception cref="ProfileException">It can't be stored. The old one stays.</exception>
	string MakeNew();
}

public sealed partial class EditorSession
{
	/// <summary>What a page is told whose key isn't valid anymore, or never was.</summary>
	private const string LinkIsOld = "This link is out of date. Open the editor from the SharpSticks icon in the tray.";

	/// <summary>Raised when another page has made a new key: this connection has to be closed. What it asks until then is refused.</summary>
	public event Action? Expired;

	private void Expire()
	{
		IsRefused = true;
		Expired?.Invoke();
	}

	private string? Key(string type, JsonElement root, long? id)
	{
		if (!type.StartsWith("key.", StringComparison.Ordinal))
		{
			return null;
		}

		if (Services.Key is not { } key)
		{
			return Error(id, "key.unavailable", "The key can’t be changed from here.");
		}

		switch (type)
		{
			case "key.get":
				break;
			case "key.atStart":
				key.RenewAtStart(root.TryGetProperty("on", out var isOn) && isOn.ValueKind is JsonValueKind.True or JsonValueKind.False
					? isOn.GetBoolean()
					: throw Refused("request.invalid", "This request needs on, true or false."));
				break;
			case "key.new":
				lock (Sessions.Gate)
				{
					// Another page was faster.
					if (IsRefused)
					{
						return Error(id, "hello.token", LinkIsOld);
					}

					var made = key.MakeNew();
					foreach (var other in Sessions.Others(this).ToArray())
					{
						other.Expire();
					}

					// Only this page gets it, and goes on with it.
					return Reply(id, json =>
					{
						json.WriteBoolean("newAtStart", key.IsNewAtStart);
						json.WriteString("key", made);
					});
				}
			default:
				return null;
		}

		return Reply(id, json => json.WriteBoolean("newAtStart", key.IsNewAtStart));
	}
}
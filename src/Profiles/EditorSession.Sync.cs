using System.Text.Json;

namespace SharpSticks.Profiles;

// What one editor tells the others: the events profiles.changed, profile.changed, draft.changed and profile.editors.
public sealed partial class EditorSession
{
	/// <summary>The cause a page gives for a draft that goes back to a kept version.</summary>
	public const string VersionCause = "version";

	private int _Number;

	private EditorSessions Sessions => Services.Sessions;

	/// <summary>The branch that the page shows. Belongs to <see cref="EditorSessions"/>.</summary>
	internal (string ProfileId, string Branch)? Shown { get; set; }

	private void JoinSessions()
	{
		if (_Number == 0)
		{
			Sessions.Programs ??= Services.Programs;
			_Number = Sessions.Join(this);
			OnClose(() => Sessions.Leave(this));
		}
	}

	/// <summary>The page says which profile and branch it shows, null for none.</summary>
	private string OpenProfile(JsonElement root, long? id)
	{
		var others = Sessions.Show(this, Text(root, "profile") is { } profileId
			? (profileId, Text(root, "branch") ?? store.Branches(profileId).Open)
			: null);
		return Reply(id, json => json.WriteNumber("others", others));
	}

	internal void TellOthers((string ProfileId, string Branch) shown, int others) => Push?.Invoke(Message("profile.editors", null, json =>
	{
		json.WriteString("profile", shown.ProfileId);
		json.WriteString("branch", shown.Branch);
		json.WriteNumber("others", others);
	}));

	/// <summary>
	/// Whether the page doesn't know the current state of the branch. Storing something then would undo
	/// what another page has done just now. A request without a serial doesn't care.
	/// </summary>
	private bool IsBehind(JsonElement root, BranchState state) =>
		SerialOf(root) is { } serial && serial != Sessions.Serial(state.Key);

	private static long? SerialOf(JsonElement root) =>
		root.TryGetProperty("serial", out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var serial) ? serial : null;

	private static string Behind(long? id) =>
		Error(id, "draft.stale", "The profile was changed in another window just now. Look at it again, then apply.");

	internal static void TellList(EditorSessions sessions, IProfileStore store, EditorSession? by, ImmutableArray<string> removed)
	{
		var message = Message("profiles.changed", null, json =>
		{
			WriteBy(json, by);
			WriteProfiles(json, store, sessions.Programs);
			json.WriteStartArray("removed");
			foreach (var profileId in removed)
			{
				json.WriteStringValue(profileId);
			}

			json.WriteEndArray();
		});
		foreach (var session in sessions.Others(by))
		{
			session.Push?.Invoke(message);
		}
	}

	internal static void TellFileChanged(EditorSessions sessions, IProfileStore store, string profileId)
	{
		if (StateOf(store, profileId, null) is { } state)
		{
			TellState(sessions, store, state, "file", null);
		}
	}

	/// <summary>
	/// The running profile has taken what was applied. Its own event after <c>profile.changed</c>, which goes out before
	/// anybody knows how the profile takes it.
	/// </summary>
	/// <param name="outputsRecreated">The outputs were released and opened again, which a game sees.</param>
	private void TellApplied(BranchState state, bool outputsRecreated)
	{
		var message = Message("profile.applied", null, json =>
		{
			WriteBy(json, this);
			json.WriteString("profile", state.ProfileId);
			json.WriteString("branch", state.Branch);
			json.WriteNumber("revision", state.Revision);
			json.WriteBoolean("outputsRecreated", outputsRecreated);
		});
		lock (Sessions.Gate)
		{
			foreach (var session in Sessions.Others(this))
			{
				session.Push?.Invoke(message);
			}
		}
	}

	/// <summary>What is stored on the branch, or whether it runs, is not as it was.</summary>
	/// <param name="by">Doesn't get the event.</param>
	/// <returns>The new serial.</returns>
	private static long TellState(EditorSessions sessions, IProfileStore store, BranchState state, string cause, EditorSession? by)
	{
		var document = ProfileJson.Write(state.Read());
		var serial = sessions.Count(state.Key);
		var message = Message("profile.changed", null, json =>
		{
			WriteBy(json, by);
			json.WriteString("profile", state.ProfileId);
			json.WriteString("branch", state.Branch);
			json.WriteString("cause", cause);
			WriteJoining(json, sessions);
			json.WriteNumber("revision", state.Revision);
			json.WriteNumber("serial", serial);
			json.WritePropertyName("document");
			json.WriteRawValue(document);
			WriteDraft(json, store, state);
		});
		foreach (var session in sessions.Others(by))
		{
			// The page has the text with the event, and may base its next draft on it.
			session.RememberGiven(state);
			session.Push?.Invoke(message);
		}

		return serial;
	}

	/// <param name="document">Null if there is no draft anymore.</param>
	/// <param name="tellsAll">This page as well: it has asked for something else, and doesn't have the edits.</param>
	/// <returns>The new serial.</returns>
	private long TellDraft(BranchState state, string? document, DateTime savedAt, string? cause, bool tellsAll = false)
	{
		var serial = Sessions.Count(state.Key);
		var by = tellsAll ? null : this;
		var message = Message("draft.changed", null, json =>
		{
			WriteBy(json, by);
			json.WriteString("profile", state.ProfileId);
			json.WriteString("branch", state.Branch);
			json.WriteNumber("serial", serial);
			json.WriteNumber("baseRevision", state.Revision);
			WriteJoining(json, Sessions);
			if (cause is not null)
			{
				json.WriteString("cause", cause);
			}

			if (document is null)
			{
				json.WriteNull("savedAt");
				json.WriteNull("document");
			}
			else
			{
				json.WriteString("savedAt", savedAt);
				json.WritePropertyName("document");
				json.WriteRawValue(document);
			}
		});
		foreach (var session in Sessions.Others(by))
		{
			session.Push?.Invoke(message);
		}

		return serial;
	}

	private static void WriteJoining(Utf8JsonWriter json, EditorSessions sessions)
	{
		if (sessions.Joining is var (number, isUndone))
		{
			json.WriteNumber(isUndone ? "unjoin" : "join", number);
		}
	}

	private static void WriteBy(Utf8JsonWriter json, EditorSession? by)
	{
		if (by is null)
		{
			json.WriteNull("by");
		}
		else
		{
			json.WriteNumber("by", by._Number);
		}
	}
}

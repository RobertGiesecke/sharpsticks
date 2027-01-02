using System.Text.Json;

namespace SharpSticks.Profiles;

// Profiles that start with a program (library design, section 6c "Who decides"): what each one does right now, the
// programs to choose from, which of two goes first, and whether this editor is in front.
public sealed partial class EditorSession
{
	private string _AskedFor = string.Empty;
	private bool _TellsFocus;

	private static void WriteRunState(Utf8JsonWriter json, StoredProfile profile, IProfilePrograms? programs)
	{
		var status = programs?.StatusOf(profile.Id) ?? ProfileRunStatus.Stopped;
		// What really runs wins: the decision may be a moment behind.
		var state = status.State == ProfileRunState.Stopped && profile.IsRunning ? ProfileRunState.Running : status.State;
		json.WriteString("state", state switch
		{
			ProfileRunState.Waiting => "waiting",
			ProfileRunState.Running => "running",
			ProfileRunState.Paused => "paused",
			ProfileRunState.Queued => "queued",
			ProfileRunState.Blocked => "blocked",
			_ => "stopped",
		});
		// A paused profile runs too, as far as edits go: they wait for Apply.
		json.WriteBoolean("runs", profile.IsRunning);
		if (status.Program is { } program)
		{
			json.WriteString("program", ProgramNames.Shown(program, OperatingSystem.IsLinux()));
		}

		if (status.IsPausedByButton)
		{
			json.WriteBoolean("pausedByButton", true);
		}

		if (status.IsEditorOnly)
		{
			json.WriteBoolean("editorOnly", true);
		}

		if (status.Behind is { } behind)
		{
			json.WriteString("behind", behind);
			if (status.IsBehindManual)
			{
				json.WriteBoolean("behindByHand", true);
			}
		}

		if (status is { LentTo: { } lentTo, LentOutputs: { } lentOutputs })
		{
			json.WriteString("lentTo", lentTo);
			json.WriteString("lentOutputs", lentOutputs);
		}

		if (status.Mode is { } mode)
		{
			json.WriteString("mode", mode);
		}

		if (status.StartsOver)
		{
			json.WriteBoolean("startsOver", true);
		}

		if (status.Reason is { } reason)
		{
			json.WriteString("reason", reason);
		}

		if (status.Explanation is { } explanation)
		{
			json.WriteString("explanation", explanation);
		}

		if (status.Command is { } command)
		{
			json.WriteString("command", command);
		}

		if (status.ShortReason is { } shortReason)
		{
			json.WriteString("shortReason", shortReason);
		}

		if (status.WayOut is { } wayOut)
		{
			json.WriteString("wayOut", wayOut);
		}

		if (status.NeedsSetup)
		{
			json.WriteBoolean("needsSetup", true);
		}

		if (status.TakenOutputs is { } takenOutputs)
		{
			json.WriteString("takenOutputs", takenOutputs);
		}

		if (status.TriesAgain)
		{
			json.WriteBoolean("triesAgain", true);
		}

		if (!profile.Programs.IsDefaultOrEmpty)
		{
			json.WriteStartArray("programs");
			foreach (var name in profile.Programs)
			{
				json.WriteStringValue(name);
			}

			json.WriteEndArray();
		}
	}

	/// <summary>Next to the list of profiles. Left out where programs start nothing.</summary>
	private static void WriteAutomation(Utf8JsonWriter json, IProfilePrograms? programs)
	{
		if (programs is null)
		{
			return;
		}

		json.WriteStartObject("automation");
		json.WriteBoolean("automatic", programs.IsAutomatic);
		json.WriteBoolean("focusKnown", programs.FocusKnown);
		if (programs.WhenNoProgramFits is { } fallback)
		{
			json.WriteString("whenNoProgramFits", fallback);
		}

		json.WriteStartArray("asking");
		foreach (var profileId in programs.Asking)
		{
			json.WriteStringValue(profileId);
		}

		json.WriteEndArray();
		json.WriteStartArray("orders");
		foreach (var order in programs.Orders)
		{
			json.WriteStartObject();
			json.WriteString("first", order.First);
			json.WriteString("second", order.Second);
			json.WriteEndObject();
		}

		json.WriteEndArray();
		json.WriteEndObject();
	}

	/// <summary>The event profiles.needsPrecedence: once for each set of profiles that want to run and have no order.</summary>
	private void PushAsking()
	{
		var asking = Services.Programs?.Asking ?? [];
		var key = string.Join('\n', asking);
		if (key == _AskedFor)
		{
			return;
		}

		_AskedFor = key;
		if (!asking.IsEmpty)
		{
			Push!(Message("profiles.needsPrecedence", null, json =>
			{
				json.WriteStartArray("profiles");
				foreach (var profileId in asking)
				{
					json.WriteStringValue(profileId);
				}

				json.WriteEndArray();
			}));
		}
	}

	private string GetProcesses(long? id)
	{
		// Without the tray, nothing knows what runs. The programs that profiles name can still be chosen.
		var programs = Services.Programs?.Programs()
		               ??
		               [
			               ..store.List().SelectMany(static profile => profile.Programs)
				               .DistinctBy(ProgramNames.Key, StringComparer.OrdinalIgnoreCase).Select(static name => new ListedProgram(name, false)),
		               ];
		return Reply(id, json =>
		{
			json.WriteBoolean("known", Services.Programs is not null);
			json.WriteBoolean("focusKnown", Services.Programs?.FocusKnown ?? true);
			json.WriteStartArray("programs");
			foreach (var program in programs)
			{
				json.WriteStartObject();
				json.WriteString("name", program.Name);
				json.WriteBoolean("running", program.IsRunning);
				json.WriteEndObject();
			}

			json.WriteEndArray();
		});
	}

	private string SetPrecedence(JsonElement root, long? id)
	{
		if (Services.Programs is not { } programs)
		{
			return Error(id, "run.unavailable", "Programs start no profiles here.");
		}

		if (Text(root, "first") is not { } first || Text(root, "second") is not { } second)
		{
			return Error(id, "request.invalid", "profile.precedence needs the profile that goes first and the second one.");
		}

		if (root.TryGetProperty("forget", out var forget) && forget.ValueKind == JsonValueKind.True)
		{
			programs.ForgetOrder(first, second);
		}
		else
		{
			programs.SetOrder(first, second, !root.TryGetProperty("remember", out var remember) || remember.ValueKind != JsonValueKind.False);
		}

		return Reply(id, WriteProfiles);
	}

	/// <summary>Without a profile, none runs then.</summary>
	private string SetWhenNoProgramFits(JsonElement root, long? id)
	{
		if (Services.Programs is not { } programs)
		{
			return Error(id, "run.unavailable", "Programs start no profiles here.");
		}

		var profileId = Text(root, "profile");
		if (profileId is not null && !store.List().Any(profile => ProfileIds.Comparer.Equals(profile.Id, profileId)))
		{
			return Error(id, "profile.unknown", "This profile is gone.");
		}

		programs.SetWhenNoProgramFits(profileId);
		return Reply(id, WriteProfiles);
	}

	/// <summary>The page is in front and shows this profile, or it isn't anymore. A connection that ends is not in front.</summary>
	private string EditorFocus(JsonElement root, long? id)
	{
		if (Services.Programs is { } programs)
		{
			var isFocused = root.TryGetProperty("focused", out var focused) && focused.ValueKind == JsonValueKind.True;
			programs.EditorFocus(this, isFocused ? Text(root, "profile") : null);
			if (!_TellsFocus)
			{
				_TellsFocus = true;
				OnClose(() => programs.EditorFocus(this, null));
			}
		}

		return Reply(id, static _ => { });
	}

	/// <summary>
	/// How a profile starts belongs to the profile and to none of its branches, versions or drafts: whatever is
	/// written gets what the profile's file says. Only profile.activation changes that.
	/// </summary>
	private ProfileDocument WithOwnStart(ProfileDocument document)
	{
		try
		{
			return store.Read(document.Id) is { } text ? document with { Activation = ProfileJson.Parse(text).Activation } : document;
		}
		catch (ProfileException)
		{
			// The file is broken right now. What comes of the request is decided where it is read.
			return document;
		}
	}

	/// <summary>
	/// Changes how the profile starts, at once and whether it runs or not: it is no edit that waits for Apply, and no
	/// difference between versions.
	/// </summary>
	private string SetActivation(JsonElement root, long? id)
	{
		var profileId = ProfileId(root);
		var activation = root.TryGetProperty("activation", out var element) && element.ValueKind == JsonValueKind.Object
			? Tidy(ProfileJson.ParseActivation(element.GetRawText()))
			: null;
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			if (StateOf(store, profileId, null) is not { } state)
			{
				return Error(id, "profile.unknown", $"There is no profile '{profileId}'.");
			}

			var text = ProfileJson.Write(ProfileJson.Parse(state.Text) with { Activation = activation }) + "\n";
			var saved = state;
			if (text != state.Text)
			{
				var before = HashOf(state.Text);
				var draft = ReadDraft(store, state);
				saved = state with { Text = text, Revision = store.Save(profileId, text) };
				if (draft is { } edits && edits.Base == before)
				{
					// The edits that wait are still edits of what is stored.
					KeepDraft(saved, edits.Document with { Activation = activation }, edits.SavedAt, HashOf(text));
				}

				var message = Message("profile.activation", null, json =>
				{
					WriteBy(json, this);
					WriteActivation(json, saved, state.Revision, activation);
				});
				foreach (var session in Sessions.Others(null))
				{
					// Nothing else has changed, so whoever knew the old text knows the new one.
					if (session._Given.TryGetValue(state.Key, out var given) && given.Hash == before)
					{
						session.RememberGiven(saved);
					}

					if (session != this)
					{
						session.Push?.Invoke(message);
					}
				}

				Sessions.NoteFile(profileId);
				TellList(Sessions, store, this, []);
			}

			return Reply(id, json =>
			{
				WriteActivation(json, saved, state.Revision, activation);
				WriteProfiles(json);
			});
		}
	}

	private static void WriteActivation(Utf8JsonWriter json, BranchState saved, int previous, ActivationDto? activation)
	{
		json.WriteString("profile", saved.ProfileId);
		json.WriteString("branch", saved.Branch);
		json.WriteNumber("revision", saved.Revision);
		json.WriteNumber("previousRevision", previous);
		json.WritePropertyName("activation");
		if (activation is null)
		{
			json.WriteNullValue();
		}
		else
		{
			json.WriteRawValue(ProfileJson.Write(activation));
		}
	}

	/// <summary>
	/// No two spellings of the same thing: a program is named once. A profile that starts with a program and has none
	/// yet keeps saying so, with an empty object.
	/// </summary>
	private static ActivationDto? Tidy(ActivationDto? activation)
	{
		if (activation is null)
		{
			return null;
		}

		var programs = activation.Programs.OrEmpty().Select(static name => name.Trim()).Where(static name => name.Length > 0)
			.DistinctBy(ProgramNames.Key, StringComparer.OrdinalIgnoreCase).ToImmutableArray();
		return activation with { Programs = programs.IsEmpty ? null : programs };
	}
}

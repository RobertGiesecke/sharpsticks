using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// The connections of this PC that several inputs and outputs of an extension share. A change counts at once, for all profiles, so there is
// no draft, no undo and no version of it.
public sealed partial class EditorSession
{
	private const int MaxSecretLength = 10_000;

	private string? Connections(string type, JsonElement root, long? id)
	{
		if (!type.StartsWith("connections.", StringComparison.Ordinal))
		{
			return null;
		}

		if (Services.Connections is not { } connections)
		{
			return Error(id, "connections.unavailable", "Connections can’t be changed from here.");
		}

		return type switch
		{
			"connections.get" => GetConnections(connections, id),
			"connections.show" => ShowSecret(connections, root, id),
			"connections.set" => SetConnection(connections, root, id),
			"connections.add" => AddConnection(connections, root, id),
			"connections.own" => OwnConnection(connections, root, id),
			"connections.rename" => ChangeConnections(connections, id, all => Rename(all, root)),
			"connections.default" => ChangeConnections(connections, id, all => MakeDefault(all, root)),
			"connections.remove" => RemoveConnection(connections, root, id),
			_ => null,
		};
	}

	private static StoredConnection Named(StoredConnections all, JsonElement root) =>
		Text(root, "connection") is { } named && all.ById(named) is { } found ? found : throw Refused("connection.unknown", "This connection isn’t there anymore.");

	private static string? Trimmed(JsonElement root, string property) => Text(root, property)?.Trim() is { Length: > 0 } text ? text : null;

	private static string GetConnections(IEditorConnections connections, long? id)
	{
		var all = connections.Read();
		return Reply(id, json => WriteConnections(json, all));
	}

	/// <summary>Never with a secret, only which ones there are.</summary>
	private static void WriteConnections(Utf8JsonWriter json, StoredConnections all)
	{
		json.WriteStartArray("connections");
		foreach (var connection in all.Connections.OrEmpty())
		{
			json.WriteStartObject();
			json.WriteString("id", connection.Id);
			json.WriteString("type", connection.Type);
			json.WriteString("package", connection.Package);
			json.WriteString("name", connection.Name);
			json.WriteString("profile", connection.Profile);
			json.WriteStartArray("formerNames");
			foreach (var name in connection.FormerNames.OrEmpty())
			{
				json.WriteStringValue(name);
			}

			json.WriteEndArray();
			json.WritePropertyName("settings");
			(connection.Settings ?? []).WriteTo(json);
			json.WriteStartObject("secrets");
			foreach (var (name, secret) in connection.Secrets ?? ImmutableSortedDictionary<string, string>.Empty)
			{
				// False if it was protected for another account, as after the file was copied.
				json.WriteBoolean(name, SecretProtection.TryOpen(secret) is not null);
			}

			json.WriteEndObject();
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	/// <summary>The only way in which a secret gets to a page. The app only listens on this PC, so no other device can ask.</summary>
	private static string ShowSecret(IEditorConnections connections, JsonElement root, long? id)
	{
		var named = Named(connections.Read(), root);
		return named.Secrets?.GetValueOrDefault(PathOf(root, "setting")) is { } secret && SecretProtection.TryOpen(secret) is { } text
			? Reply(id, json => json.WriteString("text", text))
			: throw Refused("connection.secret", "It can’t be read on this PC anymore. Type it in again.");
	}

	private string SetConnection(IEditorConnections connections, JsonElement root, long? id)
	{
		var setting = PathOf(root, "setting");
		var isSecret = root.TryGetProperty("secret", out var secret);
		string? text = null;
		JsonNode? value = null;
		if (isSecret)
		{
			text = secret.ValueKind switch
			{
				JsonValueKind.Null => null,
				JsonValueKind.String when secret.GetString()!.Length <= MaxSecretLength => secret.GetString() is { Length: > 0 } typed ? typed : null,
				_ => throw Refused("request.invalid", $"A secret is a text of up to {MaxSecretLength} characters."),
			};
		}
		else if (root.TryGetProperty("value", out var json) && json.ValueKind != JsonValueKind.Null)
		{
			value = JsonNode.Parse(json.GetRawText());
		}

		return ChangeConnections(connections, id, all =>
		{
			StoredConnection named;
			if (Text(root, "connection") is null)
			{
				(all, named) = all.WithDefault(PathOf(root, "of"), Text(root, "package"));
			}
			else
			{
				named = Named(all, root);
			}

			if (!isSecret && ShownKinds().Find(named.Type, named.Package)?.Schema.Find(setting)?.Secret == true)
			{
				throw Refused("request.invalid", "This setting is secret.");
			}

			return all.With(isSecret ? named.WithSecret(setting, text) : named.WithSetting(setting, value));
		});
	}

	private string AddConnection(IEditorConnections connections, JsonElement root, long? id)
	{
		var name = Trimmed(root, "name") ?? throw Refused("request.invalid", "Another connection needs a name.");
		var made = new StoredConnection { Id = ConnectionEdits.NewId(), Type = PathOf(root, "of"), Package = Text(root, "package"), Name = name };
		return ChangeConnections(connections, id, all =>
		{
			(all, _) = all.WithDefault(made.Type, made.Package);
			return all.NameProblem(made, name) is { } problem
				? throw Refused("connection.name", problem)
				: all with { Connections = all.Connections.Add(made) };
		}, made.Id);
	}

	/// <summary>The profile gets one for itself, which starts with what it uses now.</summary>
	private string OwnConnection(IEditorConnections connections, JsonElement root, long? id)
	{
		var profileId = KnownProfile(root);
		var (type, package) = (PathOf(root, "of"), Text(root, "package"));
		var made = ConnectionEdits.NewId();
		return ChangeConnections(connections, id, all =>
		{
			var now = all.Find(type, package, Text(root, "name"), profileId);
			if (now?.Profile is not null)
			{
				throw Refused("request.invalid", "This profile has one already.");
			}

			now ??= new() { Id = made, Type = type, Package = package };
			return all with { Connections = all.Connections.OrEmpty().Add(now with { Id = made, Name = null, FormerNames = [], Profile = profileId }) };
		}, made);
	}

	private static StoredConnections Rename(StoredConnections all, JsonElement root)
	{
		var named = Named(all, root);
		var name = Trimmed(root, "name");
		if (name is null && all.Find(named.Type, named.Package, null, null)?.Id != named.Id)
		{
			throw Refused("connection.name", "It needs a name, because profiles find it by that.");
		}

		return name is not null && all.NameProblem(named, name) is { } problem
			? throw Refused("connection.name", problem)
			: all.With(named.Renamed(name));
	}

	private static StoredConnections MakeDefault(StoredConnections all, JsonElement root)
	{
		var named = Named(all, root);
		if (named.Profile is not null)
		{
			throw Refused("request.invalid", "This one is only for one profile.");
		}

		// Without a name, nothing could lead to the one before anymore.
		if (all.Find(named.Type, named.Package, null, null) is { Name: null } before && before.Id != named.Id)
		{
			var name = Trimmed(root, "before") ?? throw Refused("request.invalid", "The one before needs a name.");
			all = all.NameProblem(before, name) is { } problem ? throw Refused("connection.name", problem) : all.With(before with { Name = name });
		}

		return all.WithFirst(named);
	}

	private string RemoveConnection(IEditorConnections connections, JsonElement root, long? id)
	{
		var all = connections.Read();
		var named = Named(all, root);
		var isSure = root.TryGetProperty("force", out var force) && force.ValueKind == JsonValueKind.True;
		if (!isSure)
		{
			if (UsersOf(use => use(all)?.Id == named.Id) is { Length: > 0 } users)
			{
				var more = users.Length switch { 1 => null, 2 => $" and {users[1].Name}", var count => $" and {count - 1} more" };
				return Error(id, "connection.used", $"Used by {users[0].Name}{more}.");
			}

			// There is no undo, and nobody else knows it.
			if (named.Secrets is { Count: > 0 })
			{
				return Error(id, "connection.used", string.Empty);
			}
		}

		return ChangeConnections(connections, id, now => now.Without(named.Id));
	}

	/// <summary>What a profile has for itself, its copy has too.</summary>
	private void CopyConnections(string from, string to)
	{
		if (Services.Connections is not { } connections)
		{
			return;
		}

		try
		{
			if (connections.Read().Connections.OrEmpty().Any(connection => ProfileIds.Comparer.Equals(connection.Profile, from)))
			{
				connections.Change(all => all.WithCopiesFor(from, to));
				TellConnections(connections.Read());
			}
		}
		catch (ProfileException)
		{
			// The copy is there, and uses those for all profiles.
		}
	}

	private string ChangeConnections(IEditorConnections connections, long? id, Func<StoredConnections, StoredConnections> change, string? made = null)
	{
		var (before, after) = (StoredConnections.Empty, StoredConnections.Empty);
		connections.Change(all =>
		{
			before = all;
			return after = change(all);
		});
		TellConnections(after);

		// Whatever runs or is watched goes on with the new settings. It doesn't let go of anything for that.
		foreach (var profile in UsersOf(use => !ConnectionEdits.WorksLike(use(before), use(after))))
		{
			control?.RestartIfRunning(profile.Id);
		}

		return Reply(id, json =>
		{
			if (made is not null)
			{
				json.WriteString("connection", made);
			}
		});
	}

	private void TellConnections(StoredConnections all)
	{
		var message = Message("connections.changed", null, json => WriteConnections(json, all));
		EditorSession[] sessions;
		lock (Sessions.Gate)
		{
			sessions = [..Sessions.Others(null)];
		}

		foreach (var session in sessions)
		{
			session.Push?.Invoke(message);
		}
	}

	/// <summary>The profiles that use a connection, on any of their branches.</summary>
	/// <param name="isMeant">Gets what says which one of some connections a place in the profile uses.</param>
	private StoredProfile[] UsersOf(Func<Func<StoredConnections, StoredConnection?>, bool> isMeant)
	{
		if (Services.Builds is not { } builds)
		{
			return [];
		}

		// The code that the page shows knows the type, also if the code of another profile was never built here.
		var shown = ShownKinds();
		return [..store.List().Where(IsUser)];

		bool IsUser(StoredProfile profile)
		{
			foreach (var branch in store.Branches(profile.Id).Branches)
			{
				try
				{
					var (state, document, draftOf) = Current(profile.Id, branch.Id);
					// What is applied can run, whatever the edits say.
					ProfileDocument[] documents = draftOf is null ? [document] : [document, state.Read()];
					foreach (var loaded in documents.Select(one => LoadedProfile.FromDocument(one, store.ReadDeviceFile)))
					{
						if (ProfileValidator.ConnectionsOf(loaded, builds.Get(loaded).Kinds).Concat(ProfileValidator.ConnectionsOf(loaded, shown)).Distinct()
						    .Any(use => isMeant(among => among.Find(use.Type, use.Package, use.Name, profile.Id))))
						{
							return true;
						}
					}
				}
				catch (ProfileException)
				{
					// One that can't be read uses nothing as long as that is so.
				}
			}

			return false;
		}
	}

	/// <summary>The types that the page knows.</summary>
	private CustomKinds ShownKinds()
	{
		try
		{
			return Services.Builds is { } builds && _Follows is { } follows
				? builds.Get(LoadedProfile.FromDocument(Current(follows.ProfileId, follows.Branch).Document, store.ReadDeviceFile)).Kinds
				: CustomKinds.Empty;
		}
		catch (ProfileException)
		{
			return CustomKinds.Empty;
		}
	}
}

using System.Collections.Immutable;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The connections of this PC, which inputs and outputs of an extension share. They are in no profile: a change counts at once for all of
/// them, and there is no undo. Of a secret, the page only knows that there is one.
/// </summary>
public sealed class PcConnections(HostConnection host, Workspace work)
{
	private ImmutableHashSet<(string Id, string Setting)> _Unreadable = [];

	/// <summary>Null until the app has answered, and where it has none.</summary>
	public StoredConnections? All => work.Connections;

	public async Task LoadAsync()
	{
		try
		{
			Take(await host.AskAsync("connections.get", static _ => { }));
		}
		catch (HostException exception)
		{
			if (exception.Code is not ("connections.unavailable" or "request.unknown" or "connection.closed"))
			{
				work.Say(exception.Message, NoticeKind.Bad);
			}
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			// The page asks again when the app is back.
		}
	}

	/// <param name="message">From the app, with all of them.</param>
	public void Take(JsonElement message)
	{
		var unreadable = ImmutableHashSet.CreateBuilder<(string, string)>();
		var all = ImmutableArray.CreateBuilder<StoredConnection>();
		foreach (var json in message.GetProperty("connections").EnumerateArray())
		{
			var id = json.GetProperty("id").GetString()!;
			var secrets = ImmutableSortedDictionary.CreateBuilder<string, string>();
			foreach (var secret in json.GetProperty("secrets").EnumerateObject())
			{
				secrets.Add(secret.Name, string.Empty);
				if (!secret.Value.GetBoolean())
				{
					unreadable.Add((id, secret.Name));
				}
			}

			all.Add(new()
			{
				Id = id, Type = json.GetProperty("type").GetString()!, Package = CustomCode.Text(json, "package"), Name = CustomCode.Text(json, "name"), Profile = CustomCode.Text(json, "profile"),
				FormerNames = [..json.GetProperty("formerNames").EnumerateArray().Select(static name => name.GetString()!)],
				Settings = JsonNode.Parse(json.GetProperty("settings").GetRawText())!.AsObject(), Secrets = secrets.ToImmutable(),
			});
		}

		_Unreadable = unreadable.ToImmutable();
		work.SetConnections(new() { Connections = all.ToImmutable() });
	}

	/// <summary>There is a secret, but Windows gives it only to another account or PC.</summary>
	public bool IsUnreadable(StoredConnection? connection, string setting) => connection is not null && _Unreadable.Contains((connection.Id, setting));

	// ---- What there is of a type ------------------------------------------------------------------

	/// <summary>Those of an extension.</summary>
	public static IEnumerable<CustomSchema> TypesOf(Extension row) => row.Offers.Where(static schema => schema.Category == CustomCategories.Connection);

	private static bool Is(StoredConnection connection, string type, string? package) => connection.Type == type && ProfileIds.Comparer.Equals(connection.Package ?? string.Empty, package ?? string.Empty);

	/// <summary>Those for all profiles. The first one is the default.</summary>
	public static ImmutableArray<StoredConnection> Shared(Workspace work, CustomSchema type) =>
		[..(work.Connections?.Connections).OrEmpty().Where(connection => connection.Profile is null && Is(connection, type.Type, type.Package))];

	/// <summary>The one that only this profile has.</summary>
	public static StoredConnection? Own(Workspace work, CustomSchema type) =>
		(work.Connections?.Connections).OrEmpty().FirstOrDefault(connection => ProfileIds.Comparer.Equals(connection.Profile, work.ProfileId) && Is(connection, type.Type, type.Package));

	/// <summary>All that the profile could use: its own one first, and then those for all profiles.</summary>
	public static ImmutableArray<StoredConnection> Of(Workspace work, CustomSchema type) => Own(work, type) is { } own ? [own, ..Shared(work, type)] : Shared(work, type);

	/// <summary>The one whose settings are shown instead of the details of its extension. Null if none is selected, or if it is the only one of its type.</summary>
	public static (CustomSchema Type, StoredConnection Connection)? Selected(Workspace work, Extension row)
	{
		if (row.IsOther || row.NeedsPermission || PaneSelection.Of(work).Connection is not { } id)
		{
			return null;
		}

		foreach (var type in TypesOf(row))
		{
			if (Of(work, type) is { Length: > 1 } all && all.FirstOrDefault(connection => connection.Id == id) is { } found)
			{
				return (type, found);
			}
		}

		return null;
	}

	/// <summary>What it is called: the first one of a type has no name until somebody gives it one.</summary>
	public static string NameOf(CustomSchema type, StoredConnection? connection) => connection?.Name ?? CustomText.Name(type);

	/// <summary>What the name doesn't say, if there are several. Null for nothing.</summary>
	public static string? RoleOf(Workspace work, CustomSchema type, StoredConnection? connection) => connection is null ? null
		: connection.Profile is not null ? "Only this profile"
		: Of(work, type) is { Length: > 1 } && Shared(work, type)[0].Id == connection.Id ? "Default"
		: null;

	/// <summary>It has to be set, and isn't, or can't be read here.</summary>
	public bool IsLacking(StoredConnection? connection, CustomSettingSchema setting) => setting is { Required: true, DefaultJson: null }
		&& (setting.Secret ? connection?.Secrets?.ContainsKey(setting.Name) != true || IsUnreadable(connection, setting.Name) : connection?.Settings?[setting.Name] is null);

	public bool IsLacking(CustomSchema type, StoredConnection? connection) => type.Properties.OrEmpty().Any(setting => IsLacking(connection, setting));

	/// <summary>The type of the connection that a setting takes.</summary>
	public static CustomSchema? TypeOf(Workspace work, CustomSettingSchema setting) =>
		work.Kinds.Select(static kind => kind.Schema).FirstOrDefault(schema => schema.Category == CustomCategories.Connection && schema.Type == setting.Connection);

	/// <summary>There is nothing to choose, so nobody has to know that there could be.</summary>
	/// <param name="value">What the profile says.</param>
	public static bool IsOnlyOne(Workspace work, CustomSettingSchema setting, JsonElement? value) => TypeOf(work, setting) is not { } type
		|| Own(work, type) is not null
		|| value is null or { ValueKind: JsonValueKind.Null } && Shared(work, type).Length < 2;

	/// <summary>What live values call it.</summary>
	public static string KeyOf(CustomSchema type, StoredConnection? connection) => connection is null ? ConnectionKeys.OfDefault(type.Type, type.Package) : ConnectionKeys.Of(connection);

	/// <summary>A free name, such as "Star Citizen 2".</summary>
	public static string FreeName(Workspace work, CustomSchema type, int from = 2)
	{
		var taken = Shared(work, type).SelectMany(static connection => connection.FormerNames.OrEmpty().Append(connection.Name ?? string.Empty)).ToHashSet(ProfileIds.Comparer);
		var name = CustomText.Name(type);
		return Enumerable.Range(from, taken.Count + 1).Select(number => $"{name} {number}").First(free => !taken.Contains(free));
	}

	// ---- What the user does -----------------------------------------------------------------------

	/// <param name="type">The type.</param>
	/// <param name="connection">Null for the default that nobody has changed yet.</param>
	/// <param name="setting">Which setting.</param>
	/// <param name="value">Null for the usual value.</param>
	public Task SetAsync(CustomSchema type, StoredConnection? connection, string setting, JsonNode? value) => DoAsync("connections.set", json =>
	{
		Write(json, type, connection);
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

	/// <param name="secret">Empty for none.</param>
	public Task SetSecretAsync(CustomSchema type, StoredConnection? connection, string setting, string secret) => DoAsync("connections.set", json =>
	{
		Write(json, type, connection);
		json.WriteString("setting", setting);
		json.WriteString("secret", secret);
	});

	/// <returns>Null if it can't be shown, which is said then.</returns>
	public async Task<string?> ShowSecretAsync(StoredConnection connection, string setting) => await DoAsync("connections.show", json =>
	{
		json.WriteString("connection", connection.Id);
		json.WriteString("setting", setting);
	}) is { } reply ? reply.GetProperty("text").GetString() : null;

	/// <returns>Its id. Null if it wasn't made.</returns>
	public async Task<string?> AddAsync(CustomSchema type) => await DoAsync("connections.add", json =>
	{
		Write(json, type, null);
		json.WriteString("name", FreeName(work, type));
	}) is { } reply ? CustomCode.Text(reply, "connection") : null;

	/// <summary>This profile gets one for itself, with what it uses now.</summary>
	public Task MakeOwnAsync(CustomSchema type) => DoAsync("connections.own", json =>
	{
		Write(json, type, null);
		json.WriteString("profile", work.ProfileId);
	});

	public Task RenameAsync(StoredConnection connection, string? name) => DoAsync("connections.rename", json =>
	{
		json.WriteString("connection", connection.Id);
		json.WriteString("name", name);
	});

	public Task MakeDefaultAsync(CustomSchema type, StoredConnection connection) => DoAsync("connections.default", json =>
	{
		json.WriteString("connection", connection.Id);
		json.WriteString("before", FreeName(work, type, from: 1));
	});

	/// <param name="isSure">Also if a profile uses it.</param>
	/// <returns>Who uses it, such as "Used by Hunternet.", or an empty text if nobody does and a secret would be lost. Null if it is gone, or couldn't be removed.</returns>
	public async Task<string?> RemoveAsync(StoredConnection connection, bool isSure)
	{
		string? users = null;
		await DoAsync("connections.remove", json =>
		{
			json.WriteString("connection", connection.Id);
			json.WriteBoolean("force", isSure);
		}, exception => users = exception.Code == "connection.used" ? exception.Message : null);
		return users;
	}

	private static void Write(Utf8JsonWriter json, CustomSchema type, StoredConnection? connection)
	{
		json.WriteString("of", type.Type);
		json.WriteString("package", type.Package);
		if (connection is not null)
		{
			json.WriteString("connection", connection.Id);
		}
	}

	/// <param name="request">Its type.</param>
	/// <param name="write">The rest of it.</param>
	/// <param name="refused">Gets why it isn't done. What it gives back is known and not said.</param>
	/// <returns>Null if it isn't done.</returns>
	private async Task<JsonElement?> DoAsync(string request, Action<Utf8JsonWriter> write, Func<HostException, string?>? refused = null)
	{
		try
		{
			return await host.AskAsync(request, write);
		}
		catch (HostException exception)
		{
			if (refused?.Invoke(exception) is null)
			{
				work.Say(exception.Message, NoticeKind.Bad);
			}
		}
		catch (Exception exception) when (IsClosed(exception))
		{
			work.Say("SharpSticks can’t be reached, so nothing was changed.", NoticeKind.Bad);
		}

		return null;
	}

	private static bool IsClosed(Exception exception) => exception is WebSocketException or InvalidOperationException or OperationCanceledException or ObjectDisposedException;
}

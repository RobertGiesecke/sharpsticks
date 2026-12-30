using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Keeps the connections of this PC.</summary>
public interface IEditorConnections
{
	/// <exception cref="ProfileException">They can't be read.</exception>
	StoredConnections Read();

	/// <summary>Nobody else changes them in between.</summary>
	/// <exception cref="ProfileException">They can't be read or stored, or <paramref name="change"/> refuses it.</exception>
	void Change(Func<StoredConnections, StoredConnections> change);
}

/// <summary>What the editor does with the connections of this PC.</summary>
internal static class ConnectionEdits
{
	public const int MaxNameLength = 100;

	public static string NewId() => "c-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));

	/// <summary>
	/// The one that counts as long as nobody has chosen another gets an entry. Otherwise, the next one that is added would take its
	/// place in all profiles.
	/// </summary>
	public static (StoredConnections All, StoredConnection Default) WithDefault(this StoredConnections all, string type, string? package)
	{
		if (all.Find(type, package, null, null) is { } known)
		{
			return (all, known);
		}

		var made = new StoredConnection { Id = NewId(), Type = type, Package = package };
		return (all with { Connections = all.Connections.OrEmpty().Add(made) }, made);
	}

	public static StoredConnection? ById(this StoredConnections all, string id) => all.Connections.OrEmpty().FirstOrDefault(connection => connection.Id == id);

	public static StoredConnections With(this StoredConnections all, StoredConnection changed) =>
		all with { Connections = [..all.Connections.OrEmpty().Select(connection => connection.Id == changed.Id ? changed : connection)] };

	/// <param name="connection">The one to change.</param>
	/// <param name="setting">Which setting.</param>
	/// <param name="value">Null for the usual value.</param>
	public static StoredConnection WithSetting(this StoredConnection connection, string setting, JsonNode? value)
	{
		var settings = connection.Settings?.DeepClone().AsObject() ?? [];
		settings.Remove(setting);
		if (value is not null)
		{
			settings[setting] = value.DeepClone();
		}

		// It could have been a secret in another version of the extension.
		return connection with { Settings = settings.Count == 0 ? null : settings, Secrets = connection.WithoutSecret(setting) };
	}

	/// <param name="connection">The one to change.</param>
	/// <param name="setting">Which setting.</param>
	/// <param name="secret">As the user has typed it. Null for none.</param>
	public static StoredConnection WithSecret(this StoredConnection connection, string setting, string? secret)
	{
		var plain = connection.WithSetting(setting, null);
		return secret is null ? plain
			: plain with { Secrets = (plain.Secrets ?? ImmutableSortedDictionary<string, string>.Empty).SetItem(setting, SecretProtection.Protect(secret)) };
	}

	private static ImmutableSortedDictionary<string, string>? WithoutSecret(this StoredConnection connection, string setting) =>
		connection.Secrets?.Remove(setting) is { IsEmpty: false } left ? left : null;

	/// <summary>Why it can't have this name. Null if it can.</summary>
	public static string? NameProblem(this StoredConnections all, StoredConnection connection, string name)
	{
		if (name.Length > MaxNameLength)
		{
			return $"A name has up to {MaxNameLength} characters.";
		}

		foreach (var other in all.Connections.OrEmpty().Where(other => other.Profile is null && other.Id != connection.Id && other.Is(connection.Type, connection.Package)))
		{
			if (ProfileIds.Comparer.Equals(other.Name, name))
			{
				return $"There is another one called “{name}”.";
			}

			// Profiles that still have that name would lead to this one from now on.
			if (other.FormerNames.OrEmpty().Contains(name, ProfileIds.Comparer))
			{
				return $"{(other.Name is { } now ? $"“{now}”" : "The default")} was called “{name}” before, and profiles may still ask for it by that name.";
			}
		}

		return null;
	}

	/// <summary>Whoever asks for it by the name it had still finds it.</summary>
	public static StoredConnection Renamed(this StoredConnection connection, string? name)
	{
		var former = connection.FormerNames.OrEmpty();
		if (connection.Name is { } before && !ProfileIds.Comparer.Equals(before, name) && !former.Contains(before, ProfileIds.Comparer))
		{
			former = former.Add(before);
		}

		return connection with { Name = name, FormerNames = name is null ? former : former.RemoveAll(old => ProfileIds.Comparer.Equals(old, name)) };
	}

	/// <summary>Profiles that name none use it from now on.</summary>
	public static StoredConnections WithFirst(this StoredConnections all, StoredConnection connection) =>
		all with { Connections = all.Connections.OrEmpty().RemoveAll(other => other.Id == connection.Id).Insert(0, connection) };

	public static StoredConnections Without(this StoredConnections all, string id) =>
		all with { Connections = all.Connections.OrEmpty().RemoveAll(connection => connection.Id == id) };

	/// <summary>What a profile has for itself, for a copy of it.</summary>
	public static StoredConnections WithCopiesFor(this StoredConnections all, string from, string to) => all with
	{
		Connections = all.Connections.OrEmpty().AddRange(all.Connections.OrEmpty().Where(connection => ProfileIds.Comparer.Equals(connection.Profile, from))
			.Select(connection => connection with { Id = NewId(), Profile = to })),
	};

	/// <summary>False if a profile that has used the one has to be built again for the other.</summary>
	public static bool WorksLike(StoredConnection? one, StoredConnection? other) => ReferenceEquals(one, other)
		|| one is not null && other is not null && one.Id == other.Id
		&& JsonNode.DeepEquals(ConnectionFile.WholeSettings(one), ConnectionFile.WholeSettings(other));
}

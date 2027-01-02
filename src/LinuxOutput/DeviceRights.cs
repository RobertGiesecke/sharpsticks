using System.Buffers.Binary;

namespace SharpSticks.LinuxOutput;

/// <summary>Who may write to a file, as the kernel decides it. For a user other than the one who asks, which the kernel tells nobody.</summary>
internal sealed record DeviceRights
{
	public required uint Owner { get; init; }
	public required uint Group { get; init; }

	/// <summary>Such as 0660, in octal digits.</summary>
	public required uint Mode { get; init; }

	/// <summary>The list for single users and groups, as the kernel keeps it. Empty if the file has none. "uaccess" adds the user there.</summary>
	public byte[] Acl { get; init; } = [];

	private const uint Write = 2;

	// A version comes first. Then each entry has a kind, its rights and an id, 2 + 2 + 4 bytes.
	private const uint AclVersion = 2;
	private const int HeaderSize = 4;
	private const int EntrySize = 8;

	private enum Kind : ushort
	{
		User = 0x02,
		OwningGroup = 0x04,
		Group = 0x08,
		Mask = 0x10,
	}

	/// <param name="user">Not root, who always may.</param>
	/// <param name="groups">All groups of the user.</param>
	/// <returns>Null if the list can't be read.</returns>
	public bool? MayWrite(uint user, ReadOnlySpan<uint> groups)
	{
		if (Acl.Length > 0 && (Acl.Length < HeaderSize || (Acl.Length - HeaderSize) % EntrySize != 0 || BinaryPrimitives.ReadUInt32LittleEndian(Acl) != AclVersion))
		{
			return null;
		}

		if (user == Owner)
		{
			return Allows(Mode >> 6);
		}

		// With a list, the digit of the group is its mask: the most that the list can give.
		var ofGroup = Mode >> 3;
		var mask = Acl.Length > 0 ? ofGroup : uint.MaxValue;
		var (isInGroup, groupMay) = (false, false);
		var hasOwningGroup = false;
		for (var at = HeaderSize; at < Acl.Length; at += EntrySize)
		{
			var entry = Acl.AsSpan(at, EntrySize);
			var (kind, rights, id) = ((Kind)BinaryPrimitives.ReadUInt16LittleEndian(entry), BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]));
			switch (kind)
			{
				// This one decides, also against a group.
				case Kind.User when id == user:
					return Allows(rights & mask);
				case Kind.OwningGroup:
					hasOwningGroup = true;
					AddGroup(Group, rights, groups);
					break;
				case Kind.Group:
					AddGroup(id, rights, groups);
					break;
			}
		}

		if (!hasOwningGroup)
		{
			AddGroup(Group, ofGroup, groups);
		}

		// Whoever is in one of the groups doesn't get what all others have.
		return isInGroup ? groupMay : Allows(Mode);

		void AddGroup(uint id, uint rights, ReadOnlySpan<uint> all)
		{
			if (all.Contains(id))
			{
				isInGroup = true;
				groupMay |= Allows(rights & mask);
			}
		}

		static bool Allows(uint rights) => (rights & Write) != 0;
	}
}

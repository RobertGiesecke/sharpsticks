using System.Collections.Immutable;

namespace SharpSticks.ProfileEditor;

/// <summary>The zone of a picture that the pointer is on, or on whose line in the label of a group. Only the zone and the line are drawn again.</summary>
public sealed class PointedZone
{
	/// <summary>See <see cref="PictureZoneView.Id"/>. Null for none.</summary>
	public string? Id { get; private set; }

	/// <summary>The part of the group that is meant, for a zone that stands for all of it. A zone of one part needn't say it.</summary>
	public string? Part { get; private set; }

	/// <summary>Other zones for the same line, if the label is for several sides of the device.</summary>
	private ImmutableArray<string> _Others = [];

	public event Action? Changed;

	public void Set(string? id, string? part = null, params ImmutableArray<string> others)
	{
		if ((id, part) != (Id, Part))
		{
			(Id, Part, _Others) = (id, part, others);
			Changed?.Invoke();
		}
	}

	/// <summary>Whether that zone is meant.</summary>
	public bool IsOn(string id) => Id == id || Id is not null && _Others.Contains(id);

	/// <summary>Whether that is the line of a part.</summary>
	public bool IsOn(string id, string part) => IsOn(id) && (Part is null || Part == part);
}

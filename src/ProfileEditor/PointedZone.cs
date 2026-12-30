namespace SharpSticks.ProfileEditor;

/// <summary>The zone of a picture that the pointer is on, or on whose line in the label of a group. Only the zone and the line are drawn again.</summary>
public sealed class PointedZone
{
	/// <summary>See <see cref="PictureZoneView.Id"/>. Null for none.</summary>
	public string? Id { get; private set; }

	/// <summary>The part of the group that is meant, for a zone that stands for all of it. A zone of one part needn't say it.</summary>
	public string? Part { get; private set; }

	public event Action? Changed;

	public void Set(string? id, string? part = null)
	{
		if ((id, part) != (Id, Part))
		{
			(Id, Part) = (id, part);
			Changed?.Invoke();
		}
	}

	/// <summary>Whether that is the line of a part.</summary>
	public bool IsOn(string id, string part) => Id == id && (Part is null || Part == part);
}

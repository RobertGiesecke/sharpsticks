namespace SharpSticks.ProfileEditor;

/// <summary>The zone of a picture that the pointer is on, for the label that it shares with others. Only that is drawn again.</summary>
public sealed class PointedZone
{
	/// <summary>See <see cref="PictureZoneView.Id"/>. Null for none.</summary>
	public string? Id { get; private set; }

	public event Action? Changed;

	public void Set(string? id)
	{
		if (id != Id)
		{
			Id = id;
			Changed?.Invoke();
		}
	}
}

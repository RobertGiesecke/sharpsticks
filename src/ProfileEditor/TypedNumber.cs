using System.Diagnostics;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The number field that somebody types in now, for the whole page. The page follows every key, but the file, the
/// game and other windows only get the finished number: "0" on the way to "0.25" can be a very different setting.
/// </summary>
/// <remarks>The fields tell it themselves, because the browser's change event doesn't reach the elements around a field here.</remarks>
public sealed class TypedNumber
{
	/// <summary>Nobody pauses this long in the middle of a number.</summary>
	private static readonly TimeSpan _Pause = TimeSpan.FromSeconds(2);

	private object? _Field;
	private long _LastKey;

	/// <summary>A number has been started, and neither Enter nor leaving the field nor a pause has finished it.</summary>
	public bool IsHalf => _Field is not null && Stopwatch.GetElapsedTime(_LastKey) < _Pause;

	public void Start(object field) => (_Field, _LastKey) = (field, Stopwatch.GetTimestamp());

	public void Finish(object field)
	{
		if (ReferenceEquals(_Field, field))
		{
			_Field = null;
		}
	}
}

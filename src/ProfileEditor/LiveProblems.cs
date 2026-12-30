using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// What keeps parts of the profile from working at the moment, as they say it themselves, for example that a game isn't
/// running. Empty without live values.
/// </summary>
public sealed class LiveProblems
{
	private Dictionary<(SetupPartKind Kind, string Key), (string Text, bool IsFault)> _Texts = [];
	private Dictionary<(SetupPartKind Kind, string Key), (string Text, bool IsFault)> _Before = [];

	/// <param name="kind">What it is.</param>
	/// <param name="key">Which one, as <see cref="SetupPartKind"/> says it.</param>
	/// <returns>A sentence for the user. Null if nothing is wrong, or if nobody knows.</returns>
	public string? Of(SetupPartKind kind, string key) => _Texts.GetValueOrDefault((kind, key)).Text;

	/// <summary>False if the user has nothing to change about it.</summary>
	public bool IsFault(SetupPartKind kind, string key) => _Texts.GetValueOrDefault((kind, key)).IsFault;

	/// <summary>Under which <see cref="LiveValues"/> draws a part again when its text changes. No route has such an id.</summary>
	internal static string KeyOf(SetupPartKind kind, string key) => $"\0problem {(int)kind}\n{key}";

	/// <param name="message">Has all of them.</param>
	/// <param name="changed">Gets the <see cref="KeyOf"/> of each one that is another now.</param>
	internal void Read(LiveProblemsReader message, Action<string> changed)
	{
		(_Texts, _Before) = (_Before, _Texts);
		_Texts.Clear();
		while (message.MoveNext())
		{
			_Texts[(message.Kind, message.Key)] = (message.Text, message.IsFault);
		}

		Tell(changed);
	}

	internal void Clear(Action<string> changed)
	{
		(_Texts, _Before) = (_Before, _Texts);
		_Texts.Clear();
		Tell(changed);
	}

	private void Tell(Action<string> changed)
	{
		foreach (var (part, text) in _Texts)
		{
			if (_Before.GetValueOrDefault(part) != text)
			{
				changed(KeyOf(part.Kind, part.Key));
			}
		}

		foreach (var part in _Before.Keys)
		{
			if (!_Texts.ContainsKey(part))
			{
				changed(KeyOf(part.Kind, part.Key));
			}
		}
	}
}

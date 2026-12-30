using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Whether the field with the cursor holds text that isn't stored yet. The keys for undo are for that text then, and the
/// browser takes it back itself. No field has to say anything for this: one that stores each letter has edited the profile
/// by the time the event gets here, and any other keeps its text until the browser says that it is done.
/// </summary>
/// <param name="js">The browser.</param>
public sealed class UnsavedText(IJSRuntime js)
{
	// What the field showed when all of it was stored. Null if that isn't known, or it isn't a field.
	private string? _Stored;
	private bool _IsStoredKnown;

	// What the user has made of it since.
	private string? _Typed;

	private (Workspace? Work, int Edits) _At;

	/// <summary>Another element has the focus, or the page is about to change what the field shows.</summary>
	public void Forget() => (_Stored, _IsStoredKnown, _Typed) = (null, false, null);

	/// <summary>Before the browser puts a letter into the field, and after the field itself has done something with the key, such as storing on Enter.</summary>
	public void Look(Workspace? work)
	{
		var at = (work, work?.Edits ?? 0);
		if (at != _At || _Typed is null && !_IsStoredKnown)
		{
			_At = at;
			Settle(Read(out _));
		}
	}

	/// <summary>The text has changed.</summary>
	/// <param name="work">The open profile, after the field has heard of it.</param>
	/// <param name="isDone">The user has finished it, such as with Enter. A field that refuses the text says so with aria-invalid.</param>
	public void Hear(Workspace? work, bool isDone)
	{
		var text = Read(out var isRefused);
		var at = (work, work?.Edits ?? 0);
		if (at != _At || isDone && !isRefused)
		{
			Settle(text);
		}
		else
		{
			_Typed = text;
		}

		_At = at;
	}

	/// <summary>Whether Ctrl+Z is for the text.</summary>
	public bool IsThere => IsShown && _Typed != _Stored;

	/// <summary>Whether the text is still as the user has typed it, or taken it back. Ctrl+Y is for the text then.</summary>
	public bool IsShown => _Typed is { } typed && Read(out _) == typed;

	private void Settle(string? text) => (_Stored, _IsStoredKnown, _Typed) = (text, true, null);

	private string? Read(out bool isRefused)
	{
		using var element = ((IJSInProcessRuntime)js).GetValue<IJSInProcessObjectReference?>("document.activeElement");
		if (element?.Invoke<bool>("matches", "input, textarea") != true)
		{
			isRefused = false;
			return null;
		}

		isRefused = element.Invoke<bool>("matches", "[aria-invalid=true]");
		return element.GetValue<string?>("value");
	}
}
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Whether somebody moved the pointer to where it is. Something that opens by itself under a pointer that rests, because
/// a list was scrolled with the keys, says something nobody asked for and covers the rows.
/// </summary>
public sealed class PointerMoves(IJSRuntime js)
{
	private IJSInProcessObjectReference? _Module;

	public async Task LoadAsync() => _Module = await js.InvokeAsync<IJSInProcessObjectReference>("import", "./pointer.js");

	/// <summary>Only in the handler of an event of the mouse. False until the script is here.</summary>
	public bool Rests => _Module?.Invoke<bool>("rests") == true;

	/// <summary>Done when the pointer is moved again.</summary>
	public async Task MovedAsync()
	{
		if (_Module is { } module)
		{
			await module.InvokeVoidAsync("moved", CancellationToken.None);
		}
	}
}

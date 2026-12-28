using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Calls a handler without rendering its component after it. For events that come all the time and are
/// nearly always none of the component's business.
/// </summary>
internal sealed class Quiet : IHandleEvent
{
	public static readonly Quiet Instance = new();

	public Task HandleEventAsync(EventCallbackWorkItem item, object? arg) => item.InvokeAsync(arg);
}

using System.Text;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>Gives the user a file that the page has made.</summary>
public static class FileDownload
{
	public static void Start(IJSInProcessRuntime js, string name, string text)
	{
		// The browser only takes a name for the file from a link. It needn't be on the page.
		using var link = js.Invoke<IJSInProcessObjectReference>("document.createElement", "a");
		link.SetValue("href", "data:text/plain;charset=utf-8;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)));
		link.SetValue("download", name);
		link.InvokeVoid("click");
	}
}

namespace SharpSticks.ProfileEditor;

/// <summary>What is shown in place of the profile.</summary>
public enum OverPage
{
	Settings,
	Log,
	Print,
}

// The pages that take the place of the profile until they are closed. Whatever shows something of the profile closes them.
public partial class Editor
{
	private OverPage _Over;

	private bool Shows(OverPage page) => _ShowSettings && _Over == page;

	private void ShowOver(OverPage page)
	{
		_Cards.Close();
		_Arriving = null;
		(_ShowSettings, _Over) = (true, page);
		StateHasChanged();
	}

	private void ShowLog() => ShowOver(OverPage.Log);
	private void ShowPrint() => ShowOver(OverPage.Print);
}
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Hiding the modes at the left, and the button before the tabs that is there instead.
public partial class Editor
{
	private const string ModesButton = "modes-open";

	private ModesColumn _Modes = null!;
	private ModePane? _ModePane;

	/// <summary>Where the button is while its list is open.</summary>
	private ModeBox? _ModesAt;

	private void OpenModes()
	{
		_Cards.Close();
		_ModesAt = ModeDom.Box(Js, ModesButton);
	}

	private void CloseModes()
	{
		_ModesAt = null;
		_FocusNext = () => ModeDom.Focus(Js, ModesButton);
	}

	private void HideModes()
	{
		_Modes.Set(true);
		_FocusNext = () => ModeDom.Focus(Js, ModesButton);
	}

	private void ShowModes()
	{
		_ModesAt = null;
		_Modes.Set(false);
		_FocusNext = () => ModeDom.Focus(Js, "mode-tree");
	}

	/// <summary>Shows the setup of the selected mode.</summary>
	private void SetUpMode()
	{
		ShowModes();
		var isMain = ProfileIds.IsMain(_Work!.Layer.Id);
		_FocusNext = () =>
		{
			// The name of the main mode can't be changed, so the keys stay in the tree.
			ModeDom.Focus(Js, "mode-tree");
			ModeDom.ArriveAt(Js, isMain ? "mode-title" : "mode-name");
		};
	}

	private void PickMode(string id)
	{
		_ModesAt = null;
		if (!ProfileIds.Comparer.Equals(id, _Work!.Layer.Id))
		{
			_Work.SelectRoute(null);
			_Work.SelectLayer(id);
		}

		_FocusNext = FocusList;
	}

	private void AddModeFromList()
	{
		_ModesAt = null;
		_ModePane!.AddChild();
		_FocusNext = FocusList;
	}
}

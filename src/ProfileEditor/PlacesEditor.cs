using System.Collections.Immutable;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Going to places, back and forward, and the search. The panes know nothing of it: the place is read
// from what they show after each rendering.
public partial class Editor
{
	private const long DoubleShiftMs = 400;

	private PlacesHistory _History = null!;

	/// <summary>A new number creates the lists again, so that no filter hides what was gone to.</summary>
	private int _ListKey;

	// Set while several parts of the place change, so that the states in between are no places.
	private bool _IsMoving;
	private bool _IsExplicit;
	private bool _IsArriving;

	private List<SearchItem>? _Search;
	private bool _ShowHistory;
	private IJSInProcessObjectReference? _FocusBefore;
	private Action? _FocusNext;

	private long _ShiftAt;
	private bool _IsShiftAlone;

	/// <summary>
	/// Calls a handler without rendering the page after it. These two get every key and every click, and
	/// nearly all of them are none of their business.
	/// </summary>
	private sealed class Quiet : IHandleEvent
	{
		public static readonly Quiet Instance = new();

		public Task HandleEventAsync(EventCallbackWorkItem item, object? arg) => item.InvokeAsync(arg);
	}

	private EventCallback<KeyboardEventArgs> RootKey => new(Quiet.Instance, (Action<KeyboardEventArgs>)OnRootKey);
	private EventCallback<MouseEventArgs> RootDown => new(Quiet.Instance, (Action<MouseEventArgs>)(_ => { _IsShiftAlone = false; }));

	private void StartHistory()
	{
		_History = new(Navigation, Js);
		_History.Arrived += from => _ = InvokeAsync(() => ArriveAsync(from));
		_History.AddressChanged += () => _ = InvokeAsync(OnAddressAsync);
	}

	/// <summary>The profile that was open before a reload, if it still exists.</summary>
	private string? RememberedProfile =>
		_History.Current?.Place.Profile is { } id && _Profiles!.Value.Any(profile => profile.Id == id) ? id : null;

	/// <summary>After the first profile is loaded: back to where a reload was.</summary>
	private async Task ReturnAsync()
	{
		if (_History.Current is { } entry)
		{
			_IsArriving = true;
			if (entry.Place.Profile == _Work!.ProfileId)
			{
				await ShowAsync(entry.Place);
			}
		}
	}

	private static Place PlaceOf(Workspace work, EditorTab tab)
	{
		var controls = tab switch
		{
			EditorTab.Inputs => ControlsView.Of(work).Inputs,
			EditorTab.Outputs => ControlsView.Of(work).Outputs,
			_ => null,
		};
		var selection = PaneSelection.Of(work);
		return new()
		{
			Profile = work.ProfileId,
			Tab = tab,
			Mode = work.Layer.Id,
			Route = work.RouteId,
			Group = controls?.Group,
			Origin = controls?.Origin,
			Device = tab == EditorTab.Devices ? selection.Device : null,
			Version = tab == EditorTab.Profile ? selection.Version : null,
		};
	}

	protected override void OnAfterRender(bool firstRender)
	{
		if (_Work is { } work && !_IsMoving)
		{
			var place = PlaceOf(work, _Tab);
			if (_History.Current?.Place.IsSame(place) != true
			    && _History.Track(place, PlaceText.Describe(work, place)?.Title ?? string.Empty, _IsExplicit, _IsArriving))
			{
				// For the buttons in the header.
				StateHasChanged();
			}

			_IsExplicit = _IsArriving = false;
		}

		var focus = _FocusNext;
		_FocusNext = null;
		focus?.Invoke();

		// Apply and Undo switch themselves off when they are done. A switched off button gets no keys, and
		// neither would the page. The browser takes the focus away only later, so both states count.
		if (_Work is not null && IsFocused("body, :disabled"))
		{
			ModeDom.Focus(Js, "frame");
		}
	}

	private void FocusList() => ModeDom.Focus(Js, _OldDraft is not null ? "draft-keep" : _Tab switch
	{
		EditorTab.Routes => "routes-list",
		EditorTab.Devices => "devices-list",
		EditorTab.Profile => "pf-versions",
		_ => "controls",
	});

	/// <summary>Shows a place of any profile, or what is left of it.</summary>
	private async Task ShowAsync(Place place)
	{
		_IsMoving = true;
		try
		{
			if (!ProfileIds.Comparer.Equals(place.Profile, _Work!.ProfileId))
			{
				await LoadAsync(place.Profile);
			}

			var work = _Work;
			place = PlaceText.Nearest(work, place);
			work.SelectLayer(place.Mode);
			if (place.Tab is EditorTab.Inputs or EditorTab.Outputs)
			{
				place = SelectControl(work, place);
			}

			work.SelectRoute(place.Route);
			if (place.Tab == EditorTab.Devices)
			{
				PaneSelection.Of(work).SelectDevice(place.Device);
			}
			else if (place.Tab == EditorTab.Profile)
			{
				PaneSelection.Of(work).SelectVersion(place.Version);
			}

			_Tab = place.Tab;
			_ShowProblems = false;
			_ListKey++;
			_FocusNext = FocusList;
		}
		finally
		{
			_IsMoving = false;
		}

		StateHasChanged();
	}

	private static Place SelectControl(Workspace work, Place place)
	{
		var isInput = place.Tab == EditorTab.Inputs;
		var view = ControlsView.Of(work);
		var controls = isInput ? view.Inputs : view.Outputs;
		(controls.Group, controls.Origin) = (place.Group, place.Origin);
		view.IsPlaced = place.Group is not null;
		if (place.Origin is null)
		{
			return place;
		}

		var line = (isInput ? ControlsModel.Inputs(work) : ControlsModel.Outputs(work))
			.FirstOrDefault(group => group.Id == place.Group)?.Lines.FirstOrDefault(line => line.Origin == place.Origin);
		if (line?.IsIn(view.Scope) == false)
		{
			view.Scope = ControlScope.All;
		}

		return place with { Route = line?.Route?.Id };
	}

	/// <summary>The user asked for this place.</summary>
	private Task GoAsync(Place place) => Try(() =>
	{
		_IsExplicit = true;
		return ShowAsync(place);
	});

	/// <summary>What a visited place is called now. Null if it doesn't exist anymore.</summary>
	private (string Title, string Detail)? TextOf(PlaceEntry entry)
	{
		if (ProfileIds.Comparer.Equals(entry.Place.Profile, _Work!.ProfileId))
		{
			return PlaceText.Describe(_Work, entry.Place);
		}

		// The names in it are not known without its document, so the title is the one it had.
		return _Profiles?.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, entry.Place.Profile)) is { } other
			? (entry.Title, other.Name)
			: null;
	}

	/// <summary>The nearest visited place in one direction that still exists.</summary>
	private PlaceEntry? Next(int from, bool back) => back
		? _History.Entries.LastOrDefault(entry => entry.Number < from && TextOf(entry) is not null)
		: _History.Entries.FirstOrDefault(entry => entry.Number > from && TextOf(entry) is not null);

	private PlaceEntry? BackEntry => _History.Current is { } current ? Next(current.Number, back: true) : null;
	private PlaceEntry? ForwardEntry => _History.Current is { } current ? Next(current.Number, back: false) : null;

	private string BackTip => BackEntry is { } entry && TextOf(entry) is var (title, detail)
		? $"Back to {title}, {detail} (Alt+Left or mouse back button)"
		: "Nothing to go back to";

	private string ForwardTip => ForwardEntry is { } entry && TextOf(entry) is var (title, detail)
		? $"Forward to {title}, {detail} (Alt+Right or mouse forward button)"
		: "Nothing to go forward to";

	private List<HistoryList.Visit> Visits =>
	[
		.._History.Entries.Select(entry => TextOf(entry) is var (title, detail) ? new HistoryList.Visit(entry, title, detail) : null)
			.OfType<HistoryList.Visit>(),
	];

	private void Step(bool back)
	{
		if ((back ? BackEntry : ForwardEntry) is { } entry)
		{
			_History.Go(entry);
		}
	}

	/// <summary>The browser is at another entry, by our buttons or its own.</summary>
	private async Task ArriveAsync(int from)
	{
		if (_Work is null || _IsMoving)
		{
			// Another profile is loading. The loop below goes on to wherever the browser is by then.
			return;
		}

		_Search = null;
		_ShowHistory = false;
		int number;
		do
		{
			var entry = _History.Current!;
			number = entry.Number;
			if (TextOf(entry) is null && Next(number, back: number < from) is { } further)
			{
				// Whatever was here is gone. The next place in this direction comes with the next event.
				_History.Go(further);
				return;
			}

			if (entry.Place.IsSame(PlaceOf(_Work, _Tab)))
			{
				break;
			}

			_IsArriving = true;
			await Try(() => ShowAsync(TextOf(entry) is null ? entry.Place with { Profile = _Work.ProfileId } : entry.Place));
			from = number;
		} while (_History.Current!.Number != number);

		StateHasChanged();
	}

	/// <summary>
	/// The address was changed by hand. A link with a token doesn't load the page again if only the part
	/// behind the # differs, and the token must not stay in the address.
	/// </summary>
	private async Task OnAddressAsync()
	{
		await TakeTokenAsync(new(Navigation.Uri));
		if (_Failure is not null)
		{
			Navigation.NavigateTo(Navigation.BaseUri, forceLoad: true);
			return;
		}

		_History.Adopt();
	}

	private void OnRootKey(KeyboardEventArgs args)
	{
		if (_Work is null || _Search is not null || _ShowHistory || _OldDraft is not null)
		{
			return;
		}

		if (args.Key == "Shift")
		{
			if (!args.Repeat)
			{
				var now = Environment.TickCount64;
				if (_IsShiftAlone && now - _ShiftAt < DoubleShiftMs)
				{
					_ShiftAt = 0;
					OpenSearch();
				}
				else
				{
					_ShiftAt = now;
				}

				_IsShiftAlone = true;
			}

			return;
		}

		_IsShiftAlone = false;
		if (args is { AltKey: true, CtrlKey: false })
		{
			switch (args.Key)
			{
				case "ArrowLeft" or "ArrowRight":
					// The browser knows this key too and would go twice.
					ModeDom.PreventDefault(Js);
					Step(back: args.Key == "ArrowLeft");
					break;
				// Alt+Down moves the step of a macro and opens a list of choices.
				case "ArrowDown" when !IsFocused(".mode-grip, select"):
					ModeDom.PreventDefault(Js);
					OpenHistory();
					break;
			}

			return;
		}

		if (!args.CtrlKey && !args.MetaKey)
		{
			return;
		}

		switch (args.Key.ToLowerInvariant())
		{
			case "k":
				ModeDom.PreventDefault(Js);
				OpenSearch();
				break;
			case "z" when args.ShiftKey:
			case "y":
				_Work.Redo();
				break;
			case "z":
				_Work.Undo();
				break;
		}
	}

	private IJSInProcessObjectReference? Focused() =>
		((IJSInProcessRuntime)Js).GetValue<IJSInProcessObjectReference?>("document.activeElement");

	private bool IsFocused(string selector)
	{
		using var element = Focused();
		return element?.Invoke<bool>("matches", selector) == true;
	}

	private void KeepFocus()
	{
		_FocusBefore?.Dispose();
		_FocusBefore = Focused();
	}

	private void ReturnFocus()
	{
		_FocusNext ??= () =>
		{
			var element = _FocusBefore;
			_FocusBefore = null;

			// Without an element in focus, the page wouldn't get the next key.
			if (element?.Invoke<bool>("matches", "nav *, main *, aside *") == true)
			{
				element.InvokeVoid("focus", new Dictionary<string, bool> { ["preventScroll"] = true });
			}
			else
			{
				FocusList();
			}

			element?.Dispose();
		};
	}

	private void OpenHistory()
	{
		KeepFocus();
		_ShowHistory = true;
		StateHasChanged();
	}

	private void CloseHistory()
	{
		_ShowHistory = false;
		ReturnFocus();
	}

	private void PickVisit(PlaceEntry entry)
	{
		CloseHistory();
		_History.Go(entry);
	}

	private void OpenSearch()
	{
		KeepFocus();
		_Search = [..SearchItems.Of(_Work!), ..ProfileItems(), ..Actions()];
		StateHasChanged();
	}

	private void CloseSearch()
	{
		_Search = null;
		ReturnFocus();
	}

	private async Task RunAsync(SearchItem item)
	{
		CloseSearch();
		if (item.Place is { } place)
		{
			await GoAsync(place);
		}
		else if (item.Run is { } run)
		{
			await run();
		}
	}

	//TODO: branches and named versions, once the app has them.
	private IEnumerable<SearchItem> ProfileItems() => _Profiles!.Value.Select(profile =>
		new SearchItem(SearchGroup.Profiles, profile.Name, profile.Id == _Work!.ProfileId ? "open" : profile.IsRunning ? "running" : string.Empty)
		{
			Place = profile.Id == _Work.ProfileId ? PlaceOf(_Work, _Tab) : new() { Profile = profile.Id, Tab = _Tab },
		});

	/// <summary>Only what works right now.</summary>
	//TODO: Save a version, New branch, Add an extension, Edit zones and Listen for input, once they exist.
	private IEnumerable<SearchItem> Actions()
	{
		var work = _Work!;
		yield return Do("Add child mode", () => AddModeAsync(string.Empty));
		if (work.CanUndo)
		{
			yield return Do("Undo", work.Undo);
		}

		if (work.CanRedo)
		{
			yield return Do("Redo", work.Redo);
		}

		if (CanApply)
		{
			yield return Do("Apply changes", ApplyAsync);
		}

		if (IsRunning || work.Pending > 0 || work.Errors == 0)
		{
			yield return Do(IsRunning ? "Stop this profile" : "Start this profile", ToggleRun);
		}

		if (work.Problems.Length > 0)
		{
			yield return Do("Show problems", () => { _ShowProblems = true; });
		}

		yield return Do("Switch light or dark", ToggleTheme);
		foreach (var tab in Enum.GetValues<EditorTab>())
		{
			yield return new(SearchGroup.Actions, $"Show {tab}") { Place = PlaceOf(work, tab) };
		}

		SearchItem Do(string title, Delegate action) => new(SearchGroup.Actions, title)
		{
			Run = async () =>
			{
				if (action is Func<Task> run)
				{
					await run();
				}
				else
				{
					((Action)action)();
				}
			},
		};
	}

	/// <summary>What the search can make with the text as its name.</summary>
	//TODO: a new input, output, profile and route from here, as in the prototype.
	private IEnumerable<SearchItem> NewItems(string name)
	{
		var quoted = name.Length > 0 ? $" “{name}”" : string.Empty;
		yield return new(SearchGroup.Modes, $"New mode{quoted}") { IsNew = true, Run = () => AddModeAsync(name) };
		var work = _Work!;
		if (work.Route is { } route && ProfileIds.Comparer.Equals(route.Layer, work.Layer.Id) && RouteModifier.Has(route)
		    && RouteModifier.Curve(work.Document, RouteModifier.Get(route)) is not null)
		{
			yield return new(SearchGroup.Curves, $"New curve{quoted}", "for the selected route")
			{
				IsNew = true,
				Run = () =>
				{
					AddCurve(route.Id, name);
					return Task.CompletedTask;
				},
			};
		}
	}

	private Task AddModeAsync(string name)
	{
		var work = _Work!;
		var parent = work.Layer.Id;
		var id = ModeEdits.NewId(work.Document, "m");
		work.Edit(document =>
		{
			var added = ModeEdits.AddChild(document, parent, id);
			return name.Length > 0 ? ModeEdits.Change(added, id, layer => layer with { Name = name }) : added;
		});
		return GoAsync(PlaceOf(work, _Tab) with { Mode = id, Route = null });
	}

	private void AddCurve(string routeId, string name)
	{
		var id = ModeEdits.NewId(_Work!.Document, "c");
		var curve = new CurveDto { Name = name.Length > 0 ? name : "New curve" };
		_Work.Edit(document => RouteModifier.Replace(
			document with { Curves = (document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty).Add(id, curve) },
			routeId, route => RouteModifier.Set(route, new CurveReferenceDto { Curve = id })));
	}

	private async Task GoToAsync(ProfileProblem problem)
	{
		if (PlaceText.Of(_Work!, problem) is not { } place)
		{
			return;
		}

		await GoAsync(place);
		if (AxisUse.FieldOf(problem) is { } field)
		{
			// The list that opens takes the focus itself after this render, so the field gets it after the next.
			_FocusNext = () =>
			{
				_FocusNext = () => ModeDom.Focus(Js, field);
				StateHasChanged();
			};
			StateHasChanged();
		}
	}
}

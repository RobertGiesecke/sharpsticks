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

	/// <summary>What was selected when the search was opened.</summary>
	private string? _SearchHere;

	private bool _ShowHistory;
	private IJSInProcessObjectReference? _FocusBefore;
	private Action? _FocusNext;

	// Set while the page goes to a problem that has a field. The list then leaves the focus alone.
	private string? _FieldToFocus;

	private long _ShiftAt;
	private bool _IsShiftAlone;

	// These two get every key and every click.
	private EventCallback<KeyboardEventArgs> RootKey => new(Quiet.Instance, (Action<KeyboardEventArgs>)OnRootKey);
	private EventCallback<MouseEventArgs> RootDown => new(Quiet.Instance, (Action<MouseEventArgs>)(args =>
	{
		_Cards.Press();
		_Tips?.Hide();
		_Live?.ComeBack();
		_IsShiftAlone = false;
		_IsPressed |= args.Button == 0;
	}));

	private void StartHistory()
	{
		_History = new(Navigation, Js, Clock);
		_History.Arrived += from => _ = InvokeAsync(() => ArriveAsync(from));
		_History.AddressChanged += () => _ = InvokeAsync(OnAddressAsync);
	}

	/// <summary>
	/// What the page shows first: where a reload was, or else where the address leads, or else where the user
	/// was last. Only somebody who was never here gets the profile that runs, or the first one.
	/// </summary>
	private async Task OpenFirstAsync(Place? asked, ImmutableArray<LastPlace> last)
	{
		var isReload = _History.Current is not null;
		if (_History.Current is { } entry && IsKnown(entry.Place.Profile))
		{
			asked = entry.Place;
		}

		var place = asked is not null && IsKnown(asked.Profile) ? asked
			: last.Select(static known => PlaceUrl.Read(known.Place).Place).FirstOrDefault(known => known is not null && IsKnown(known.Profile));
		var profiles = _Profiles!.Value;
		if (place is null ? profiles.IsEmpty : !IsListed(place.Profile))
		{
			_IsArriving = isReload;
			await ShowUnreadAsync(place is null ? _Unreadable[0] : FindUnread(place.Profile)!, place);
			if (asked is not null && !isReload)
			{
				SayIfGone(asked);
			}

			return;
		}

		// The page is drawn while the profile loads. What it shows then is no place yet: after a reload it would
		// become a visit of its own and take away those that Forward leads to.
		_IsMoving = true;
		try
		{
			await LoadAsync(place?.Profile ?? (StartText.RunsInstead(profiles, string.Empty) ?? profiles.FirstOrDefault(static profile => profile.IsRunning) ?? profiles[0]).Id, Listed(place));
		}
		finally
		{
			_IsMoving = false;
		}

		_IsArriving = isReload;
		if (place is not null)
		{
			await ShowAsync(place, isLink: asked is not null && !isReload);
		}

		if (asked is not null && !isReload)
		{
			SayIfGone(asked);
		}
	}

	private bool IsListed(string profileId) => _Profiles!.Value.Any(profile => ProfileIds.Comparer.Equals(profile.Id, profileId));

	/// <summary>The branch of a place. Null if it names none, or one that is gone.</summary>
	private string? Listed(Place? place) => place?.Branch is { } branch
		&& _Profiles!.Value.Any(profile => ProfileIds.Comparer.Equals(profile.Id, place.Profile) && profile.Branches.Any(other => other.Id == branch)) ? branch : null;

	private const string ProfileIsGone = "The profile of that link isn’t there anymore.";
	private const string PlaceIsGone = "What that link leads to isn’t there anymore. This is the nearest place.";

	/// <summary>An address can be older than the profile.</summary>
	private void SayIfGone(Place asked)
	{
		if (_Work is not { } work)
		{
			if (_Unread is { } file && !ProfileIds.Comparer.Equals(asked.Profile, file.Id))
			{
				CommandFailure = ProfileIsGone;
			}

			return;
		}

		if (!ProfileIds.Comparer.Equals(asked.Profile, work.ProfileId))
		{
			work.Say(ProfileIsGone, NoticeKind.Bad);
		}
		else if (!PlaceText.Nearest(work, asked).IsSame(asked)
		         || asked is { Tab: EditorTab.Inputs or EditorTab.Outputs, Group: { } group, Origin: { } origin }
		         && !(asked.Tab == EditorTab.Inputs ? ReportedThings.WithInputs(work) : ControlsModel.Outputs(work)).Any(controls => controls.Id == group && controls.Listed.Any(line => line.Is(origin))))
		{
			work.Say(PlaceIsGone, NoticeKind.Bad);
		}
	}

	private static readonly TimeSpan _PlaceDelay = TimeSpan.FromSeconds(1);
	private CancellationTokenSource? _PlaceWait;

	/// <summary>
	/// The user has gone somewhere or changed something. The app remembers where, a moment after the last time,
	/// and the editor opens there next time.
	/// </summary>
	private void KeepPlaceSoon()
	{
		_PlaceWait?.Cancel();
		_PlaceWait = new();
		_ = WaitAsync(_PlaceWait.Token);

		async Task WaitAsync(CancellationToken cancellation)
		{
			await Task.Delay(_PlaceDelay, Clock, cancellation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
			if (!cancellation.IsCancellationRequested)
			{
				await KeepPlaceAsync();
			}
		}
	}

	private async Task KeepPlaceAsync()
	{
		if (_PlaceWait is null || _Work is not { } work)
		{
			return;
		}

		_PlaceWait.Cancel();
		_PlaceWait = null;
		var place = PlaceUrl.Of(PlaceOf(work, _Tab));
		try
		{
			await _Host!.AskAsync("place.save", json =>
			{
				json.WriteString("profile", work.ProfileId);
				json.WriteString("place", place);
			});
		}
		catch (HostException)
		{
			// The profile was removed just now, or the connection is gone, which the page says itself.
		}
	}

	private Place PlaceOf(Workspace work, EditorTab tab)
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
			Branch = ShowsRunning ? null : work.Branch,
			Tab = tab,
			Mode = work.Layer.Id,
			Route = work.RouteId,
			Stage = (tab == EditorTab.Modifiers ? selection.Modifier : work.RouteId) is not null && selection.ShowsPrecision ? ModifierSlots.Precision : null,
			Group = controls?.Group,
			Origin = controls?.Origin,
			Zone = controls?.Zone,
			Modifier = tab == EditorTab.Modifiers ? selection.Modifier : null,
			Device = tab == EditorTab.Devices ? selection.Device : null,
			Version = tab == EditorTab.Profile ? selection.Version : null,
			Extension = tab == EditorTab.Profile ? selection.Extension : null,
		};
	}

	protected override void OnAfterRender(bool firstRender)
	{
		// Whatever has changed, the page was drawn after it.
		_Notices.DropOutdated();
		DropOldWhy();

		// The profile that is shown can be another one, or the app has just said that it wants to know.
		_ = TellFocusAsync();
		if (_Work is { } work && !_IsMoving)
		{
			var place = PlaceOf(work, _Tab);
			if (_History.Current?.Place.IsSame(place) != true)
			{
				KeepPlaceSoon();
			}

			if ((_History.Current?.Place.IsSame(place) != true || _History.Current.Place.Branch != place.Branch)
			    && _History.Track(place, PlaceText.Describe(work, place)?.Title ?? string.Empty, _IsExplicit, _IsArriving))
			{
				// For the buttons in the header.
				StateHasChanged();
			}

			_IsExplicit = _IsArriving = false;
			SayStep(work, place);
			_Advanced.Arrive(place);
		}
		else if (_Unread is { } file && _Work is null && !_IsMoving)
		{
			if (_History.Track(_UnreadPlace, file.Name, _IsExplicit, _IsArriving))
			{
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
		EditorTab.Modifiers => "modifiers-list",
		EditorTab.Devices => "devices-list",
		EditorTab.Profile => _Work is { } work && PaneSelection.Of(work).Extension is not null ? "pf-extensions" : _Versions.FocusId,
		_ => "controls",
	});

	/// <summary>Shows a place of any profile, or what is left of it.</summary>
	/// <param name="place">The place.</param>
	/// <param name="isLink">It is from an address that somebody has opened, and not where the page was before.</param>
	private async Task ShowAsync(Place place, bool isLink = false)
	{
		_IsMoving = true;
		_ModesAt = null;
		try
		{
			if (!IsListed(place.Profile) && FindUnread(place.Profile) is { } file)
			{
				await ShowUnreadAsync(file, place);
				return;
			}

			// It was about the place before this one.
			if (_Work?.Notice?.Text is ProfileIsGone or PlaceIsGone)
			{
				_Work.Say(null);
			}

			var branch = Listed(place);
			if (_Work is null || !ProfileIds.Comparer.Equals(place.Profile, _Work.ProfileId) || branch is not null && branch != _Work.Branch)
			{
				await LoadAsync(place.Profile, branch);
			}

			var work = _Work!;
			place = PlaceText.Nearest(work, place);
			work.SelectLayer(place.Mode);
			if (place.Tab is EditorTab.Inputs or EditorTab.Outputs)
			{
				place = SelectControl(work, place);
			}

			work.SelectRoute(place.Route, place.Tab == EditorTab.Modifiers ? null : place.Stage);
			if (place.Tab == EditorTab.Modifiers)
			{
				PaneSelection.Of(work).SelectModifier(place.Modifier, place.Stage);
			}
			else if (place.Tab == EditorTab.Devices)
			{
				PaneSelection.Of(work).SelectDevice(place.Device);
			}
			else if (place.Tab == EditorTab.Profile)
			{
				PaneSelection.Of(work).SelectVersion(place.Version, leadsThere: _IsExplicit || isLink);
				if (place.Extension is { } extension)
				{
					PaneSelection.Of(work).SelectExtension(extension);
				}
			}

			_Tab = place.Tab;
			_ShowProblems = false;
			_ShowSettings = false;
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
		if (isInput && place.Group == States.Group)
		{
			view.ShowStates();
		}

		(controls.Group, controls.Origin) = (place.Group, place.Origin);
		controls.Zone = place.Zone;
		view.IsPlaced = place.Group is not null;
		if (place.Origin is null)
		{
			return place;
		}

		var line = (isInput ? ReportedThings.WithInputs(work) : ControlsModel.Outputs(work))
			.FirstOrDefault(group => group.Id == place.Group)?.Listed.FirstOrDefault(line => line.Is(place.Origin));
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

	/// <summary>Goes where a card leads.</summary>
	/// <param name="place">The place.</param>
	/// <param name="field">Gets the cursor there.</param>
	private async Task GoToCardAsync(Place place, CardField field)
	{
		if (field == CardField.Modifier && _Tab == EditorTab.Routes && place.Tab == EditorTab.Routes
		    && _Work is { } shown && ProfileIds.Comparer.Equals(place.Mode, shown.Layer.Id))
		{
			// The route is in the list already, which keeps its filter and where it is scrolled to.
			_IsExplicit = true;
			_ShowProblems = false;
			shown.SelectRoute(place.Route, place.Stage);
			_ShowSettings = false;
			StateHasChanged();
			await Task.Yield();
			ModeDom.Focus(Js, "curve-select");
			return;
		}

		if (field is CardField.None or CardField.ControlName)
		{
			await GoAsync(place);
			if (field == CardField.ControlName && _Work is { } work)
			{
				// Everything has to be drawn first, because the new list takes the focus.
				_FocusNext = null;
				await Task.Yield();
				ControlsView.Of(work).AskName();
			}

			return;
		}

		await GoToFieldAsync(place, field switch
		{
			CardField.SharedName => "shared-name",
			CardField.SideName => "side-name",
			CardField.ModeName => "mode-name",
			CardField.RouteName => "route-name",
			_ => "curve-select",
		}, isName: field != CardField.Modifier);
	}

	/// <summary>Goes to a place and puts the cursor into a field there.</summary>
	/// <param name="place">The place.</param>
	/// <param name="field">The id of the field. Null for none.</param>
	/// <param name="isName">What is in the field gets selected.</param>
	/// <param name="marks">Shows for a moment which field it is, for somebody who doesn't know what to look for.</param>
	/// <param name="arrived">Called when the place is shown, before the field is looked for.</param>
	private async Task GoToFieldAsync(Place place, string? field, bool isName = false, bool marks = false, Action? arrived = null)
	{
		_FieldToFocus = field;
		try
		{
			await GoAsync(place);
			arrived?.Invoke();
			if (field is not null)
			{
				_Advanced.LeadTo(field);
				// Everything has to be drawn first, also what is drawn because of other events on the way.
				_FocusNext = null;
				StateHasChanged();
				await Task.Yield();
				_Modes.ShowFor(field);
				if (!marks)
				{
					ModeDom.Focus(Js, field, isName);
				}
				else if (!ModeDom.ArriveAt(Js, field))
				{
					FocusList();
				}
			}
		}
		finally
		{
			_FieldToFocus = null;
		}
	}

	/// <summary>Opens the advanced settings with this field, for now, and puts the cursor into it.</summary>
	private async Task ShowAdvancedAsync(string field)
	{
		_Advanced.LeadTo(field);
		StateHasChanged();
		await Task.Yield();
		ModeDom.ArriveAt(Js, field);
	}

	/// <summary>What a visited place is called now. Null if it doesn't exist anymore.</summary>
	private (string Title, string Detail)? TextOf(PlaceEntry entry)
	{
		if (_Work is { } work && ProfileIds.Comparer.Equals(entry.Place.Profile, work.ProfileId))
		{
			return PlaceText.Describe(work, entry.Place);
		}

		// The names in it are not known without its document, so the title is the one it had.
		return _Profiles?.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, entry.Place.Profile)) is { } other
			? (entry.Title, other.Name)
			: FindUnread(entry.Place.Profile) is { } file ? (file.Name, UnreadableText.Word(file)) : null;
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
		.._History.Entries.Select(entry => TextOf(entry) is var (title, detail) ? new HistoryList.Visit(entry, title, detail, CardSubject.OfPlace(_Work!, entry.Place)) : null)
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
		if (_Work is null && _Unread is null || _IsMoving)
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

			var here = _Work is { } work ? PlaceOf(work, _Tab) : _UnreadPlace;
			if (entry.Place.IsSame(here))
			{
				break;
			}

			_IsArriving = true;
			await Try(() => ShowAsync(TextOf(entry) is null ? entry.Place with { Profile = here.Profile } : entry.Place));
			from = number;
		} while (_History.Current!.Number != number);

		StateHasChanged();
	}

	/// <summary>
	/// The address was changed by hand, or the app has opened a link here. That doesn't load the page again if only
	/// the part behind the # differs, and the token must not stay in the address.
	/// </summary>
	private async Task OnAddressAsync()
	{
		var (place, token) = TakeAddress(new(Navigation.Uri));
		if (_Failure is not null)
		{
			if (token is not null)
			{
				((IJSInProcessRuntime)Js).InvokeVoid("location.reload");
			}

			return;
		}

		if (token is not null && _Host is { } host)
		{
			if (host.IsLost)
			{
				// The app may have been started again with another one.
				host.Token = token;
			}
			else
			{
				// The link is an old one: the app takes the one that this window has.
				TakeKey(host.Token);
				((IJSInProcessRuntime)Js).InvokeVoid("sessionStorage.removeItem", TokenBeforeKey);
			}
		}

		_History.Adopt();
		if (place is null || _Work is null && _Unread is null)
		{
			// The settings, perhaps.
			StateHasChanged();
			return;
		}

		_Search = null;
		_ShowHistory = false;
		_IsArriving = true;
		if (IsKnown(place.Profile))
		{
			await Try(() => ShowAsync(place, isLink: true));
		}

		SayIfGone(place);
	}

	private void OnRootKey(KeyboardEventArgs args)
	{
		_Tips?.Hide();
		FieldText.Look(_Work);
		if (IsLeaving(args))
		{
			_ = Task.WhenAll(SaveDraftAsync(), KeepPlaceAsync());
		}

		// The last one to get a key. What a link has said about it doesn't hold for the next one.
		if (_Cards.TakeKey(args.Key))
		{
			return;
		}

		if (_Work is null && _Unread is null || _Search is not null || _ShowHistory || _ModesAt is not null || _OldDraft is not null || _AsksToRun)
		{
			return;
		}

		if (args.Key == "Shift")
		{
			if (!args.Repeat)
			{
				var now = Clock.GetTimestamp();
				if (_IsShiftAlone && Clock.GetElapsedTime(_ShiftAt, now).TotalMilliseconds < DoubleShiftMs)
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
		if (args is { Key: "k" or "K", CtrlKey: true } or { Key: "k" or "K", MetaKey: true })
		{
			ModeDom.PreventDefault(Js);
			OpenSearch();
			return;
		}

		// Only the search is of use beside a profile that can't be opened.
		if (_Work is null)
		{
			return;
		}

		// In a window above the settings, it only closes that window.
		if (args.Key == "Escape" && _ShowSettings && ModeDom.IsFrom(Js, "#settings, #settings *, #log, #log *, #print, #print *, #frame, body"))
		{
			CloseSettings();
			return;
		}

		if (args is { Key: "Insert", AltKey: false, CtrlKey: false, ShiftKey: false, MetaKey: false, Repeat: false })
		{
			// With Shift it pastes. The windows of the other pickers let some keys through, and in a field it is a key of the field.
			if (_Tab == EditorTab.Routes && !IsFocused("[role=dialog] *, input, textarea"))
			{
				ModeDom.PreventDefault(Js);
				AddRoute();
			}
			else if (_Tab == EditorTab.Inputs && ControlsView.Of(_Work).ShowsStates && !IsFocused("[role=dialog] *, input, textarea"))
			{
				ModeDom.PreventDefault(Js);
				AddState();
			}
			else if (_Tab == EditorTab.Modifiers && !IsFocused("[role=dialog] *, input, textarea"))
			{
				ModeDom.PreventDefault(Js);
				AddModifier();
			}

			return;
		}

		// With Shift too, Left and Right move a device tab.
		if (args is { AltKey: true, CtrlKey: false, ShiftKey: false })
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
			// The browser would miss the rows that aren't in the page. Pressed again in the search, it is the browser's key.
			case "f" when SearchesForBrowser:
				ModeDom.PreventDefault(Js);
				OpenSearch();
				break;
			// A formula takes back its own text.
			case "z" or "y" when ModeDom.IsPrevented(Js):
				break;
			// The browser has an undo of its own for the text in a field. Only one of the two may take something back.
			case "z" when args.ShiftKey:
			case "y":
				if (!FieldText.IsShown)
				{
					ModeDom.PreventDefault(Js);
					FieldText.Forget();
					_Work.Redo();
				}

				break;
			case "z":
				if (!FieldText.IsThere)
				{
					ModeDom.PreventDefault(Js);
					FieldText.Forget();
					_Work.Undo();
				}

				break;
		}
	}

	/// <summary>Whether Ctrl+F opens the search of the page: the list of routes can be too long to be there as a whole.</summary>
	private bool SearchesForBrowser => _Tab == EditorTab.Routes && _Work?.Document.Routes.OrEmpty().Length > RowWindow.AllRows
		|| _Tab == EditorTab.Modifiers && _Work?.Document.Curves?.Count > RowWindow.AllRows;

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
			if (element?.Invoke<bool>("matches", "nav *, main *, aside *, #unread *") == true)
			{
				element.InvokeVoid("focus", new Dictionary<string, bool> { ["preventScroll"] = true });
			}
			else if (_Work is null)
			{
				FocusUnread();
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

	/// <summary>Asks for a route of the selected mode, from any tab.</summary>
	private void AddRoute() => AskForRoute(PickerRoutes.Add);

	private void AskForRoute(Func<Workspace, Action?, PickerPage> ask)
	{
		_Cards.Close();
		_Asker.Open(ask(_Work!, () =>
		{
			_IsExplicit = true;
			_Tab = EditorTab.Routes;
			_ShowProblems = false;
			_ShowSettings = false;

			// A filter could hide the new one.
			_ListKey++;
			StateHasChanged();
		}), "routes-list");
	}

	/// <summary>
	/// Asks for a control, by pressing it or by its name, and goes to the route of the selected mode that reads it. Without
	/// one it goes to the control in the Inputs list. Nothing is assigned: one that has no name gets one, and a device
	/// that the profile doesn't have comes into it, in one step for undo.
	/// </summary>
	private void Listen()
	{
		var work = _Work!;
		_Cards.Close();
		_Asker.Open(PickerControls.Find(work, picked =>
		{
			work.EndStep();
			work.Edit(picked.Apply);
			var found = ControlsModel.Inputs(work).SelectMany(static group => group.Lines.Select(line => (Group: group, Line: line)))
				.FirstOrDefault(entry => Equals(entry.Line.Control, picked.Value));
			if (found.Line is { } line)
			{
				_ = GoAsync(line is { InMode: true, Route: { } route }
					? PlaceOf(work, EditorTab.Routes) with { Route = route.Id }
					: PlaceOf(work, EditorTab.Inputs) with { Route = null, Group = found.Group.Id, Origin = line.Origin });
			}

			return null;
		}), "controls");
	}

	/// <summary>Asks for the rest of a new route with the selected input or output.</summary>
	private void AddRouteWith(object control) => _Asker.Open(PickerRoutes.AddWith(_Work!, control), "controls");

	/// <summary>The button for this is only where the computed inputs are listed.</summary>
	private void AddComputed()
	{
		var work = _Work!;
		_Asker.Open(PickerCustom.AddInput(work, id => GoToComputed(work, id)), "controls");
	}

	private void GoToComputed(Workspace work, string id) => _ = GoAsync(PlaceOf(work, EditorTab.Inputs) with { Route = null, Group = ComputedInputs.Group, Origin = ComputedInputs.Origin(id) });

	private void AddState()
	{
		var work = _Work!;
		_Cards.Close();
		_Asker.Open(PickerStates.New(work, _Start, id => _ = GoAsync(PickerStates.PlaceOf(work, id)), place => _ = GoAsync(place)), "controls");
	}

	private Task RefreshDevicesAsync()
	{
		Show(EditorTab.Devices);
		return DevicesView.Of(_Work!).LoadAsync(_Host!);
	}

	private void OpenSearch()
	{
		KeepFocus();
		_Cards.Close();
		if (_Work is not { } work)
		{
			(_Search, _SearchHere) = ([..ProfileItems(), ..QuitItems()], null);
			StateHasChanged();
			return;
		}

		// What the page has a button for goes by that.
		var page = PageActions.Of(Js, _Modes);
		page.AddRange(_Advanced.Hidden.Select(hidden => new SearchItem(SearchGroup.Actions, hidden.Field.Action ?? ActionNames.Edit(hidden.Field.Label), hidden.About)
		{
			IsHere = true, Also = hidden.Field.Label, Run = () => ShowAdvancedAsync(hidden.Field.Id),
		}));
		var known = page.Select(static item => item.Title).ToHashSet();
		SearchItem[] actions = [..page, ..Actions().Where(item => known.Add(item.Title))];
		_Search = [..actions.Where(static item => item.IsHere), ..SearchItems.Of(work), ..SearchItems.Connected(work, PlaceOf(work, EditorTab.Devices)), ..ProfileItems(), ..actions.Where(static item => !item.IsHere)];
		_SearchHere = PlaceText.Describe(work, PlaceOf(work, _Tab)) is var (title, mode) ? $"{title}, {mode}" : null;
		StateHasChanged();
		_ = AddLaterAsync(work, ++_Searches);
	}

	// Which search is open. What is found for it later only belongs into that one.
	private int _Searches;

	/// <summary>What the app has to be asked for: the versions, and the devices that are connected.</summary>
	private async Task AddLaterAsync(Workspace work, int search)
	{
		var devices = DevicesView.Of(work);
		var isKnown = devices.Report.List is not null;
		await AddVersionsAsync(work, _Search!);
		if (isKnown)
		{
			return;
		}

		// The list may follow the answer as an event.
		await devices.LoadAsync(_Host!);
		for (var tries = 0; tries < 50 && devices.Report is { List: null, IsReading: true }; tries++)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(100), Clock);
		}

		if (_Search is { } shown && search == _Searches && ReferenceEquals(work, _Work))
		{
			_Search = [..shown, ..SearchItems.Connected(work, PlaceOf(work, EditorTab.Devices))];
			StateHasChanged();
		}
	}

	/// <summary>The list of versions is only there once the Profile tab was shown, or this has asked for it.</summary>
	private async Task AddVersionsAsync(Workspace work, IReadOnlyCollection<SearchItem> shown)
	{
		var view = VersionsView.Of(work);
		view.Branches = OpenProfile?.Branches ?? [];
		await view.LoadAsync(_Host!, IsRunning, _VersionStamp);

		// It may have been closed, or opened again, meanwhile.
		if (ReferenceEquals(_Search, shown))
		{
			_Search = [..shown, ..VersionItems(work, view)];
			StateHasChanged();
		}
	}

	private static IEnumerable<SearchItem> VersionItems(Workspace work, VersionsView view)
	{
		var place = new Place { Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Profile };
		foreach (var version in view.All)
		{
			if (version.Name is { } name)
			{
				yield return new(SearchGroup.Profiles, name, $"version, {version.Time(DateTime.Now)}") { Also = version.Note, Place = place with { Version = version.Id } };
			}
		}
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
			// First the search has to be gone and the focus back where it was, because a picker opens over that.
			await Task.Yield();
			await run();
		}
	}

	private IEnumerable<SearchItem> QuitItems() => QuitText is { } quit ? [Do(quit, string.Empty, QuitAsync)] : [];

	private IEnumerable<SearchItem> ProfileItems()
	{
		foreach (var profile in _Profiles!.Value)
		{
			var shown = profile.Id == _Work?.ProfileId ? _Work : null;
			yield return new(SearchGroup.Profiles, profile.Name, shown is not null ? "open" : StartText.Shown(profile) ?? string.Empty)
			{
				Place = shown is not null ? PlaceOf(shown, _Tab) : new() { Profile = profile.Id, Tab = _Tab },
			};
		}

		foreach (var file in _Unreadable)
		{
			yield return new(SearchGroup.Profiles, file.Name, UnreadableText.Word(file)) { Also = file.File, Place = new() { Profile = file.Id } };
		}

		if (OpenProfile is { Branches: { Length: > 1 } branches } open)
		{
			foreach (var branch in branches)
			{
				yield return new(SearchGroup.Profiles, branch.Name, branch.Id == _Work!.Branch ? "branch, open" : "branch")
				{
					Of = new CardSubject.Branch(branch, branch.Id == open.Open, branch.Id == _Work.Branch),
					Run = () => OpenBranchAsync(branch.Id),
				};
			}
		}
	}

	private void ShowInProfile(string field)
	{
		Show(EditorTab.Profile);
		_FocusNext = () => ModeDom.ArriveAt(Js, field);
	}

	private static SearchItem Do(string title, string detail, Delegate action, string? keys = null) => new(SearchGroup.Actions, title, detail)
	{
		Also = $"{title} {detail}",
		Keys = keys,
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

	/// <summary>Types a name for the selected input, output or state in its row. Null if none is selected.</summary>
	private SearchItem? RenameSelected()
	{
		var work = _Work!;
		return _Tab is EditorTab.Inputs or EditorTab.Outputs && SelectedControl(work, _Tab == EditorTab.Outputs) is { } line
			? Do($"Rename {(_Tab == EditorTab.Outputs ? "output" : "input")}…", line.End.Origin, ControlsView.Of(work).AskName, "F2") with { IsHere = true, Disabled = line.End.Rename is null ? "it has a fixed name" : null }
			: null;
	}

	/// <summary>Goes to the name of the selected macro in the mode where it is set. Null if that is this mode, or if it is no macro.</summary>
	private SearchItem? RenameElsewhere()
	{
		var work = _Work!;
		return _Tab == EditorTab.Routes && work.Route is MacroRouteDto macro && ModeRoutes.NameElsewhere(work) is { } step
			? Do(ActionNames.Rename(macro), $"in {ModeTree.Name(work.Layers, macro.Layer)}", () => GoToCardAsync(step.Place, step.Field), "F2") with { IsHere = true }
			: null;
	}

	/// <summary>
	/// What has no button on this tab but works from here: what can be done with the selected line itself, and what
	/// another tab has a button for. Everything else comes from the page, see <see cref="PageActions"/>.
	/// </summary>
	private IEnumerable<SearchItem> Actions()
	{
		var work = _Work!;
		if (_Tab == EditorTab.Profile && work.Document is { Devices.Count: > 0 } withDevices)
		{
			// The pictures are under every other tab, where the pane has these as buttons.
			yield return Do("Edit zones on device pictures", string.Empty, () =>
			{
				Show(EditorTab.Devices);
				var pictures = PicturesView.Of(work);
				pictures.Reveal(pictures.Device ?? withDevices.Devices.Keys.First(), edits: true);
			});
		}
		var isList = _Tab is EditorTab.Inputs or EditorTab.Outputs;
		var line = isList ? SelectedControl(work, _Tab == EditorTab.Outputs) : null;
		if ((RenameElsewhere() ?? RenameSelected()) is { Disabled: null } rename)
		{
			yield return rename;
		}

		if (isList && work.Route is { } shown)
		{
			var mode = PlaceOf(work, EditorTab.Routes);
			yield return new(SearchGroup.Actions, $"Go to route {new RouteText(work.Document).Name(shown)}", $"in {ModeTree.Name(work.Layer)}") { Place = mode, Also = "Go to route", Keys = "Enter", IsHere = true };
		}
		else if (line?.Control is { } control and not ValueOutputDto && OutsideInputs.WhyNotInput(work, control) is null)
		{
			yield return Do($"Add route with this {(_Tab == EditorTab.Outputs ? "output" : "input")}…", line.End.Full, () => _Asker.Open(PickerRoutes.AddWith(work, control), "controls"), "Enter") with { IsHere = true };
		}

		if (_Tab == EditorTab.Inputs && line?.Control is AxisSourceDto axis && OutsideInputs.WhyNotInput(work, axis) is null)
		{
			yield return Do(PickerRoutes.MergeText, line.End.Full, () => _Asker.Open(PickerRoutes.Merge(work, axis), "controls")) with { IsHere = true };
			if (RouteKinds.WhyNot(axis, RouteKind.Split) is null)
			{
				yield return Do(PickerRoutes.SplitText, line.End.Full, () => _Asker.Open(PickerRoutes.Split(work, axis), "controls")) with { IsHere = true };
			}
		}

		foreach (var end in Ends(work, line))
		{
			if (CardSubject.OfDevice(end) is { } device && CardFacts.Of(work, device) is [{ Go.Place: var place, Name: var name }, ..])
			{
				yield return new(SearchGroup.Actions, $"Go to device {name}") { Place = place, IsHere = true };
			}
		}

		foreach (var ofModifier in ModifierActions(work))
		{
			yield return ofModifier;
		}

		if (_Modes.IsHidden && !_ShowSettings)
		{
			yield return Do("Show modes", "at the left, with their setup", ShowModes);
		}

		foreach (var ofMacro in MacroActions(work))
		{
			yield return ofMacro;
		}

		foreach (var ofAxis in AxisActions(work))
		{
			yield return ofAxis;
		}

		yield return Do("Add route…", $"to {ModeTree.Name(work.Layer)}", AddRoute, "Insert");
		if (_Tab is not (EditorTab.Devices or EditorTab.Outputs) && RouteEverything.WhyNot(work.Document) is null)
		{
			// Those two tabs have buttons for it.
			yield return Do(PickerRoutes.EverythingText, "of a device to a virtual stick", () => _Everything.Open(null, null, "routes-list"));
		}

		yield return Do(Shows(OverPage.Settings) ? "Close the settings" : "Settings", "of SharpSticks, for all profiles: which profile goes first", Shows(OverPage.Settings) ? CloseSettings : ShowSettings);
		yield return Do("Choose a button that goes back to the previous mode…", "with each press", () => _Asker.Open(PickerModes.Back(work, null), "controls"));
		if (_Tab != EditorTab.Profile)
		{
			// On that tab the fields themselves are found.
			yield return Do("Choose the mode that the profile starts in…", "or let it start in the one used last", () => ShowInProfile(StartMode.StartsInId));
			yield return Do("Choose what pauses the profile…", "a button or a state, for as long as it is on", () => ShowInProfile(StartMode.PausedId));
		}

		yield return Do("Print…", "a cheat sheet: the pictures of the devices and a list for each mode, also as a PDF", ShowPrint);
		yield return Do("Show the log", "what SharpSticks and the running profile have said", ShowLog);
		if (_Automation is not null)
		{
			yield return Do("Settings: while no profile’s program runs", "the profile that runs then", () =>
			{
				ShowSettings();
				_FocusNext = () => ModeDom.ArriveAt(Js, "settings-fallback");
			});
		}

		yield return Do("Settings: sound", "when two profiles want to run and one has to be chosen", () => ShowSettingsAt("settings-order"));
		if (_App.Settings.Current is { StartsAtLogin: not null })
		{
			yield return Do("Settings: start at login", "whether SharpSticks starts with this PC", () => ShowSettingsAt("settings-login"));
		}

		yield return Do("Settings: versions to keep", "how many stay on each branch", () => ShowSettingsAt("settings-versions"));
		yield return Do("Settings: folders with packages", "for extensions on this PC, and whether to look for newer ones on nuget.org", () => ShowSettingsAt("settings-folders"));
		yield return Do("Settings: suggested extensions", "whether the editor says which ones fit your devices and games", () => ShowSettingsAt("settings-suggestions"));
		if (_App.Settings.NewKeyAtStart is not null)
		{
			yield return Do("Settings: address of the editor", "the key in it, for bookmarks and the installed editor", () => ShowSettingsAt("settings-address"));
		}

		yield return Do("Settings: open code with", "which program opens your own extensions, such as Rider or VS Code", () => ShowSettingsAt("settings-code"));
		yield return Do("Settings: programs of versions", "which there are, how many to keep, and the space they use", () => ShowSettingsAt("settings-programs"));
		yield return Do("Settings: formulas", "how the editor writes them: with and, or, not, or with signs", () => ShowSettingsAt("settings-formula"));
		foreach (var ofDefaults in DefaultsActions(work))
		{
			yield return ofDefaults;
		}

		yield return Do("New computed input…", "worked out from other inputs, such as an axis that stays where it is", AddComputed);

		yield return Do("Add state…", "something that is true or false: first you choose what makes it true", AddState, "Insert");
		yield return Do("Add axis zone…", "a state that is true while an axis is inside a zone", () => _Asker.Open(PickerStates.AddZone(work, GoToState), "controls"));
		if (PickerStates.HasValues(work))
		{
			yield return Do("Add value zone…", "a state that is true while a number is between two others", () => _Asker.Open(PickerStates.AddValueZone(work, GoToState), "controls"));
		}

		yield return Do("Add program", "a state that is true while a program runs, or while it is in front", () => GoAsync(PickerStates.PlaceOf(work, PickerStates.AddProgram(work))));
		yield return Do("Add button…", "a state that a button switches, or that is true while it is held", () => _Asker.Open(PickerStates.AddButton(work, GoToState), "controls"));

		if (PickerCustom.CanAddState(work))
		{
			yield return Do("Add state from extension…", "a state that an extension works out", () => _Asker.Open(PickerCustom.AddState(work, GoToState), "controls"));
		}

		foreach (var (group, name, _) in ReportedThings.Names(work))
		{
			yield return Do($"Show all of {name}", "everything it reports, with the values of now", () => GoAsync(ReportedThings.PlaceOf(work, group))) with { About = name };
		}

		if (_Tab != EditorTab.Profile && PickerCustom.CanCreate(work))
		{
			yield return Do("Add extension…", string.Empty, () =>
			{
				Show(EditorTab.Profile);
				_Asker.Open(ExtensionPages.Add(work), "pf-extensions");
			});
		}

		if (work.Code?.Extensions is { IsUnavailable: false })
		{
			yield return Do("Show extensions", "in this profile, for all profiles, and others on this PC", () =>
			{
				Show(EditorTab.Profile);
				_FocusNext = () => ModeDom.Focus(Js, "pf-extensions");
			});
		}

		yield return Do("Save a version…", $"of {work.Document.Name}", AskForVersion);
		yield return Do(ProfilePicker.ImportTitle, string.Empty, () => _Picker!.ShowImport());
		yield return Do(ProfilePicker.FromProgramTitle, "a file that an extension reads", () => _Picker!.ShowPrograms());
		if (NotImported.In(work.Document).Length is > 0 and var left)
		{
			yield return Do("Show what was not imported", NotImportedEdits.Count(left), ShowNotImported);
		}

		if (_Tab != EditorTab.Profile)
		{
			// There, the page has them itself.
			foreach (var companion in CompanionEdits.All(work))
			{
				yield return Do(companion.Text, companion.On is null ? "off, a switch in the Profile tab" : "on, a switch in the Profile tab", () =>
				{
					Show(EditorTab.Profile);
					_FocusNext = () => ModeDom.Focus(Js, companion.Id);
				});
			}
		}

		yield return Do("Export profile…", $"{work.Document.Name} as a file, with its devices", () => ExportProfileAsync(work.Document));
		yield return Do("Export as C#…", $"{work.Document.Name}", () => ExportScriptAsync(work.Document));
		yield return Do("Start a new branch from now…", $"of {work.Document.Name}", () => _Branches?.AskNew());
		var here = BranchName(OpenProfile, work.Branch);
		foreach (var branch in (OpenProfile?.Branches).OrEmpty().Where(branch => branch.Id != work.Branch))
		{
			yield return Do($"Switch to branch “{branch.Name}”", "shows it in this window", () => OpenBranchAsync(branch.Id));
			yield return Do($"Merge changes from branch “{branch.Name}”…", $"into “{here}”", () => ShowMerge(branch.Id));
			if (branch.Id == BranchList.MainId)
			{
				yield return Do($"Merge this branch into “{branch.Name}”…", $"from “{here}”", () => MergeIntoAsync(branch.Id));
			}
		}

		if (_Tab == EditorTab.Profile && VersionsView.Of(work) is { Selected: { } version } versions)
		{
			// The field has too many choices for the search to list them all.
			if (versions.BeforeSelected is not null)
			{
				yield return Do(versions.ComparesWithPrevious ? "Compare this version with now" : "Compare this version with the previous one", version.Label(DateTime.Now), versions.SwitchCompare, "C") with { IsHere = true };
			}
		}

		if (!DevicesView.Of(work).Report.IsUnavailable)
		{
			yield return Do("Refresh devices", string.Empty, RefreshDevicesAsync);
		}

		foreach (var quit in QuitItems())
		{
			yield return quit;
		}

		foreach (var problem in work.Problems)
		{
			if (PlaceText.Of(work, problem) is not null)
			{
				yield return Do($"Go to problem: {ProblemText.Message(work, problem)}", string.Empty, () => GoToAsync(problem));
			}
		}

		void GoToState(string id) => _ = GoAsync(PickerStates.PlaceOf(work, id));
	}

	// With the live ones, because the list has controls too that only the device knows.
	private ControlLine? SelectedControl(Workspace work, bool isOutput)
	{
		var view = ControlsView.Of(work);
		var place = isOutput ? view.Outputs : view.Inputs;
		return place.Origin is null ? null : (isOutput ? ControlsModel.Outputs(work) : ReportedThings.WithInputs(work, _Live?.Controls))
			.FirstOrDefault(group => group.Id == place.Group)?.Listed.FirstOrDefault(line => line.Is(place.Origin));
	}

	/// <summary>The selected control, and what the selected route reads and sends.</summary>
	private static IEnumerable<Endpoint> Ends(Workspace work, ControlLine? line)
	{
		if (line is not null)
		{
			yield return line.End;
		}

		if (work.Route is { } route)
		{
			var text = new RouteText(work.Document);
			foreach (var end in text.Line(route).Input.Links.Concat(text.Outputs(route).SelectMany(static end => end.Links)))
			{
				yield return end;
			}
		}
	}

	/// <summary>What the search can make with the text as its name.</summary>
	private IEnumerable<SearchItem> NewItems(string name)
	{
		var quoted = name.Length > 0 ? $" “{name}”" : string.Empty;
		var profile = new SearchItem(SearchGroup.Profiles, $"New profile{quoted}", _Work is null ? "empty" : "empty, with your devices") { IsNew = true, Run = () => _Picker!.NewProfileAsync(name) };
		if (_Work is not { } work)
		{
			yield return profile;
			yield break;
		}

		yield return NewControl(SearchGroup.Outputs, "output", EditorTab.Outputs);
		yield return NewControl(SearchGroup.Inputs, "input", EditorTab.Inputs);
		yield return new(SearchGroup.Modes, $"New mode{quoted}") { IsNew = true, Run = () => AddModeAsync(name) };
		if (work.Route is { } route && ProfileIds.Comparer.Equals(route.Layer, work.Layer.Id) && RouteModifier.Has(route)
		    && RouteModifier.Curve(work.Document, RouteModifier.Get(route)) is not null)
		{
			yield return new(SearchGroup.Modifiers, $"New curve{quoted}", "for the selected route")
			{
				IsNew = true,
				Run = () =>
				{
					AddCurve(route.Id, name);
					return Task.CompletedTask;
				},
			};
		}

		yield return profile;
		yield return new(SearchGroup.Routes, "New route", $"in {ModeTree.Name(work.Layer)}")
		{
			IsNew = true,
			Run = () =>
			{
				AddRoute();
				return Task.CompletedTask;
			},
		};

		// Every control of a device is in the lists already, so a new one is one that gets a name.
		SearchItem NewControl(SearchGroup group, string what, EditorTab tab) => new(group, $"New {what}{quoted}")
		{
			IsNew = true,
			Run = () =>
			{
				_Asker.Open(PickerControls.NewControl(_Work!, tab == EditorTab.Outputs, name, (device, origin) =>
					_ = GoAsync(PlaceOf(_Work!, tab) with { Route = null, Group = device, Origin = origin })), "controls");
				return Task.CompletedTask;
			},
		};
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
		var curve = new CurveDto { Name = SharedModifiers.FreeName(_Work.Document, name.Length > 0 ? name : "New curve") };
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

		var document = _Work!.Document;
		if (ProblemField.IsPrecision(problem) is { } isPrecision)
		{
			PaneSelection.Of(_Work).ShowsPrecision = isPrecision;
		}

		var route = document.Routes.OrEmpty().FirstOrDefault(route => route.Id == place.Route);
		await GoToFieldAsync(place, ProblemField.Of(document, problem, place.Mode, route, _Work.Kinds), marks: true, arrived: () =>
		{
			if (CustomSteps.Of(_Work!.Document, problem) is { } step)
			{
				_Work.SelectStep(step);
			}
		});
	}
}

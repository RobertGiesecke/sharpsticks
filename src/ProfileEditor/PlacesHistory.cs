using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>A visited place.</summary>
/// <param name="Number">Counts the entries of the browser's history, so the difference of two is what history.go takes.</param>
/// <param name="Title">What it was called when it was visited, for places in a profile that isn't open.</param>
public sealed record PlaceEntry(int Number, Place Place, string Title);

[JsonSerializable(typeof(PlaceEntry))]
[JsonSerializable(typeof(List<PlaceEntry>))]
internal sealed partial class PlacesJson : JsonSerializerContext;

/// <summary>
/// The visited places. Each is one entry of the browser's own history, which keeps the place in the
/// entry's state, and also in the address, see <see cref="PlaceUrl"/>. The browser doesn't let a page read its
/// history, so the list for the menu is kept here too, and in the tab's storage for a reload.
/// </summary>
public sealed class PlacesHistory : IDisposable
{
	private const string StorageKey = "sharpsticks.places";
	private const int MaxEntries = 50;

	// As in the prototype: selecting on within this time changes the entry instead of adding one.
	private const long SameVisitMs = 1000;

	// A held arrow key in the mode tree. Clicks on two modes are further apart.
	private const long HeldKeyMs = 300;

	// Browsers ignore pages that change the history all the time, so changed entries are written after a pause.
	private const int WriteDelayMs = 300;

	private readonly NavigationManager _Navigation;
	private readonly IJSInProcessRuntime _Js;
	private readonly TimeProvider _Clock;
	private readonly List<PlaceEntry> _Entries = [];
	private int _At = -1;
	// Null after a visit that the next one must not change.
	private long? _ChangedAt;
	private CancellationTokenSource? _Write;

	public PlacesHistory(NavigationManager navigation, IJSRuntime js, TimeProvider clock)
	{
		_Navigation = navigation;
		_Js = (IJSInProcessRuntime)js;
		_Clock = clock;
		Restore();
		_Navigation.LocationChanged += OnLocationChanged;
	}

	/// <summary>Oldest first.</summary>
	public IReadOnlyList<PlaceEntry> Entries => _Entries;

	/// <summary>Null before the first place is known.</summary>
	public PlaceEntry? Current => _At < 0 ? null : _Entries[_At];

	/// <summary>The browser went to another entry, which is now <see cref="Current"/>. With the number of the entry before.</summary>
	public event Action<int>? Arrived;

	/// <summary>The address was changed by hand or by a link of the app. The browser has made an entry for it that is none of ours yet.</summary>
	public event Action? AddressChanged;

	/// <summary>The page shows this now.</summary>
	/// <param name="isExplicit">The user asked to go there, so it gets an entry of its own.</param>
	/// <param name="replace">It is what is left of the current entry's place.</param>
	/// <returns>Whether the entries have changed.</returns>
	public bool Track(Place place, string title, bool isExplicit = false, bool replace = false)
	{
		if (Current is not { } current)
		{
			_Entries.Add(new(0, place, title));
			_At = 0;
			Write(_Entries[0], add: false);
			return true;
		}

		if (current.Place.IsSame(place))
		{
			if (current.Place.Branch != place.Branch)
			{
				// Only for the address.
				_Entries[_At] = current with { Place = place, Title = title };
				_ = WriteLaterAsync();
			}

			return false;
		}

		var now = _Clock.GetTimestamp();
		var elapsed = _ChangedAt is { } before ? (long)_Clock.GetElapsedTime(before, now).TotalMilliseconds : long.MaxValue;
		_ChangedAt = isExplicit ? null : now;
		if (replace || !isExplicit && IsSameVisit(current.Place, place, elapsed))
		{
			_Entries[_At] = current with { Place = place, Title = title };
			_ = WriteLaterAsync();
			return true;
		}

		WriteNow();
		_Entries.RemoveRange(_At + 1, _Entries.Count - _At - 1);
		_Entries.Add(new(current.Number + 1, place, title));
		if (_Entries.Count > MaxEntries)
		{
			_Entries.RemoveAt(0);
		}

		_At = _Entries.Count - 1;
		Write(_Entries[_At], add: true);
		return true;
	}

	private static bool IsSameVisit(Place last, Place next, long elapsed) => last.IsSameList(next)
		? last.IsBlankFor(next) || elapsed < SameVisitMs
		: last.Tab == next.Tab && last.Profile == next.Profile && elapsed < HeldKeyMs;

	/// <summary>Moves the browser to an entry. <see cref="Arrived"/> follows.</summary>
	public void Go(PlaceEntry entry)
	{
		if (Current is { } current && entry.Number != current.Number)
		{
			WriteNow();
			_Js.InvokeVoid("history.go", entry.Number - current.Number);
		}
	}

	private void Restore()
	{
		// Without a state the page was opened anew, so a stored list belongs to entries that this one can't reach.
		if (ReadState() is not { } current)
		{
			return;
		}

		if (_Js.Invoke<string?>("sessionStorage.getItem", StorageKey) is { } stored)
		{
			try
			{
				_Entries.AddRange(JsonSerializer.Deserialize(stored, PlacesJson.Default.ListPlaceEntry) ?? []);
			}
			catch (JsonException)
			{
				// Written by another version of the page.
			}
		}

		Enter(current);
	}

	private void Enter(PlaceEntry entry)
	{
		_At = _Entries.FindIndex(known => known.Number == entry.Number);
		if (_At < 0)
		{
			// Too old for the list, but the browser still knows it.
			_At = _Entries.Count(known => known.Number < entry.Number);
			_Entries.Insert(_At, entry);
		}
	}

	private void OnLocationChanged(object? sender, LocationChangedEventArgs args)
	{
		// The entry the browser is at now. The event may be about an earlier one if several came in a row.
		if (ReadState() is not { } entry)
		{
			AddressChanged?.Invoke();
			return;
		}

		if (Current is { } current && entry.Number != current.Number)
		{
			_ChangedAt = null;
			Enter(entry);
			Arrived?.Invoke(current.Number);
		}
	}

	/// <summary>Gives the browser's entry, which has no place yet, the one that is shown.</summary>
	public void Adopt()
	{
		if (Current is { } current)
		{
			_Entries.RemoveRange(_At + 1, _Entries.Count - _At - 1);
			_Entries.Add(current with { Number = current.Number + 1 });
			_At++;
			Write(_Entries[_At], add: false);
		}
	}

	private PlaceEntry? ReadState()
	{
		// Blazor wraps the state it is given.
		var state = _Js.GetValue<JsonElement>("history.state");
		if (state.ValueKind != JsonValueKind.Object || !state.TryGetProperty("userState", out var own) || own.ValueKind != JsonValueKind.String)
		{
			return null;
		}

		try
		{
			return JsonSerializer.Deserialize(own.GetString()!, PlacesJson.Default.PlaceEntry);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	private void Write(PlaceEntry entry, bool add)
	{
		// Not from NavigationManager.Uri, which still has the token the page was opened with.
		_Navigation.NavigateTo($"{_Navigation.BaseUri}#{PlaceUrl.Of(entry.Place)}", new NavigationOptions
		{
			ReplaceHistoryEntry = !add,
			HistoryEntryState = JsonSerializer.Serialize(entry, PlacesJson.Default.PlaceEntry),
		});
		_Js.InvokeVoid("sessionStorage.setItem", StorageKey, JsonSerializer.Serialize(_Entries, PlacesJson.Default.ListPlaceEntry));
	}

	private async Task WriteLaterAsync()
	{
		_Write?.Cancel();
		var write = _Write = new();
		await Task.Delay(TimeSpan.FromMilliseconds(WriteDelayMs), _Clock, write.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
		if (!write.IsCancellationRequested)
		{
			WriteNow();
		}
	}

	private void WriteNow()
	{
		if (_Write is not null)
		{
			_Write.Cancel();
			_Write = null;
			Write(_Entries[_At], add: false);
		}
	}

	public void Dispose()
	{
		_Navigation.LocationChanged -= OnLocationChanged;
		_Write?.Cancel();
	}
}

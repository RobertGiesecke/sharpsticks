using System.Collections.Immutable;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>A field below "Advanced".</summary>
/// <param name="Id">The id of its element. A problem, the search or Undo leads there.</param>
/// <param name="Label">What it is called.</param>
public sealed record AdvancedField(string Id, string Label)
{
	/// <summary>Its value in words, if it isn't the usual one and does something now, such as "0.8". Null otherwise.</summary>
	public string? Changed { get; init; }

	/// <summary>What the search calls it. Not set: "Edit" with its label.</summary>
	public string? Action { get; init; }

	/// <summary>The ids of other elements that belong to it.</summary>
	public ImmutableArray<string> Also { get; init; } = [];

	/// <summary>An id that begins with this one is another field, such as the same one of a blend inside of this.</summary>
	public bool IsExact { get; init; }

	/// <summary>Whether an element is this field, or inside of it: those of a list, or of a form in a form, begin with its id.</summary>
	public bool Has(string elementId) =>
		elementId == Id || Also.Contains(elementId) || !IsExact && elementId.StartsWith(Id, StringComparison.Ordinal) && elementId[Id.Length] == '-';

	/// <summary>"Share when pulled 0.8", and "Fade time 200 ms" for "Fade time, ms": the unit is behind the number.</summary>
	public string Say()
	{
		foreach (var unit in _Units)
		{
			if (Label.EndsWith($", {unit}", StringComparison.Ordinal))
			{
				return $"{Label[..^(unit.Length + 2)]} {Changed}{(Changed?.EndsWith($" {unit}", StringComparison.Ordinal) == true ? null : $" {unit}")}";
			}
		}

		return $"{Label} {Changed}";
	}

	private static readonly string[] _Units = ["ms", "per second", "counts"];
}

/// <summary>
/// Which of the parts called "Advanced" are open (<see cref="AdvancedSettings"/>): those that the user has opened, by the class
/// whose settings they have and for good, and the one with a field that something has led to, until another place is shown.
/// </summary>
public sealed class AdvancedSections(IJSRuntime js)
{
	// The names of the classes with a space between them, which no name can have.
	private const string StorageKey = "sharpsticks.advanced";

	private readonly List<AdvancedSettings> _Shown = [];
	private HashSet<string>? _Open;
	private ImmutableArray<string> _Fields = [];
	private Place? _At;

	/// <summary>One was opened or closed.</summary>
	public event Action? Changed;

	private HashSet<string> Open => _Open ??= [..((js as IJSInProcessRuntime)?.Invoke<string?>("localStorage.getItem", StorageKey) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

	/// <summary>Whether the user has opened it.</summary>
	/// <param name="type">The class.</param>
	public bool IsOpen(string type) => Open.Contains(type);

	/// <summary>Whether something has led to one of these fields.</summary>
	public bool LeadsTo(ImmutableArray<AdvancedField> fields) => _Fields.Any(field => fields.Any(other => other.Has(field)));

	/// <summary>The user opens or closes it. That counts for all with the same class, and is kept in the browser.</summary>
	public void Set(string type, bool isOpen)
	{
		_Fields = [];
		if (isOpen ? Open.Add(type) : Open.Remove(type))
		{
			(js as IJSInProcessRuntime)?.InvokeVoid("localStorage.setItem", StorageKey, string.Join(' ', Open.Order(StringComparer.Ordinal)));
		}

		Changed?.Invoke();
	}

	/// <summary>Shows a field for now, if it is one of these.</summary>
	/// <param name="elementId">Its id. The place that has it is shown already.</param>
	public void LeadTo(string elementId) => LeadTo([elementId]);

	/// <summary>The same for several at once, such as all that a line of a comparison lists.</summary>
	public void LeadTo(ImmutableArray<string> elementIds)
	{
		(_Fields, _At) = (elementIds, null);
		Changed?.Invoke();
	}

	/// <summary>The page shows this now. At another place than the one that was led to, that is over.</summary>
	public void Arrive(Place here)
	{
		if (_Fields.IsEmpty)
		{
			return;
		}

		_At ??= here;
		if (!_At.IsSame(here))
		{
			_Fields = [];
			Changed?.Invoke();
		}
	}

	internal void Add(AdvancedSettings section) => _Shown.Add(section);
	internal void Remove(AdvancedSettings section) => _Shown.Remove(section);

	/// <summary>The fields that aren't in the page now, for the search, and what they belong to.</summary>
	public IEnumerable<(AdvancedField Field, string About)> Hidden =>
		_Shown.Where(static section => !section.IsShown && !section.ReadOnly).SelectMany(static section => section.Fields.Select(shown => (shown, section.About ?? string.Empty)));
}
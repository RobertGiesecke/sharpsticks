using System.Collections.Immutable;
using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>A part of a group of inputs on a device picture that looks different while the pointer is on it. Only that part is drawn again then.</summary>
public abstract class PointedPart : LivePart, IDisposable
{
	private PointedZone? _Followed;

	/// <summary>Says which part the pointer is on. Null where that isn't shown.</summary>
	[Parameter] public PointedZone? Pointed { get; set; }

	/// <summary>The zone of the part, see <see cref="PictureZoneView.Id"/>.</summary>
	[Parameter] public string ZoneId { get; set; } = string.Empty;

	/// <summary>More zones of the same part, with which it shares a line.</summary>
	[Parameter] public ImmutableArray<string> OtherZones { get; set; } = [];

	/// <summary>Its key in the group.</summary>
	protected abstract string PartKey { get; }

	/// <summary>The pointer is on the part, in its zone or in the label.</summary>
	protected bool IsPointed { get; private set; }

	private bool IsPointedNow => Pointed is { } pointed && (pointed.IsOn(ZoneId, PartKey) || OtherZones.Any(zone => pointed.IsOn(zone, PartKey)));

	protected override void OnParametersSet()
	{
		if (Pointed != _Followed)
		{
			_Followed?.Changed -= Follow;
			_Followed = Pointed;
			_Followed?.Changed += Follow;
		}

		IsPointed = IsPointedNow;
		base.OnParametersSet();
	}

	private void Follow()
	{
		if (IsPointed != IsPointedNow)
		{
			IsPointed = !IsPointed;
			StateHasChanged();
		}
	}

	void IDisposable.Dispose()
	{
		_Followed?.Changed -= Follow;
		Dispose();
	}
}
using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Where the page takes an axis to rest: the bars of the inputs and the zones on pictures start from there.</summary>
public sealed class AxisRestTests
{
	private static double Rest(Axis axis, NeutralKind? seen, NeutralKind? set = null)
	{
		var document = new ProfileDocument
		{
			FormatVersion = 1, Id = "p", Name = "P",
			Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("a", new()),
		};
		if (set is { } kind)
		{
			document = DevicesEdits.SetNeutral(document, "a", axis, new() { Kind = kind });
		}

		return DetailsInput.Rest(document, new DeviceAxisSourceDto { Device = "a", Axis = axis }, null, seen);
	}

	[Theory]
	[InlineData(NeutralKind.Min, -1.0)]
	[InlineData(NeutralKind.Max, 1.0)]
	public void WithoutARange_ItIsTheEndWhereTheAxisWasAtFirst(NeutralKind seen, double expected)
	{
		Assert.Equal(expected, Rest(Axis.Rx, seen));
		Assert.Equal(expected, Rest(Axis.Slider1, seen));
	}

	[Theory]
	[InlineData(Axis.Rx, 0.0)]
	[InlineData(Axis.Slider1, -1.0)]
	[InlineData(Axis.Slider2, -1.0)]
	public void ASliderThatWasInTheMiddle_DoesNotRestThere(Axis axis, double expected) => Assert.Equal(expected, Rest(axis, NeutralKind.Center));

	[Fact]
	public void WhatTheProfileSays_Counts()
	{
		Assert.Equal(0.0, Rest(Axis.Rx, NeutralKind.Min, NeutralKind.Center));
		Assert.Equal(0.0, Rest(Axis.Slider1, NeutralKind.Min, NeutralKind.Center));
	}

	[Fact]
	public void AnAxisThatWasSomewhereInBetween_RestsWhereItsKindUsuallyDoes()
	{
		Assert.Equal(0.0, Rest(Axis.Rx, null));
		Assert.Equal(-1.0, Rest(Axis.Slider1, null));
	}
}

using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Zones that lie on each other: the smaller one is above, for the eye and for the pointer.</summary>
public sealed class ZoneStackTests
{
	private static readonly PictureZone Stick = new() { Id = "stick", X = 0.2, Y = 0.1, Width = 0.5, Height = 0.6 };
	private static readonly PictureZone Head = new() { Id = "head", X = 0.3, Y = 0.1, Width = 0.3, Height = 0.3 };
	private static readonly PictureZone Hat = new() { Id = "hat", X = 0.35, Y = 0.15, Width = 0.1, Height = 0.1 };
	private static readonly PictureZone Beside = new() { Id = "beside", X = 0.8, Y = 0.1, Width = 0.05, Height = 0.05 };

	private static string Of(params PictureZone[] zones) => string.Join(' ', zones.Zip(ZoneStack.Of(zones)).OrderByDescending(static zone => zone.First.Width).Select(static zone => $"{zone.First.Id}:{zone.Second.Level}{(zone.Second.HasOthers ? "+" : null)}"));

	[Fact]
	public void TheSmallerOne_IsAbove_WhateverOrderTheyWereMadeIn()
	{
		Assert.Equal("stick:+ head:1+ hat:2 beside:", Of(Stick, Head, Hat, Beside));
		Assert.Equal("stick:+ head:1+ hat:2 beside:", Of(Beside, Hat, Head, Stick));
		Assert.Equal("stick:+ head:1+ hat:2 beside:", Of(Head, Beside, Stick, Hat));
	}

	[Fact]
	public void OfTwoAsLarge_TheLaterOneIsAbove() => Assert.Equal([new(null, true), new(1, false)], ZoneStack.Of([Hat, Hat with { Id = "second", X = 0.4 }]));

	[Fact]
	public void InTheCornerOfARoundOne_ItLiesOnNothing()
	{
		var corner = Beside with { X = Stick.X, Y = Stick.Y };
		Assert.Equal("stick:+ beside:1", Of(Stick, corner));
		Assert.Equal("stick: beside:", Of(Stick with { Shape = PictureZoneShape.Ellipse }, corner));
	}

	[Fact]
	public void AboveOne_AreTheSmallerOnes_AndLaterOnesOfItsSize()
	{
		var second = Hat with { Id = "second" };
		Assert.Equal(["second", "beside"], ZoneStack.Above([Hat, Beside, Stick, second], 0).Select(static zone => zone.Id));
		Assert.Empty(ZoneStack.Above([Hat, Beside, Stick], 1));
	}

	[Fact]
	public void ZonesBesideEachOther_StayAsTheyAre() => Assert.All(ZoneStack.Of([Hat, Beside]), static zone => Assert.Equal(default, zone));
}

using System.Text;
using SharpSticks.Profiles;

namespace Globals.Extensions.Tests;

public sealed class ButtonListTests
{
	private static ProfileImportResult Import(string text) =>
		new ButtonList().Import(new() { FileName = "Flying.buttons", Content = Encoding.UTF8.GetBytes(text) });

	[Fact]
	public void EachLineIsARoute()
	{
		var result = Import("1 = 5\n3 = 10\n");

		Assert.Null(result.Problem);
		var profile = ProfileJson.Parse(Encoding.UTF8.GetString(result.Profile.Span));
		Assert.Equal("Flying", profile.Name);
		Assert.Equal([5, 10], profile.Routes!.Value.Cast<ButtonRouteDto>().Select(static route => ((OutputButtonTargetDto)route.Target).Button));
		Assert.Equal("stick", Assert.Single(result.Devices).Alias);
		Assert.Equal("virtualStick", Assert.Single(profile.Origin!.Differences!.Value).Output);
	}

	[Fact]
	public void TheProfileDoesIt()
	{
		using var fakes = new FakeDeviceManager();
		var stick = fakes.AddInputDevice("Stick").AddButtons(3).Build();
		var output = fakes.AddOutputDevice().AddButtons(10).Build();
		var profile = ProfileJson.Parse(Encoding.UTF8.GetString(Import("3 = 10").Profile.Span));
		using var runtime = fakes.BuildProfile(LoadedProfile.FromDocument(profile));

		stick.PressButton(3);
		runtime.ProcessFrame(TimeSpan.FromMilliseconds(10));
		Assert.True(output.GetButtonState(10));
	}

	[Theory]
	[InlineData("")]
	[InlineData("1 = trigger")]
	public void WhatIsNoList_IsRefusedWithASentence(string text) => Assert.EndsWith(".", Import(text).Problem);
}

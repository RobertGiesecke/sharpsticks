using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>The notice about disconnected devices, and what a click on the zone of a hat means.</summary>
public sealed class LostTextTests
{
	[Theory]
	[InlineData(8, "Right stick disconnected. 8 routes wait for it.")]
	[InlineData(1, "Right stick disconnected. 1 route waits for it.")]
	[InlineData(0, "Right stick disconnected. No active route uses it.")]
	public void OneDevice_IsOneShortSentenceAndItsRoutes(int routes, string expected) =>
		Assert.Equal(expected, LostText.Of(["Right stick"], routes));

	[Fact]
	public void SeveralDevices_ShareOneNotice() =>
		Assert.Equal("Left stick, Right stick and Pedals disconnected. 11 routes wait for them.", LostText.Of(["Left stick", "Right stick", "Pedals"], 11));

	[Fact]
	public void TwoDevices_AreJoinedByAnd() =>
		Assert.Equal("Left stick and Pedals disconnected. No active route uses them.", LostText.Of(["Left stick", "Pedals"], 0));

	[Fact]
	public void TheRestIsInTheTooltip()
	{
		Assert.StartsWith("Its buttons are released", LostText.Tip(1));
		Assert.StartsWith("Their buttons are released", LostText.Tip(3));
		Assert.EndsWith("The other devices keep working.", LostText.Tip(3));
	}

	[Fact]
	public void ANotice_KeepsItsTooltip()
	{
		using var notices = new Notices();

		var notice = notices.Show(NoticeKind.Bad, "Pedals disconnected.", "devices/lost", "More about it.", []);

		Assert.Equal("More about it.", notice.Tip);
		Assert.Null(notices.Show(NoticeKind.Bad, "Something failed.").Tip);
	}

	[Fact]
	public void AClickOnAHatsZone_MeansTheDirectionThatIsPushed()
	{
		string[] rows = ["Hat 1 up", "Hat 1 right", "Hat 1 down", "Hat 1 left", "Button 1"];

		Assert.Equal("Hat 1 left", HatRows.LineOf(1, HatDirection.Left, rows));
		Assert.Equal(RouteText.HatName(1, HatDirection.Up), HatRows.LineOf(1, HatDirection.Up, rows));
	}

	[Fact]
	public void AClickOnAHatsZone_MeansTheWholeHat_AtRestAndOnADiagonalWithoutARow()
	{
		string[] rows = ["Hat 1 up", "Hat 1 right", "Hat 1 down", "Hat 1 left"];

		Assert.Null(HatRows.LineOf(1, null, rows));
		Assert.Null(HatRows.LineOf(1, HatDirection.UpRight, rows));
		Assert.Null(HatRows.LineOf(2, HatDirection.Up, rows));
	}
}

using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A mode that blocks everything an input does.</summary>
public sealed class InputBlockTests
{
	private static readonly DeviceAxisSourceDto X = new() { Device = "stick", Axis = InputAbstractions.Axis.X };
	private static readonly DeviceButtonSourceDto Fire = new() { Device = "stick", Button = 1 };

	private const string Layers = """{ "id": "a", "name": "A" }, { "id": "child", "name": "Child", "base": "a" }""";

	private static ProfileDocument Document() => ProfileJson.Parse(Json(
		string.Join(", ", AxisRoute(), AxisRoute("pitch", "main", "y", "y"), AxisRoute("other", "main", "x", "z"), ButtonRoute),
		Layers));

	private static LayerDto Layer(ProfileDocument document, string id) => ModeTree.Find(document.Layers.OrEmpty(), id)!;

	private static string Active(ProfileDocument document, string layer) =>
		string.Join(' ', LayerReport.For(document, Layer(document, layer)).Routes.Where(static status => status.IsActive).Select(static status => status.Route.Id));

	[Fact]
	public void BlockingAnAxis_SwitchesOffEverythingInheritedForIt_AndNothingElse()
	{
		var document = Document();
		Assert.Equal("roll pitch other fire", Active(document, "a"));
		// The route reads the axis with settings, the block names the axis alone.
		var blocked = InputBlocks.Block(document, "a", X with { Invert = true, Deadzone = 0.1 });
		Assert.Equal("pitch fire", Active(blocked, "a"));
		Assert.Equal("pitch fire", Active(blocked, "child"));
		Assert.Equal("roll pitch other fire", Active(blocked, "main"));
		Assert.Equal(new BlockDto { Axis = X }, Assert.Single(Layer(blocked, "a").Blocks!.Value));
		Assert.DoesNotContain(ProfileValidator.Validate(LoadedProfile.FromDocument(blocked)), static problem => problem.Severity == ProblemSeverity.Error);
	}

	[Fact]
	public void BlockingAButton_Works_AndTwiceIsOnce()
	{
		var blocked = InputBlocks.Block(InputBlocks.Block(Document(), "a", Fire), "a", Fire);
		Assert.Equal("roll pitch other", Active(blocked, "a"));
		Assert.Single(Layer(blocked, "a").Blocks!.Value);
	}

	[Fact]
	public void Unblock_TakesTheBlockAway_AndLeavesTheOthers()
	{
		var document = Document();
		var blocked = InputBlocks.Block(InputBlocks.Block(document, "a", X), "a", Fire);
		var rest = InputBlocks.Unblock(blocked, "a", X);
		Assert.Equal(new BlockDto { Button = Fire }, Assert.Single(Layer(rest, "a").Blocks!.Value));
		Assert.Null(Layer(InputBlocks.Unblock(rest, "a", Fire), "a").Blocks);
		Assert.Same(document, InputBlocks.Unblock(document, "a", X));
	}

	[Fact]
	public void TheModeSaysWhoBlocks_ItselfOrAParent()
	{
		var blocked = InputBlocks.Block(Document(), "a", X);
		Assert.NotNull(InputBlocks.Own(Layer(blocked, "a"), X));
		Assert.Null(InputBlocks.Own(Layer(blocked, "child"), X));
		Assert.Equal("a", InputBlocks.Inherited(blocked, Layer(blocked, "child"), X)?.Layer.Id);
		Assert.Null(InputBlocks.Inherited(blocked, Layer(blocked, "a"), X));
		Assert.Null(InputBlocks.Own(Layer(blocked, "a"), X with { Axis = InputAbstractions.Axis.Y }));
	}

	[Fact]
	public void TheListSaysBlocked_NotReplaced_UnderABlockedRoute()
	{
		var work = new Workspace("test", 1, InputBlocks.Block(Document() with { Routes = [..Document().Routes!.Value, ProfileJson.Parse(Json(AxisRoute("mine", "a", "y", "y"), Layers)).Routes!.Value[0]] }, "a", X));
		work.SelectLayer("a");

		var rows = ModeRoutes.For(work);

		// Both routes of the axis are blocked, and nothing took their place.
		var blocked = rows.Where(static row => row.Block is not null).ToList();
		Assert.Equal(["roll", "other"], blocked.Select(static row => row.Line.Route.Id));
		Assert.All(blocked, static row => Assert.Equal("blocked, from Main", Assert.Single(row.Hides).Why("Main")));
		// The mode's own route for another axis does replace the inherited one.
		var own = Assert.Single(rows, static row => row.Line.Route.Id == "mine");
		Assert.Equal("replaced from Main", Assert.Single(own.Hides).Why("Main"));
		Assert.Equal("hidden, same output", new HiddenRoute(own.Line, work.Layer, SameOutput: true).Why("Main"));
	}

	[Fact]
	public void ABlockOfOneRoute_IsNoBlockOfItsInput()
	{
		Assert.False(InputBlocks.IsOf(new BlockDto { Route = "roll" }, X));
		Assert.Null(InputBlocks.Control(new BlockDto { Route = "roll" }));
		Assert.Equal(X, InputBlocks.Control(new BlockDto { Axis = X }));
	}
}

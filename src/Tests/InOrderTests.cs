using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

public sealed class InOrderTests
{
	[Fact]
	public void Numbers_AreOrderedAsNumbers() =>
		Assert.Equal(["Lever", "lever 1", "Lever 2", "Lever 02b", "Lever 10", "Lever 11", "Lever 100", "Light 1"],
			new[] { "Lever 100", "Light 1", "Lever 10", "Lever 2", "lever 1", "Lever 11", "Lever", "Lever 02b" }.Order(InOrder.Comparer));

	/// <summary>The user has put the routes in their order. The ids of inputs are in none.</summary>
	[Fact]
	public void OnlyWhatHasNoOrder_GetsOne() =>
		Assert.Equal(["Trigger", "Brake", "Lever 2", "Lever 10"], InOrder.OfPlaces([("routes[0]", "Trigger"), ("routes[1].source", "Brake"), ("computed.a", "Lever 10"), ("computed.b", "Lever 2")],
			static item => item.Item1, static item => item.Item2).Select(static item => item.Item2));
}

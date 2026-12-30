using SharpSticks.InputAbstractions;

namespace SharpSticks.Tests;

public sealed class SharedConnectionsTests
{
	private sealed class Port : IDisposable
	{
		public int Closed { get; private set; }
		public void Dispose() => Closed++;
	}

	[Fact]
	public void ItIsOpenedOnce_AndClosedWithTheLastUser()
	{
		var opened = new List<Port>();
		var ports = new SharedConnections<string, Port>(_ =>
		{
			var port = new Port();
			opened.Add(port);
			return port;
		});

		var first = ports.Open("left");
		var second = ports.Open("left");
		using var other = ports.Open("right");
		Assert.Same(first.Value, second.Value);
		Assert.Equal(2, opened.Count);

		first.Dispose();
		// Twice by the same user is once.
		first.Dispose();
		Assert.Equal(0, opened[0].Closed);
		second.Dispose();
		Assert.Equal((1, 0), (opened[0].Closed, opened[1].Closed));

		using var again = ports.Open("left");
		Assert.NotSame(first.Value, again.Value);
	}

	[Fact]
	public void WhatCannotBeOpened_IsTriedAgainByTheNextOne()
	{
		var attempts = 0;
		var ports = new SharedConnections<int, Port>(_ => ++attempts == 1 ? throw new IOException("It is in use.") : new());

		Assert.Throws<IOException>(() => ports.Open(1));
		using var port = ports.Open(1);
		Assert.Equal(2, attempts);
	}
}

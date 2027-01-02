using SharpSticks.InputAbstractions;

namespace SharpSticks.Tests;

/// <summary>What the filter does with a number over time, whatever the frames are like.</summary>
public sealed class SmoothingFilterTests
{
	private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

	private static SmoothingFilter Filter(Smoothing smoothing, double start = 0.0, double travel = 1.0)
	{
		var filter = new SmoothingFilter(smoothing, travel);
		filter.Start(start);
		return filter;
	}

	/// <summary>Lets this much time pass in steps of a length.</summary>
	private static double Run(SmoothingFilter filter, double raw, double ms, double step = 1.0)
	{
		filter.Step(raw, 0.0);
		for (var left = ms; left > 1e-9; left -= step)
		{
			filter.Step(raw, Math.Min(step, left) / 1000.0);
		}

		return filter.Value;
	}

	[Fact]
	public void TheFirstValue_IsWhereItStarts()
	{
		var filter = new SmoothingFilter(new() { Over = Ms(500) }, 1.0);
		Assert.Equal(0.7, filter.Step(0.7, 0.0));
		Assert.True(filter.IsSettled);
	}

	[Theory, InlineData(0.5), InlineData(3.0), InlineData(7.0), InlineData(50.0)]
	public void AfterItsTime_AThirdIsLeft_HoweverLongTheFramesAre(double step)
	{
		var filter = Filter(new() { Over = Ms(50) });
		Assert.Equal(1.0 - Math.Exp(-1.0), Run(filter, 1.0, 50.0, step), 1e-9);
	}

	[Theory, InlineData(0.0), InlineData(40.0)]
	public void ItEndsExactlyAtItsInput_AndThenRests(double spikes)
	{
		var filter = Filter(new() { Over = Ms(50), IgnoreSpikes = Ms(spikes) }, 0.1);
		filter.Step(0.3, 0.0);
		Assert.False(filter.IsSettled);
		Run(filter, 0.3, 1500.0, 3.7);
		Assert.Equal(0.3, filter.Value);
		Assert.True(filter.IsSettled);

		// It may rest for long. That time isn't counted for the next move.
		filter.Step(0.3, 60.0);
		Assert.Equal(0.3, filter.Step(0.9, 3600.0));
		Assert.InRange(filter.Step(0.9, 0.001), 0.3, 0.33);
	}

	[Theory]
	[InlineData(1.0, 0.0), InlineData(1.0, 1.3), InlineData(4.0, 0.0), InlineData(4.0, 1.7), InlineData(8.0, 3.1), InlineData(0.25, 0.1)]
	public void ASpike_NeverComesThrough_UpToItsTime(double step, double shift)
	{
		foreach (var (length, sign) in (ReadOnlySpan<(double, double)>)[(4.0, 1.0), (16.0, -1.0), (40.0, 1.0), (40.0, -1.0)])
		{
			var filter = Filter(new() { Over = TimeSpan.Zero, IgnoreSpikes = Ms(40.0) }, 0.5);
			Run(filter, 0.5, 20.0 + shift, step);
			filter.Step(0.5, 0.0);
			filter.Step(0.5 + sign * 0.5, 0.0);
			for (var left = length; left > 1e-9; left -= step)
			{
				Assert.Equal(0.5, filter.Step(left - step > 1e-9 ? 0.5 + sign * 0.5 : 0.5, Math.Min(step, left) / 1000.0));
			}

			for (var ms = 0.0; ms < 200.0; ms += step)
			{
				Assert.Equal(0.5, filter.Step(0.5, step / 1000.0));
			}

			Assert.True(filter.IsSettled);
		}
	}

	[Theory, InlineData(1.0), InlineData(5.0), InlineData(12.0)]
	public void WhatStays_ComesAboutThatMuchLater(double step)
	{
		var filter = Filter(new() { Over = TimeSpan.Zero, IgnoreSpikes = Ms(60.0) });
		Assert.Equal(0.0, Run(filter, 1.0, 60.0, step));
		Assert.Equal(1.0, Run(filter, 1.0, 12.0, step));
	}

	/// <summary>Three short ones close together still are more than half of the time.</summary>
	[Fact]
	public void TheValuesCount_ByHowLongTheyWereThere_AndNotHowOftenTheyCame()
	{
		var filter = Filter(new() { Over = TimeSpan.Zero, IgnoreSpikes = Ms(30.0) });
		for (var round = 0; round < 40; round++)
		{
			// 10 frames within 1 ms, and then one value for 9 ms.
			for (var frame = 0; frame < 10; frame++)
			{
				filter.Step(1.0, 0.0001);
			}

			Assert.Equal(0.0, filter.Step(0.0, 0.0));
			filter.Step(0.0, 0.009);
		}

		Assert.Equal(0.0, filter.Value);
	}

	[Fact]
	public void AFastMove_IsFollowed_AndASlowOneIsSmoothed()
	{
		double AfterAJump(double follow, double size) => Run(Filter(new() { Over = Ms(200), FollowFastMoves = follow }), size, 20.0) / size;
		Assert.Equal(1.0, AfterAJump(1.0, 1.0));
		Assert.InRange(AfterAJump(0.5, 1.0), AfterAJump(0.0, 1.0) * 1.5, 0.5);
		Assert.InRange(AfterAJump(1.0, 0.02), 0.09, 0.14);
	}

	/// <summary>The speed fades meanwhile, and that too only by the time.</summary>
	[Fact]
	public void TheSpeed_DoesNotDependOnTheFrames()
	{
		double After(double step) => Run(Filter(new() { Over = Ms(200), FollowFastMoves = 0.8 }), 0.4, 150.0, step);
		Assert.Equal(After(0.5), After(5.0), 0.002);
		Assert.Equal(After(0.5), After(10.0), 0.005);
	}

	[Fact]
	public void TheWayDown_CanTakeAnotherTime()
	{
		var filter = Filter(new() { Over = TimeSpan.Zero, Falling = Ms(100) });
		Assert.Equal(1.0, filter.Step(1.0, 0.0));
		Assert.Equal(Math.Exp(-1.0), Run(filter, 0.0, 100.0), 1e-9);
	}

	[Fact]
	public void FullTravel_LimitsHowFastItMoves()
	{
		var filter = Filter(new() { Over = TimeSpan.Zero, FullTravel = Ms(1000) }, -1.0, travel: 2.0);
		Assert.Equal(0.0, Run(filter, 1.0, 500.0, 7.0), 1e-9);
		Assert.Equal(1.0, Run(filter, 1.0, 501.0, 7.0), 1e-9);
	}

	/// <summary>Against the plain way of doing it: all the values of the last moments, sorted anew each time.</summary>
	[Fact]
	public void TheMiddleOne_IsRight_ForAnyValues()
	{
		var random = new Random(7);
		var filter = Filter(new() { Over = TimeSpan.Zero, IgnoreSpikes = Ms(15.0) });
		// Each step fills one place exactly.
		var all = Enumerable.Repeat(0.0, SmoothingFilter.Places).ToList();
		var (raw, middle) = (0.0, 0.0);
		for (var step = 0; step < 5000; step++)
		{
			all.Add(raw);
			var last = all.TakeLast(SmoothingFilter.Places).Order().ToArray();
			middle = Math.Clamp(middle, last[SmoothingFilter.Places / 2 - 1], last[SmoothingFilter.Places / 2]);
			raw = Math.Round(random.NextDouble(), 1);
			Assert.Equal(middle, filter.Step(raw, 0.001));
		}
	}

	[Fact]
	public void OtherSettings_LeaveItWhereItIs()
	{
		var filter = Filter(new() { Over = Ms(100) });
		var at = Run(filter, 1.0, 50.0);
		filter.Take(new() { Over = Ms(20), IgnoreSpikes = Ms(30) });
		Assert.Equal(at, filter.Value);
		Assert.InRange(filter.Step(1.0, 0.001), at, at + 0.05);
		Assert.Equal(1.0, Run(filter, 1.0, 500.0));

		var other = new SmoothingFilter(new() { Over = Ms(300) }, 1.0);
		filter.Step(0.0, 0.0);
		Run(filter, 0.0, 50.0);
		other.ContinueFrom(filter);
		Assert.Equal(filter.Value, other.Value);
		Assert.Equal(0.0, Run(other, 0.0, 5000.0));
	}

	[Fact]
	public void NothingIsAllocated()
	{
		var filter = Filter(new() { IgnoreSpikes = Ms(50), FollowFastMoves = 0.5, FullTravel = Ms(300) });
		var random = new Random(3);
		filter.Step(0.5, 0.001);
		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var step = 0; step < 1000; step++)
		{
			filter.Step(random.NextDouble(), 0.002);
		}

		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
	}
}

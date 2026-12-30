using SharpSticks.DirectInput;

namespace SharpSticks.Tests;

/// <summary>What a dead DirectInput device says in every frame.</summary>
public sealed class ReadFailureTextTests
{
	[Fact]
	public void TheText_IsMadeOncePerReason()
	{
		var failure = new ReadFailureText("joystick 3");
		var lost = failure.Of("GetDeviceState", unchecked((int)0x8007001E));
		Assert.Equal("DirectInput GetDeviceState failed for joystick 3 with HRESULT 0x8007001E.", lost);

		var start = AllocatedBytes.Start();
		for (var frame = 0; frame < 100; frame++)
		{
			failure.Of("GetDeviceState", unchecked((int)0x8007001E));
		}

		Assert.Equal(0, AllocatedBytes.Since(start));
		Assert.Equal("DirectInput acquire failed for joystick 3 with HRESULT 0x8007001E.", failure.Of("acquire", unchecked((int)0x8007001E)));
		Assert.Equal("DirectInput acquire failed for joystick 3 with HRESULT 0x80070005.", failure.Of("acquire", unchecked((int)0x80070005)));
	}
}

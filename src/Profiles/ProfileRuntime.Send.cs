using SharpSticks.OutputAbstractions;

namespace SharpSticks.Profiles;

public sealed partial class ProfileRuntime<TInputDevice, TOutputDevice>
{
	/// <summary>Uses an output in three seconds as if somebody pressed it, see <see cref="ISendingRuntime.Send"/>. From any thread.</summary>
	/// <param name="send">Null ends it.</param>
	/// <returns>False if the profile that runs doesn't have this output, or not now.</returns>
	public bool Send(OutputSend? send)
	{
		if (_Runtime is not ISendingRuntime runtime)
		{
			return false;
		}

		if (send is null)
		{
			return runtime.Send(null);
		}

		foreach (var (deviceId, id) in OutputIds)
		{
			if (ProfileIds.Comparer.Equals(id, send.Output))
			{
				return runtime.Send(send.ToOrder(deviceId));
			}
		}

		return false;
	}
}

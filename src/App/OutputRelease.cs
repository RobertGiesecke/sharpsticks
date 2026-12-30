using System.Collections.Immutable;
using System.Text;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Asks the program with the user's code to let go of what a profile may have left on. The app itself doesn't have that code.</summary>
internal static class OutputRelease
{
	/// <summary>The profile isn't started again before that, so it can't take long.</summary>
	private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(2);

	/// <param name="program">The one that the profile ran in.</param>
	/// <param name="documents">The profile as it ran.</param>
	/// <returns>Whether it said that everything is released. Never throws.</returns>
	public static async Task<bool> RunAsync(HostProgram program, ImmutableArray<ProfileDocument> documents)
	{
		try
		{
			using var process = RunnerProcess.Start(program, [HostRequest.ReleaseOutputsVerb], static _ => null);
			// Both are read, or it would wait as soon as the user's code has written enough.
			_ = process.Output.ReadToEndAsync();
			var errors = process.Errors.ReadToEndAsync();
			await using (var input = ((IRunnerProcess)process).Questions)
			{
				await input.WriteAsync(Encoding.UTF8.GetBytes(string.Join(HostRequest.ProfileSeparator, documents.Select(ProfileJson.Write)))).ConfigureAwait(false);
			}

			var ended = process.WaitForExitAsync();
			if (await Task.WhenAny(ended, Task.Delay(_Timeout)).ConfigureAwait(false) != ended)
			{
				process.Kill();
				return false;
			}

			return (await errors.ConfigureAwait(false)).Length == 0;
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
		{
			return false;
		}
	}
}


using System.Runtime.CompilerServices;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Two windows of the editor, connected to the same app.</summary>
internal sealed record TwoWindows(EditorPage Here, EditorPage There) : IAsyncDisposable
{
	public static async Task<TwoWindows> OpenAsync(EditorHost host)
	{
		var here = await EditorPage.OpenAsync(host);
		try
		{
			return new(here, await EditorPage.OpenAsync(host));
		}
		catch
		{
			await here.DisposeAsync();
			throw;
		}
	}

	/// <summary>In both, one after the other.</summary>
	public async Task DoAsync(Func<EditorPage, Task> action)
	{
		await action(Here);
		await action(There);
	}

	/// <summary>Lets the time of both pass until it is so.</summary>
	public async Task UntilAsync(Func<bool> isDone, [CallerArgumentExpression(nameof(isDone))] string? what = null)
	{
		for (var tries = 0; !Here.Look(() => There.Look(isDone)); tries++)
		{
			Assert.True(tries < 200, $"It never was: {what}");
			await PassAsync(50);
		}
	}

	public async Task PassAsync(int milliseconds)
	{
		await Here.PassAsync(milliseconds);
		await There.PassAsync(milliseconds);
	}

	public async ValueTask DisposeAsync()
	{
		await Here.DisposeAsync();
		await There.DisposeAsync();
	}
}
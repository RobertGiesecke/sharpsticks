namespace SharpSticks.InputAbstractions;

/// <summary>Keeps the name of the layer that was chosen last, from one start of a setup to the next.</summary>
public interface ILastLayer
{
	/// <summary>Called once, while the runtime is built. Null if nothing is kept. Never throws.</summary>
	string? Read();

	/// <summary>Called when the runtime stops running, never in a frame. Never throws.</summary>
	void Write(string layer);
}

/// <summary>Keeps the layer in a file of its own, which has nothing else in it.</summary>
/// <param name="path">The file. Its folder is made if it isn't there.</param>
public sealed class LastLayerFile(string path) : ILastLayer
{
	/// <summary>A name of a layer is short. Whatever is longer than this is another file.</summary>
	private const int MaxLength = 4096;

	private string? _Last;

	public string? Read()
	{
		try
		{
			return _Last = new FileInfo(path) is { Exists: true, Length: <= MaxLength } ? File.ReadAllText(path).Trim() is { Length: > 0 } name ? name : null : null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public void Write(string layer)
	{
		if (layer == _Last)
		{
			return;
		}

		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
			File.WriteAllText(path, layer);
			_Last = layer;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			Console.Error.WriteLine($"The layer that was chosen last can't be kept: {exception.Message}");
		}
	}
}
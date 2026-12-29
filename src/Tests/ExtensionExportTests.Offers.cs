using System.IO.Compression;
using System.Text;
using SharpSticks.App;

namespace SharpSticks.Tests;

// What an assembly says about its types without being loaded.
public sealed partial class ExtensionExportTests : IDisposable
{
	private const string Rich =
		""""
		public enum Shape { Round, Square }

		/// <summary>Says "hello" \ in two paragraphs.<para>Größe 🎮</para></summary>
		[DeriveConfig("demo.rich"), System.ComponentModel.DisplayName("Rich one")]
		public sealed record RichOne : IAxisModifier
		{
			/// <summary>The mouse.</summary>
			[AxisInput(MouseMode = MouseAxisMode.Delta)] public required MouseAxisBinding Mouse { get; init; }
			[Ratio] public double Strength { get; init; } = 0.25;
			public Shape Shape { get; init; } = Shape.Square;
			public string? Text { get; init; } = "a \"b\" \\ \t";
			public LayerReference? Layer { get; init; }
			public void FillDevices(ICollection<int> deviceIds) { }
			public IRuntimeAxisModifier CreateModifierRuntimeContext<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
		}

		"""";

	private readonly string _Home = Path.Combine(Path.GetTempPath(), "sharpsticks-offers-" + Guid.NewGuid().ToString("N"));

	public void Dispose()
	{
		if (Directory.Exists(_Home))
		{
			Directory.Delete(_Home, recursive: true);
		}
	}

	private string Pack(params (string Entry, byte[] Content)[] entries)
	{
		Directory.CreateDirectory(_Home);
		var path = Path.Combine(_Home, "Demo.1.0.0.nupkg");
		File.Delete(path);
		using var package = ZipFile.Open(path, ZipArchiveMode.Create);
		foreach (var (entry, content) in entries)
		{
			using var file = package.CreateEntry(entry).Open();
			file.Write(content);
		}

		return path;
	}

	private static string TextOf(IEnumerable<CustomSchema> types)
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			CustomKinds.FromSchemas(types).WriteSchemas(writer);
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	[Fact]
	public void APackage_SaysWhatItOffers_AsItsCodeDoes()
	{
		var built = Build("Rich", Rich + Modifier("demo.second", "Second"));
		Assert.Empty(built.Problems);
		var expected = Load(built).All.InPackage("Demo").Select(static kind => kind.Schema);

		var types = new PackageOffers().Of(Pack(("lib/net11.0/Rich.dll", [..built.Image]), ("lib/net9.0/Old.dll", [1, 2, 3]), ("tools/x.dll", [4])), "Demo");

		Assert.Equal(TextOf(expected), TextOf(types!.Value));
		Assert.Contains("Größe 🎮", types.Value.Single(static type => type.Type == "demo.rich").Description);
	}

	[Fact]
	public void APackage_IsReadOnce_UntilItIsAnotherFile()
	{
		var offers = new PackageOffers();
		var path = Pack(("lib/net11.0/One.dll", [..Build("One", Modifier("demo.one", "TheOne")).Image]));
		Assert.Equal("demo.one", Assert.Single(offers.Of(path, "Demo")!.Value).Type);
		offers.Of(path, "Demo");
		Assert.Equal(1, offers.Reads);

		Pack(("lib/net11.0/Other.dll", [..Build("Other", Modifier("demo.other", "OtherOne")).Image]));
		File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
		Assert.Equal("demo.other", Assert.Single(offers.Of(path, "Demo")!.Value).Type);
		Assert.Equal(2, offers.Reads);
	}

	/// <summary>It can be from anybody.</summary>
	[Fact]
	public void ABrokenPackage_SaysNothing()
	{
		var offers = new PackageOffers();
		Assert.Null(offers.Of(Path.Combine(_Home, "missing.nupkg"), "Demo"));
		Assert.Null(offers.Of(Pack(("lib/net11.0/Bad.dll", [1, 2, 3])), "Demo"));
		Assert.Null(offers.Of(Pack(("lib/net11.0/Old.dll", [..Build("Old", Modifier("demo.old", "Old"), withGenerator: false).Image])), "Demo"));
		Assert.Null(offers.Of(Pack(("lib/net11.0/Json.dll", [..Metadata("{ \"type\": 1 }")])), "Demo"));
		Assert.Null(offers.Of(Pack(("lib/net11.0/NoJson.dll", [..Metadata("nothing")])), "Demo"));
		var path = Pack();
		File.WriteAllText(path, "no archive");
		Assert.Null(offers.Of(path, "Demo"));

		static ImmutableArray<byte> Metadata(string text) =>
			Build("Lies", $"[assembly: System.Reflection.AssemblyMetadata(\"SharpSticks.CustomType\", {Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(text, true)})]", withGenerator: false).Image;
	}
}

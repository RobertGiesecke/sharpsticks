using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Files of other programs. An importer runs in a process of its own, which ends after one file.
internal sealed partial class CustomBuilds
{
	/// <summary>No profile has an id with this.</summary>
	private const string ImportPrefix = "import:";

	/// <summary>A file that takes longer isn't a setup for a joystick.</summary>
	public static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(2);

	private static bool IsForImport(ProfileDocument document) => document.Id.StartsWith(ImportPrefix, StringComparison.Ordinal);

	/// <summary>Stands for a profile with nothing but the package of an importer.</summary>
	private static LoadedProfile ForImport(PackageDto package) => LoadedProfile.FromDocument(new()
	{
		FormatVersion = ProfileDocument.CurrentFormatVersion, Id = ImportPrefix + package.Id.ToLowerInvariant(), Packages = [package],
		Layers = [new() { Id = LayerDto.MainId }],
	});

	public async Task<ImmutableArray<CustomSchema>> ImportersAsync(PackageDto package, CancellationToken cancellation) =>
		[..ImportersOf(await ReadyAsync(package, cancellation).ConfigureAwait(false), package)];

	private static IEnumerable<CustomSchema> ImportersOf(InUse? ready, PackageDto package) => (ready?.State.Kinds ?? CustomKinds.Empty).Select(static kind => kind.Schema)
		.Where(schema => schema.Category == CustomCategories.Importer && (schema.Package is null || string.Equals(schema.Package, package.Id, StringComparison.OrdinalIgnoreCase)));

	private async Task<InUse?> ReadyAsync(PackageDto package, CancellationToken cancellation)
	{
		try
		{
			return await ReadyAsync(ForImport(package), cancellation).ConfigureAwait(false);
		}
		catch (ProfileException exception) when (exception.Problems is [{ Code: CustomBuildReport.FailedCode }] && Get(ForImport(package)) is { PackagesToAgree.IsEmpty: true } state)
		{
			throw Refused(CustomBuildReport.FailedCode, $"{package.Id} can’t be built. {state.Errors.FirstOrDefault()}".TrimEnd());
		}
	}

	public async Task<ProfileImportResult> ImportAsync(PackageDto package, string? type, ProfileImportRequest request, Action? began, CancellationToken cancellation)
	{
		var ready = await ReadyAsync(package, cancellation).ConfigureAwait(false);
		CustomSchema[] importers = [..ImportersOf(ready, package)];
		var importer = type is not null ? importers.FirstOrDefault(schema => schema.Type == type)
			: importers.FirstOrDefault(schema => schema.Files.Any(file => file.Takes(request.FileName)));
		if (ready is null || importer is null)
		{
			throw Refused(ImporterCode.UnavailableCode, importers is [] ? $"{package.Id} has nothing that reads files of other programs." : $"{package.Id} doesn’t read files like “{request.FileName}”.");
		}

		began?.Invoke();
		var name = importer.Label ?? importer.Type;
		using var proxy = new HostProxy(() => startProxy(ready.Program))
		{
			Clock = AnswerClock, AnswerTimeout = ImportTimeout, Whose = $"The extension for {name}", Program = $"The program of the extension for {name}",
		};
		// What the extension does can't be stopped from outside, so its process is ended.
		await using var stop = cancellation.UnsafeRegister(static ended => ((HostProxy)ended!).Dispose(), proxy);
		HostMessage reply;
		try
		{
			reply = await proxy.AskAsync(new() { Type = HostRequest.ImportFile, Import = request, Importer = importer.Type, Package = importer.Package }, cancellation).ConfigureAwait(false);
		}
		catch (ProfileException) when (cancellation.IsCancellationRequested)
		{
			throw new OperationCanceledException(cancellation);
		}

		return reply.Problems is { IsEmpty: false } problems ? throw new ProfileException([..problems.Select(static problem => problem.ToProblem())])
			: reply.Imported ?? new();
	}
}

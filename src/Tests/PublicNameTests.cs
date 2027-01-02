using System.Reflection;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Whoever uses two of our packages in one file must not have to say which of two types is meant.</summary>
public sealed class PublicNameTests
{
	[Fact]
	public void NoPublicType_IsCalledLikeAnotherOne()
	{
		// Those that this project refers to, directly or through another one.
		var packages = new Dictionary<string, Assembly>();
		Add(typeof(PublicNameTests).Assembly);
		Assert.Contains(typeof(LoadedProfile).Assembly, packages.Values);
		Assert.Contains(typeof(FakeDeviceManager).Assembly, packages.Values);

		Assert.Equal([],
			from type in packages.Values.SelectMany(static assembly => assembly.GetExportedTypes())
			where !type.IsNested
			group type.FullName by type.Name into same
			where same.Count() > 1
			select string.Join(", ", same.Order(StringComparer.Ordinal)));

		void Add(Assembly assembly)
		{
			foreach (var name in assembly.GetReferencedAssemblies())
			{
				// The editor is a program, and nobody refers to it.
				if (name.Name!.StartsWith("SharpSticks.", StringComparison.Ordinal) && name.Name != "SharpSticks.ProfileEditor" && !packages.ContainsKey(name.Name))
				{
					packages[name.Name] = Assembly.Load(name);
					Add(packages[name.Name]);
				}
			}
		}
	}
}

using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Which part of a script is taken along as the code of its own types.</summary>
public sealed class ScriptClassesTests
{
	private const string Type = "[DeriveConfig(\"my.smooth\")]\nsealed record Smooth : IAxisModifier;\n";

	private static ScriptClasses? Read(string text) => ScriptClasses.Read(@"C:\Scripts\my.cs", text);

	[Theory]
	[InlineData("BuildAndRunAsConsole(new() { Name = \"x\" });\n")]
	[InlineData("var text = \"class A { \\\" }\";\n")]
	[InlineData("var text = @\"class A { \"\" \\\";\n")]
	[InlineData("var text = $\"{(a ? \"}\" : $\"{b}\")} {{ class A\";\n")]
	[InlineData("var text = \"\"\"\n\tclass A { \" }\n\t\"\"\";\n")]
	[InlineData("var text = $$\"\"\"{ {{x + \"}\"}} class A \"\"\";\n")]
	[InlineData("var letter = '\"'; var brace = '{'; var quote = '\\'';\n")]
	[InlineData("// class A {\n/* record B( */\nRun();\n")]
	[InlineData("static int Twice(int x) { return x * 2; }\nstatic string Name() => \"a\";\n")]
	[InlineData("if (a) { b(); } else { c(); }\nforeach (var x in y) { z(); }\n")]
	[InlineData("var record = 1;\nrecord = 2;\nHandle(delegate { });\n")]
	[InlineData("var made = new Options { A = 1 }.With(2);\nusing var file = Open();\n")]
	[InlineData("#if DEBUG\nRun();\n#endif\n")]
	[InlineData("")]
	public void Code_BeginsWithTheFirstType(string statements)
	{
		var read = Read(statements + Type);
		Assert.NotNull(read);
		Assert.Equal(Type, read.Code);
		Assert.Equal(["my.smooth"], read.Types);
		Assert.Empty(read.Usings);
	}

	[Fact]
	public void Comments_StayWithTheirType()
	{
		const string code = "/// <summary>Holds {</summary>\n" + Type;
		Assert.Equal(code, Read("Run(); // class\n" + code)!.Code);
	}

	[Fact]
	public void TypesWithoutAttribute_ComeAlong_AndTheRestIsNothing()
	{
		const string code = "enum Side { Left }\n" + Type + "static class Helper { }\n";
		Assert.Equal(code, Read("Run();\n" + code)!.Code);
		Assert.Null(Read("Run();\nenum Side { Left }\n"));
		Assert.Null(Read("Run();\n// [DeriveConfig(\"a\")]\nclass A;\n"));
		Assert.Null(Read("Run();\n"));
	}

	[Fact]
	public void Usings_Packages_AndUnsafe()
	{
		var read = Read(
			"""
			#!/usr/bin/env dotnet
			#:package SharpSticks.Editor@1.0.0
			#:package Contoso.Math@2.1.0-beta
			#:package SharpSticks.Virpil@0.1.0-alpha.1
			#:package Other
			#:package Exact@[1.2.0]
			#:property AllowUnsafeBlocks=true
			using System.Numerics;
			using static System.Math;
			using Pair = (int A, int B);

			Run();

			""" + Type)!;
		Assert.Equal(["using System.Numerics;", "using static System.Math;", "using Pair = (int A, int B);"], read.Usings);
		Assert.Equal([new("Contoso.Math", "2.1.0-beta"), new("SharpSticks.Virpil", "0.1.0-alpha.1"), new("Other", null), new("Exact", "1.2.0")], read.Packages);
		Assert.True(read.AllowsUnsafe);
	}

	[Fact]
	public void File_HasTheNamespaceOfThePackage_UnlessTheScriptHasOne()
	{
		Assert.Equal("// From my.cs.\nusing A;\n\nnamespace My.Extensions;\n\n" + Type, Read("using A;\nRun();\n" + Type)!.ToFile("My.Extensions", "From my.cs."));
		Assert.DoesNotContain("My.Extensions", Read("Run();\nnamespace Own { " + Type + "}\n")!.ToFile("My.Extensions"));
	}
}

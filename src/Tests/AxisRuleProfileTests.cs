using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Rules along an axis in a profile: in the file, as problems, from code and back. The outputs are those of <see cref="AxisRuleTests"/>, which are never opened here.</summary>
public sealed class AxisRuleProfileTests
{
	private const string X = """{ "kind": "axis", "device": "stick", "axis": "x" }""";
	private const string Pressed = """{ "kind": "input", "source": { "kind": "button", "device": "stick", "button": 1 } }""";

	private static string Along(string id, string low, string high, string more = "", string axis = X) => $$"""{ "id": "{{id}}", "along": {{axis}}, "value": {{low}}, "highEnd": {{high}}{{more}} }""";
	private static string While(string id, string value) => $$"""{ "id": "{{id}}", "when": {{Pressed}}, "value": {{value}} }""";

	private static string With(string type, params string[] rules) =>
		Json().Replace("\"routes\":", $$""" "valueOutputs": [ { "id": "o", "type": "{{type}}", "values": { "name": "n" }, "rules": [ {{string.Join(",", rules)}} ] } ], "routes":""");

	private static string[] Problems(string type, params string[] rules) => [..ProfileValidator.Validate(Load(With(type, rules)), CustomTypes.All).Select(static problem => $"{problem.Code} @ {problem.Path.Replace("valueOutputs[0].", "")}")];

	[Fact]
	public void OnlyAProfileWithOne_HasTheNewFormatVersion()
	{
		Assert.Equal(5, Again(With("test.needle", While("a", "3"))).FormatVersion);

		var after = Again(With("test.needle", Along("a", "3", "9", $", \"when\": {Pressed}")));
		Assert.Equal(ProfileDocument.AxisRuleFormatVersion, after.FormatVersion);
		var rule = after.ValueOutputs!.Value[0].Rules!.Value[0];
		Assert.Equal((Axis.X, "3", "9"), (Assert.IsType<DeviceAxisSourceDto>(rule.Along).Axis, rule.Value.ToJsonString(), rule.HighEnd!.ToJsonString()));
		Assert.IsType<InputConditionDto>(rule.When);

		static ProfileDocument Again(string json) => ProfileJson.Parse(ProfileJson.Write(ProfileJson.Parse(json)));
	}

	[Fact]
	public void Problems_AreAtTheirPlace()
	{
		const string on = """{ "red": "full", "percent": 100, "speed": 800 }""", off = """{ "speed": 400 }""";
		Assert.Empty(Problems("test.glow", Along("a", off, on)));
		Assert.Empty(Problems("test.needle", Along("a", "0", "9")));
		Assert.Equal(["value.missing @ rules[0].highEnd"], Problems("test.needle", $$"""{ "id": "a", "along": {{X}}, "value": 1 }"""));
		Assert.Equal(["output.rule.high-end @ rules[0].highEnd"], Problems("test.needle", $$"""{ "id": "a", "when": {{Pressed}}, "value": 1, "highEnd": 2 }"""));
		Assert.Equal(["output.rule.when @ rules[0]"], Problems("test.needle", """{ "id": "a", "value": 1 }"""));
		Assert.Equal(["output.rule.follow @ rules[0].along"], Problems("test.stiff", Along("a", "0", "9")));
		Assert.Equal(["output.rule.follow @ rules[0].highEnd"], Problems("test.glow", Along("a", off, """{ "speed": 400, "blinks": true }""")));
		Assert.Equal(["value.option @ rules[0].highEnd.red"], Problems("test.glow", Along("a", off, """{ "speed": 400, "red": "blinding" }""")));
		Assert.Equal(["device.unknown @ rules[0].along.device"], Problems("test.needle", Along("a", "0", "9", axis: X.Replace("stick", "gone"))));
		Assert.Equal(["source.no-position @ rules[0].along"], Problems("test.needle", Along("a", "0", "9", axis: """{ "kind": "mouseAxis", "axis": "x", "mode": "delta" }""")));
	}

	[Fact]
	public void BelowOneThatAlwaysCounts_NothingIsUsed()
	{
		Assert.Equal(["output.rule.unreachable @ rules[1]"], Problems("test.needle", Along("a", "0", "9"), While("b", "3")));
		Assert.Empty(Problems("test.needle", While("b", "3"), Along("a", "0", "9")));
		Assert.Empty(Problems("test.needle", Along("a", "0", "9", $", \"when\": {Pressed}"), While("b", "3").Replace("\"button\": 1", "\"button\": 2")));
	}

	[Fact]
	public void Code_BecomesAProfile()
	{
		var needle = new AxisRuleTests.Needle { Name = "n" };
		var exported = ProfileExporter.Export(new()
		{
			Name = "Test", CustomTypes = CustomTypes.All,
			Outputs = [needle.Show(new(new ButtonBinding(0, 1), 5), new(new AxisBinding(0, Axis.Y), lowEnd: 9, highEnd: 1) { OnlyWhile = new ButtonBinding(0, 2) })],
		});

		Assert.DoesNotContain(exported.Problems, static problem => problem.Severity == ProblemSeverity.Error);
		var rules = Assert.Single(exported.Document.ValueOutputs!.Value).Rules!.Value;
		Assert.Equal((null, null), (rules[0].Along, rules[0].HighEnd));
		Assert.Equal((Axis.Y, "9", "1"), (Assert.IsType<DeviceAxisSourceDto>(rules[1].Along).Axis, rules[1].Value.ToJsonString(), rules[1].HighEnd!.ToJsonString()));
		Assert.Equal(2, Assert.IsType<DeviceButtonSourceDto>(Assert.IsType<InputConditionDto>(rules[1].When).Source).Button);
	}

	/// <summary>The other names, so that a script which is imported again keeps what the user has said about it.</summary>
	[Fact]
	public void AnImportAgain_KeepsTheIds()
	{
		var before = ProfileJson.Parse(With("test.needle", While("a", "1"), Along("b", "1", "2", $", \"when\": {Pressed}")));
		var now = ProfileJson.Parse(With("test.needle", Along("x", "3", "4", $", \"when\": {Pressed}"), While("y", "1")));

		Assert.Equal(["b", "a"], ImportPairing.Align(before, now).ValueOutputs!.Value[0].Rules!.Value.Select(static rule => rule.Id));
	}

	[Theory]
	[InlineData("", ".ShowAlong(")]
	[InlineData("more", "{ OnlyWhile = ")]
	public void AProfile_BecomesAScript(string more, string expected)
	{
		string[] rules = more.Length == 0 ? [Along("a", "1", "9")] : [While("b", "4"), Along("a", "1", "9", ", \"when\": { \"kind\": \"mode\", \"layer\": \"main\" }")];
		var schema = CustomTypes.All.Find("test.needle")!.Schema;
		var script = ProfileScript.Export(Load(With("test.needle", rules)), CustomKinds.FromSchemas([schema with { Code = "Needle" }]));
		var run = CompiledScript.Run(script.Text,
			"""
			[FollowsAxis]
			public sealed record Needle : OutputTarget<int>
			{
				public required string Name { get; init; }
				public override IOutputSink<int> CreateRuntimeSink(IOutputSinkContext context) => null!;
			}
			""");

		Assert.Contains(expected, script.Text, StringComparison.Ordinal);
		var output = Assert.Single(run.Shown);
		var all = ((System.Collections.IEnumerable)output.GetType().GetProperty("Rules")!.GetValue(output)!).Cast<object>().ToArray();
		Assert.Equal(rules.Length, all.Length);
		var along = all[^1];
		Assert.Equal((1, 9), (Get("Value"), Get("HighEnd")));
		Assert.Contains("X", Get("Along")!.ToString(), StringComparison.Ordinal);

		object? Get(string name) => along.GetType().GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.GetValue(along);
	}
}

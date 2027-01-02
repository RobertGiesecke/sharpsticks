namespace SharpSticks.Profiles;

// Ways to press a button, see PressSourceDto.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		//TODO: button.Tapped(…), .HeldFor(…), .PressedTwice(…), .PressedOnce(…), .Toggled() and .ToggledOrHeld(…).
		private IButtonSource ToPress(PressSourceDto press) => throw NotBuiltYet.Of($"The way to press “{press.How}”");
	}
}

namespace SharpSticks.Profiles;

// Ways to press a button, see PressSourceDto.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		//TODO: .Tapped(…), .HeldFor(…), .PressedTwice(…), .PressedOnce(…), .Toggled() and .ToggledOrHeld(…) behind Source(press.Source).
		private string Press(PressSourceDto press) => throw NotBuilt($"the way to press “{press.How}”");

		/// <summary>For what a script can say as soon as the library has it.</summary>
		private static NotWrittenException NotBuilt(string what) => new($"SharpSticks can't write {what} yet.");
	}
}

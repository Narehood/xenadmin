using System;
using Xunit;

namespace XenCenterLib.Tests
{
    public class NaturalCompareTests
    {
        [Theory]
        [InlineData(null, null, 0)]
        [InlineData(null, "", -1)]
        [InlineData("", "vm", -2)]
        [InlineData("vm", "VM", 0)]
        [InlineData("vm9", "vm02", -1)]
        [InlineData("vm19", "vm12", 7)]
        [InlineData("rack1z", "rack10", -1)]
        [InlineData("Rack12-vm9", "rack12-vm10", -1)]
        [InlineData("vm\u0669", "vm\u0661\u0660", -1)]
        [InlineData("vm1a", "vm\u0661b", '1' - '\u0661')]
        [InlineData("Hôte-😀-2", "Hôte-😀-10", -1)]
        public void PreservesNaturalOrderAndExactDifferences(string left, string right, int expected)
        {
            Assert.Equal(expected, StringUtility.NaturalCompare(left, right));
            Assert.Equal(-expected, StringUtility.NaturalCompare(right, left));
        }

        [CulturedFact(new[] { "en-US" })]
        public void WholeStringEquivalenceTakesPrecedenceOverCharacterDifferences()
        {
            Assert.Equal(0, StringUtility.NaturalCompare("café2", "cafe\u03012"));
        }

        [CulturedTheory(new[] { "en-US", "tr-TR" })]
        [InlineData("I", "i")]
        [InlineData("é", "z")]
        public void ComparesDifferingCharactersInCurrentCulture(string left, string right)
        {
            int difference = string.Compare(left, right, StringComparison.CurrentCultureIgnoreCase);
            Assert.Equal(difference == 0 ? 1 : difference,
                StringUtility.NaturalCompare("vm-" + left + "10", "vm-" + right + "2"));
        }

        [CulturedTheory(new[] { "en-US" })]
        [InlineData("-")]
        [InlineData("①")]
        public void DigitAndNonDigitDecideTheResultEvenWhenTheyCollateEqually(string nonDigit)
        {
            int difference = string.Compare("1", nonDigit, StringComparison.CurrentCultureIgnoreCase);
            Assert.Equal(difference, StringUtility.NaturalCompare("vm1b", "vm" + nonDigit + "a"));
        }
    }
}

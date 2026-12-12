using System.Globalization;
using StoryForge.App;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>
/// Every CLI number reads the invariant culture. The tests run under a culture
/// whose positive sign is not <c>+</c>, so a current-culture parse of
/// <c>"+2"</c> fails while the invariant parse must still read 2.
/// </summary>
public sealed class NumericArgumentCultureTests
{
    [Fact]
    public void The_shared_parser_reads_a_signed_integer() =>
        WithCulture(SignedCulture(), () =>
        {
            Assert.True(NumericArguments.TryParseInteger("+42", out var parsed));
            Assert.Equal(42, parsed);
        });

    [Fact]
    public void The_web_port_reads_a_signed_integer() =>
        WithCulture(SignedCulture(), () =>
        {
            var options = WebCommandOptions.Parse(new[] { "--port", "+8081" });

            Assert.Equal(8081, options.Port);
        });

    [Fact]
    public void An_unreadable_web_port_keeps_its_message() =>
        WithCulture(SignedCulture(), () =>
        {
            var exception = Assert.Throws<ArgumentException>(
                () => WebCommandOptions.Parse(new[] { "--port", "many" }));

            Assert.Contains("between 0 and 65535", exception.Message, StringComparison.Ordinal);
        });

    private static CultureInfo SignedCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        // Signs the invariant culture does not use: a current-culture parse of
        // "+2" or "-2", or one that ignores the invariant grammar, fails here.
        culture.NumberFormat.PositiveSign = "++";
        culture.NumberFormat.NegativeSign = "\u2212\u2212";
        return culture;
    }

    private static void WithCulture(CultureInfo culture, Action body)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            body();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}

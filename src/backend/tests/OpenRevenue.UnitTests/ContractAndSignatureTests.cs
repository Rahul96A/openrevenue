using OpenRevenue.Application.Features.PublicQuotes;
using OpenRevenue.Domain.Contracts;

namespace OpenRevenue.UnitTests;

public sealed class ContractAndSignatureTests
{
    [Fact]
    public void Twelve_month_term_ends_the_day_before_the_anniversary()
    {
        Assert.Equal(new DateOnly(2027, 2, 27), Contract.EndFor(new DateOnly(2026, 2, 28), 12));
        Assert.Equal(new DateOnly(2027, 1, 14), Contract.EndFor(new DateOnly(2026, 1, 15), 12));
    }

    [Fact]
    public void Rolling_to_the_next_term_starts_the_day_after_and_resets_alerts()
    {
        var contract = new Contract { Title = "T", StartDate = new DateOnly(2025, 6, 1), EndDate = new DateOnly(2026, 5, 31), RenewalAlert30At = DateTimeOffset.UtcNow };

        contract.RollToNextTerm();

        Assert.Equal((new DateOnly(2026, 6, 1), new DateOnly(2027, 5, 31)), (contract.StartDate, contract.EndDate));
        Assert.Null(contract.RenewalAlert30At);
        Assert.Equal(new DateOnly(2027, 5, 1), contract.NoticeDeadline);
        Assert.Equal(30, contract.DaysUntilEnd(new DateOnly(2027, 5, 1)));
    }

    [Theory]
    [InlineData("data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=", true)]
    [InlineData("data:image/jpeg;base64,iVBORw0KGgo=", false)]
    [InlineData("data:image/png;base64,bm90IGEgcG5nIGF0IGFsbCBidXQgbG9uZyBlbm91Z2ggdG8gcGFzcyB0aGUgc2l6ZSBjaGVjayBhbmQgbW9yZQ==", false)]
    [InlineData("data:image/png;base64,%%%", false)]
    [InlineData(null, false)]
    public void Only_real_png_data_urls_are_accepted(string? dataUrl, bool expected) =>
        Assert.Equal(expected, PublicQuoteRules.TryDecodePng(dataUrl, out _));

    [Theory]
    [InlineData("lKAh0emAcreQjoo07WjWfdce3klkX3fa", true)]
    [InlineData("short", false)]
    [InlineData("has spaces and is long enough to pass length", false)]
    [InlineData("../../etc/passwd-and-padding-padding", false)]
    public void Tokens_are_validated_before_any_query(string token, bool expected) =>
        Assert.Equal(expected, PublicQuoteRules.IsWellFormedToken(token));
}

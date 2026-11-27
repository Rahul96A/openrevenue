using System.Globalization;
using OpenRevenue.Application.Abstractions;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OpenRevenue.Infrastructure.Documents;

/// <summary>Branded invoice PDF (QuestPDF Community license).</summary>
internal sealed class QuestInvoicePdfRenderer : IInvoicePdfRenderer
{
    private const string Ink = "#0F172A";
    private const string Muted = "#64748B";
    private const string Rule = "#E2E8F0";

    static QuestInvoicePdfRenderer()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Render(InvoicePdfModel m)
    {
        var accent = m.AccentColor;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(40);
            page.DefaultTextStyle(t => t.FontSize(9.5f).FontColor(Ink));

            page.Header().Column(h =>
            {
                h.Item().Height(4).Background(accent);
                h.Item().PaddingTop(14).Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(m.TenantName).FontSize(18).Bold().FontColor(accent);
                        c.Item().Text("Invoice").FontSize(11).FontColor(Muted);
                    });
                    row.ConstantItem(210).AlignRight().Column(c =>
                    {
                        c.Item().AlignRight().Text(m.InvoiceNumber).Bold().FontSize(12);
                        c.Item().AlignRight().Text($"Issued {m.IssueDate:MMM d, yyyy}").FontColor(Muted);
                        c.Item().AlignRight().Text($"Due {m.DueDate:MMM d, yyyy}").Bold();
                        if (m.Status is "Paid" or "Void")
                        {
                            c.Item().AlignRight().PaddingTop(4).Text(m.Status.ToUpperInvariant()).Bold().FontColor(m.Status == "Paid" ? "#15803D" : "#B91C1C");
                        }
                    });
                });
            });

            page.Content().PaddingTop(18).Column(content =>
            {
                content.Spacing(14);
                content.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text("BILL TO").FontSize(7.5f).Bold().FontColor(Muted);
                        c.Item().PaddingTop(3).Text(m.CompanyName).Bold();
                        if (m.CompanyAddress is { } a) c.Item().Text(a).FontColor(Muted);
                        if (m.ContactName is { } n) c.Item().PaddingTop(2).Text(n);
                        if (m.ContactEmail is { } e) c.Item().Text(e).FontColor(Muted);
                    });
                    row.RelativeItem().AlignRight().Column(c =>
                    {
                        c.Item().AlignRight().Text("AMOUNT DUE").FontSize(7.5f).Bold().FontColor(Muted);
                        c.Item().AlignRight().PaddingTop(3).Text(Money(m.AmountDue, m.Currency)).FontSize(18).Bold().FontColor(accent);
                        if (m.SubscriptionNumber is { } s) c.Item().AlignRight().Text($"Subscription {s}").FontColor(Muted);
                    });
                });

                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn(5);
                        cols.RelativeColumn(1);
                        cols.RelativeColumn(1.6f);
                        cols.RelativeColumn(1.8f);
                    });
                    table.Header(h =>
                    {
                        foreach (var (label, right) in new[] { ("Description", false), ("Qty", true), ("Unit price", true), ("Amount", true) })
                        {
                            var cell = h.Cell().Background("#F1F5F9").PaddingVertical(6).PaddingHorizontal(6);
                            (right ? cell.AlignRight() : cell).Text(label).FontSize(8).Bold().FontColor(Muted);
                        }
                    });
                    foreach (var line in m.Lines)
                    {
                        table.Cell().Element(Row).Column(c =>
                        {
                            c.Item().Text(line.Description);
                        });
                        table.Cell().Element(Row).AlignRight().Text(line.Quantity.ToString("N0", CultureInfo.InvariantCulture));
                        table.Cell().Element(Row).AlignRight().Text(Money(line.UnitPrice, m.Currency));
                        table.Cell().Element(Row).AlignRight().Text(Money(line.Amount, m.Currency)).Bold();
                    }

                    static IContainer Row(IContainer cell) => cell.BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(7).PaddingHorizontal(6);
                });

                content.Item().AlignRight().Width(250).Column(t =>
                {
                    void Line(string label, string value, bool strong = false)
                    {
                        t.Item().PaddingVertical(2).Row(r =>
                        {
                            var l = r.RelativeItem().Text(label).FontColor(strong ? Ink : Muted);
                            var v = r.ConstantItem(120).AlignRight().Text(value);
                            if (strong)
                            {
                                l.Bold();
                                v.Bold().FontColor(accent);
                            }
                        });
                    }

                    Line("Subtotal", Money(m.Subtotal, m.Currency));
                    if (m.TaxName is not null)
                    {
                        Line($"{m.TaxName} ({m.TaxRatePercent:0.###}%{(m.TaxInclusive ? ", included" : "")})", Money(m.TaxTotal, m.Currency));
                    }

                    Line("Total", Money(m.Total, m.Currency));
                    if (m.CreditApplied > 0) Line("Credits applied", "− " + Money(m.CreditApplied, m.Currency));
                    if (m.AmountPaid > 0) Line("Payments received", "− " + Money(m.AmountPaid, m.Currency));
                    t.Item().PaddingTop(4).BorderTop(1).BorderColor(Rule);
                    Line("Amount due", Money(m.AmountDue, m.Currency), strong: true);
                });

                content.Item().Background("#F8FAFC").Padding(10).Column(pay =>
                {
                    pay.Item().Text("HOW TO PAY").FontSize(7.5f).Bold().FontColor(Muted);
                    pay.Item().PaddingTop(3).Text(m.PayUrl is { } url
                        ? $"Pay online by card: {url}"
                        : "Pay online by card from your customer portal, or by bank transfer quoting the invoice number.");
                    pay.Item().Text($"Payment terms: due {m.DueDate:MMMM d, yyyy}.").FontColor(Muted);
                });
            });

            page.Footer().BorderTop(0.5f).BorderColor(Rule).PaddingTop(6).Row(row =>
            {
                row.RelativeItem().Text(m.FooterText ?? $"{m.TenantName} · generated with OpenRevenue").FontSize(7.5f).FontColor(Muted);
                row.ConstantItem(80).AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(Muted));
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        })).GeneratePdf();
    }

    private static string Money(decimal amount, string currency) => $"{amount.ToString("N2", CultureInfo.InvariantCulture)} {currency}";
}

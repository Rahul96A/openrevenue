using System.Globalization;
using OpenRevenue.Application.Abstractions;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OpenRevenue.Infrastructure.Documents;

/// <summary>Branded quote PDF (QuestPDF, Community license). Remote logos are not fetched; the tenant name is used as the wordmark.</summary>
internal sealed class QuestQuotePdfRenderer : IQuotePdfRenderer
{
    private const string Ink = "#0F172A";
    private const string Muted = "#64748B";
    private const string Rule = "#E2E8F0";

    static QuestQuotePdfRenderer()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Render(QuotePdfModel model, SignatureCertificate? certificate = null)
    {
        var accent = model.AccentColor;
        var isFinal = model.Status is "Sent" or "Accepted";

        return Document.Create(document =>
        {
            document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(40);
            page.DefaultTextStyle(t => t.FontSize(9.5f).FontColor(Ink));

            page.Header().Column(header =>
            {
                header.Item().Height(4).Background(accent);
                header.Item().PaddingTop(14).Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(model.TenantName).FontSize(18).Bold().FontColor(accent);
                        c.Item().Text("Quote").FontSize(11).FontColor(Muted);
                    });
                    row.ConstantItem(200).AlignRight().Column(c =>
                    {
                        c.Item().AlignRight().Text($"{model.QuoteNumber} · version {model.Version}").Bold();
                        c.Item().AlignRight().Text($"Issued {model.IssuedOn:MMM d, yyyy}").FontColor(Muted);
                        c.Item().AlignRight().Text($"Valid until {model.ValidUntil:MMM d, yyyy}").FontColor(Muted);
                    });
                });
                if (!isFinal)
                {
                    header.Item().PaddingTop(8).Background("#FEF2F2").Padding(6)
                        .Text($"{model.Status.ToUpperInvariant()} — internal preview, not valid for acceptance").FontSize(8.5f).Bold().FontColor("#B91C1C");
                }
            });

            page.Content().PaddingTop(18).Column(content =>
            {
                content.Spacing(14);

                content.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text("PREPARED FOR").FontSize(7.5f).Bold().FontColor(Muted);
                        c.Item().PaddingTop(3).Text(model.CompanyName).Bold();
                        if (model.CompanyAddress is { } address) c.Item().Text(address).FontColor(Muted);
                        if (model.ContactName is { } contact) c.Item().PaddingTop(2).Text(contact);
                        if (model.ContactEmail is { } email) c.Item().Text(email).FontColor(Muted);
                    });
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text("PREPARED BY").FontSize(7.5f).Bold().FontColor(Muted);
                        c.Item().PaddingTop(3).Text(model.PreparedBy ?? model.TenantName).Bold();
                        c.Item().Text(model.TenantName).FontColor(Muted);
                    });
                });

                content.Item().Column(c =>
                {
                    c.Item().Text(model.Title).FontSize(14).Bold();
                    if (model.HeaderText is { } intro) c.Item().PaddingTop(4).Text(intro).FontColor(Muted);
                });

                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(4);
                        columns.RelativeColumn(1);
                        columns.RelativeColumn(1.6f);
                        columns.RelativeColumn(1.1f);
                        columns.RelativeColumn(1.8f);
                    });

                    table.Header(h =>
                    {
                        foreach (var (label, right) in new[] { ("Item", false), ("Qty", true), ("Unit price", true), ("Discount", true), ("Amount", true) })
                        {
                            var cell = h.Cell().Background("#F1F5F9").PaddingVertical(6).PaddingHorizontal(6);
                            (right ? cell.AlignRight() : cell).Text(label).FontSize(8).Bold().FontColor(Muted);
                        }
                    });

                    foreach (var line in model.Lines)
                    {
                        table.Cell().Element(Row).Column(c =>
                        {
                            c.Item().Text(line.Name).Bold();
                            if (!string.IsNullOrWhiteSpace(line.Description)) c.Item().Text(line.Description).FontSize(8.5f).FontColor(Muted);
                            c.Item().Text($"{line.Sku} · {line.Cadence}").FontSize(7.5f).FontColor(Muted);
                        });
                        table.Cell().Element(Row).AlignRight().Text($"{line.Quantity:N0} {line.UnitLabel}");
                        table.Cell().Element(Row).AlignRight().Text(Money(line.ListUnitPrice, model.Currency));
                        table.Cell().Element(Row).AlignRight().Text(line.DiscountPercent > 0 ? $"{line.DiscountPercent:0.##}%" : "—");
                        table.Cell().Element(Row).AlignRight().Column(c =>
                        {
                            c.Item().AlignRight().Text(Money(line.NetAmount, model.Currency)).Bold();
                            c.Item().AlignRight().Text(line.Cadence).FontSize(7.5f).FontColor(Muted);
                        });
                    }

                    static IContainer Row(IContainer cell) => cell.BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(7).PaddingHorizontal(6);
                });

                content.Item().AlignRight().Width(250).Column(totals =>
                {
                    void Line(string label, string value, bool strong = false)
                    {
                        totals.Item().PaddingVertical(2).Row(r =>
                        {
                            var l = r.RelativeItem().Text(label).FontColor(strong ? Ink : Muted);
                            var v = r.ConstantItem(120).AlignRight().Text(value);
                            if (strong)
                            {
                                l.Bold();
                                v.Bold().FontSize(12).FontColor(accent);
                            }
                        });
                    }

                    Line("List price (first year)", Money(model.ListTotal, model.Currency));
                    if (model.DiscountTotal > 0) Line("Discount", "− " + Money(model.DiscountTotal, model.Currency));
                    if (model.RecurringAnnualTotal > 0) Line("Recurring (annualized)", Money(model.RecurringAnnualTotal, model.Currency));
                    if (model.OneTimeTotal > 0) Line("One-time fees", Money(model.OneTimeTotal, model.Currency));
                    totals.Item().PaddingTop(4).BorderTop(1).BorderColor(Rule);
                    Line("Total (first year)", Money(model.Total, model.Currency), strong: true);
                    totals.Item().AlignRight().Text("Taxes, if applicable, are added at invoicing.").FontSize(7.5f).FontColor(Muted);
                });

                if (!string.IsNullOrWhiteSpace(model.Terms))
                {
                    content.Item().Column(c =>
                    {
                        c.Item().Text("TERMS").FontSize(7.5f).Bold().FontColor(Muted);
                        c.Item().PaddingTop(3).Text(model.Terms).FontSize(8.5f);
                    });
                }

                if (!string.IsNullOrWhiteSpace(model.Notes))
                {
                    content.Item().Column(c =>
                    {
                        c.Item().Text("NOTES").FontSize(7.5f).Bold().FontColor(Muted);
                        c.Item().PaddingTop(3).Text(model.Notes).FontSize(8.5f);
                    });
                }
            });

            page.Footer().BorderTop(0.5f).BorderColor(Rule).PaddingTop(6).Row(row =>
            {
                row.RelativeItem().Text(model.FooterText ?? $"{model.TenantName} · generated with OpenRevenue").FontSize(7.5f).FontColor(Muted);
                row.ConstantItem(80).AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(Muted));
                    t.Span("Page ");
                    t.CurrentPageNumber();
                    t.Span(" of ");
                    t.TotalPages();
                });
            });
        });

            if (certificate is not null)
            {
                document.Page(page => CertificatePage(page, model, certificate));
            }
        }).GeneratePdf();
    }

/// <summary>Signature certificate: the evidence that ties the signer to the exact document they accepted.</summary>
    private static void CertificatePage(PageDescriptor page, QuotePdfModel model, SignatureCertificate c)
    {
        page.Size(PageSizes.A4);
        page.Margin(40);
        page.DefaultTextStyle(t => t.FontSize(9.5f).FontColor(Ink));

        page.Header().Column(h =>
        {
            h.Item().Height(4).Background(model.AccentColor);
            h.Item().PaddingTop(14).Text("Signature certificate").FontSize(18).Bold().FontColor(model.AccentColor);
            h.Item().Text($"{c.QuoteNumber} · version {c.Version} · contract {c.ContractNumber}").FontColor(Muted);
        });

        page.Content().PaddingTop(20).Column(content =>
        {
            content.Spacing(16);

            content.Item().Border(0.5f).BorderColor(Rule).Padding(16).Column(sig =>
            {
                sig.Item().Text("SIGNATURE").FontSize(7.5f).Bold().FontColor(Muted);
                sig.Item().PaddingTop(8).Height(70).AlignMiddle().Element(area =>
                {
                    if (c.DrawnImagePng is { Length: > 0 } png)
                    {
                        area.Image(png).FitArea();
                    }
                    else
                    {
                        area.Text(c.TypedName ?? c.SignerName).FontSize(26).Italic().FontColor("#1E3A8A");
                    }
                });
                sig.Item().BorderTop(0.5f).BorderColor(Rule).PaddingTop(4)
                    .Text($"{c.SignerName} <{c.SignerEmail}>").Bold();
            });

            content.Item().Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.ConstantColumn(150);
                    cols.RelativeColumn();
                });

                void Row(string label, string value)
                {
                    table.Cell().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(5).Text(label).FontColor(Muted);
                    table.Cell().BorderBottom(0.5f).BorderColor(Rule).PaddingVertical(5).Text(value);
                }

                Row("Signed at (UTC)", c.SignedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss UTC", CultureInfo.InvariantCulture));
                Row("Method", c.Method == "Drawn" ? "Drawn signature" : "Typed signature");
                Row("Signer", $"{c.SignerName} ({c.SignerEmail})");
                Row("IP address", c.IpAddress ?? "not recorded");
                Row("Browser", c.UserAgent ?? "not recorded");
                Row("Company", model.CompanyName);
                Row("Document", $"{c.QuoteNumber} v{c.Version} — {model.Title}");
                Row("Document SHA-256", c.DocumentSha256);
            });

            content.Item().Column(consent =>
            {
                consent.Item().Text("CONSENT").FontSize(7.5f).Bold().FontColor(Muted);
                consent.Item().PaddingTop(3).Text(c.ConsentText).FontSize(8.5f);
            });

            content.Item().Background("#FFFBEB").Padding(10).Text(
                    "Demo e-signature: OpenRevenue records the evidence above but is not a certified or qualified e-signature provider. " +
                    "The SHA-256 fingerprint identifies the exact quote PDF the signer accepted (pages before this certificate).")
                .FontSize(8).FontColor("#92400E");
        });

        page.Footer().BorderTop(0.5f).BorderColor(Rule).PaddingTop(6)
            .Text($"{model.TenantName} · signature certificate generated by OpenRevenue").FontSize(7.5f).FontColor(Muted);
    }

    private static string Money(decimal amount, string currency) =>
        $"{amount.ToString("N2", CultureInfo.InvariantCulture)} {currency}";
}

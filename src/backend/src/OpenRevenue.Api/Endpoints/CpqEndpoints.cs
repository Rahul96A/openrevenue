using Microsoft.AspNetCore.Http.HttpResults;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Catalog;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Api.Endpoints;

/// <summary>Catalog (products, price books, guardrails, templates) and quote workflow endpoints.</summary>
public static class CpqEndpoints
{
    public static IEndpointRouteBuilder MapCpqEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(Policies.Staff);
        MapCatalog(api);
        MapQuotes(api);
        return app;
    }

    private static void MapCatalog(RouteGroupBuilder api)
    {
        var products = api.MapGroup("/products").WithTags("Catalog");
        products.MapGet("/", async Task<Ok<IReadOnlyList<ProductDto>>> (string? search, bool? includeInactive, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListProductsQuery(search, includeInactive ?? false), ct)))
            .WithName("ListProducts");
        products.MapPost("/", async Task<Created<ProductDto>> (ProductInput input, ISender s, CancellationToken ct) =>
            {
                var product = await s.SendAsync(new CreateProductCommand(input), ct);
                return TypedResults.Created($"/api/products/{product.Id}", product);
            })
            .RequireAuthorization(Policies.Finance).WithName("CreateProduct").ProducesValidationProblem().ProducesProblem(422);
        products.MapPut("/{id:guid}", async Task<Ok<ProductDto>> (Guid id, ProductInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdateProductCommand(id, input), ct)))
            .RequireAuthorization(Policies.Finance).WithName("UpdateProduct").ProducesValidationProblem().ProducesProblem(422);

        var books = api.MapGroup("/price-books").WithTags("Catalog");
        books.MapGet("/", async Task<Ok<IReadOnlyList<PriceBookDto>>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListPriceBooksQuery(), ct)))
            .WithName("ListPriceBooks");
        books.MapGet("/{id:guid}", async Task<Ok<PriceBookDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetPriceBookQuery(id), ct)))
            .WithName("GetPriceBook").ProducesProblem(404);
        books.MapPost("/", async Task<Created<PriceBookDetailDto>> (PriceBookInput input, ISender s, CancellationToken ct) =>
            {
                var book = await s.SendAsync(new CreatePriceBookCommand(input), ct);
                return TypedResults.Created($"/api/price-books/{book.PriceBook.Id}", book);
            })
            .RequireAuthorization(Policies.Finance).WithName("CreatePriceBook").ProducesValidationProblem();
        books.MapPut("/{id:guid}", async Task<Ok<PriceBookDetailDto>> (Guid id, PriceBookInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdatePriceBookCommand(id, input), ct)))
            .RequireAuthorization(Policies.Finance).WithName("UpdatePriceBook").ProducesValidationProblem().ProducesProblem(422);
        books.MapPut("/{id:guid}/entries/{productId:guid}", async Task<Ok<PriceBookDetailDto>> (
                    Guid id, Guid productId, PriceBookEntryInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpsertPriceBookEntryCommand(id, productId, input), ct)))
            .RequireAuthorization(Policies.Finance).WithName("UpsertPriceBookEntry")
            .WithSummary("Set a product's price (flat, volume or graduated tiers) in a price book").ProducesValidationProblem();
        books.MapDelete("/{id:guid}/entries/{productId:guid}", async Task<Ok<PriceBookDetailDto>> (Guid id, Guid productId, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new RemovePriceBookEntryCommand(id, productId), ct)))
            .RequireAuthorization(Policies.Finance).WithName("RemovePriceBookEntry").ProducesProblem(404);

        var rules = api.MapGroup("/discount-rules").WithTags("Catalog");
        rules.MapGet("/", async Task<Ok<IReadOnlyList<DiscountRuleDto>>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListDiscountRulesQuery(), ct)))
            .WithName("ListDiscountRules");
        rules.MapPost("/", async Task<Created<DiscountRuleDto>> (DiscountRuleInput input, ISender s, CancellationToken ct) =>
            {
                var rule = await s.SendAsync(new CreateDiscountRuleCommand(input), ct);
                return TypedResults.Created($"/api/discount-rules/{rule.Id}", rule);
            })
            .RequireAuthorization(Policies.Finance).WithName("CreateDiscountRule").ProducesValidationProblem();
        rules.MapPut("/{id:guid}", async Task<Ok<DiscountRuleDto>> (Guid id, DiscountRuleInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdateDiscountRuleCommand(id, input), ct)))
            .RequireAuthorization(Policies.Finance).WithName("UpdateDiscountRule").ProducesValidationProblem();
        rules.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender s, CancellationToken ct) =>
            {
                await s.SendAsync(new DeleteDiscountRuleCommand(id), ct);
                return TypedResults.NoContent();
            })
            .RequireAuthorization(Policies.Finance).WithName("DeleteDiscountRule").ProducesProblem(404);

        var templates = api.MapGroup("/quote-templates").WithTags("Catalog");
        templates.MapGet("/", async Task<Ok<IReadOnlyList<QuoteTemplateDto>>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListQuoteTemplatesQuery(), ct)))
            .WithName("ListQuoteTemplates");
        templates.MapPost("/", async Task<Created<QuoteTemplateDto>> (QuoteTemplateInput input, ISender s, CancellationToken ct) =>
            {
                var template = await s.SendAsync(new CreateQuoteTemplateCommand(input), ct);
                return TypedResults.Created($"/api/quote-templates/{template.Id}", template);
            })
            .RequireAuthorization(Policies.Admin).WithName("CreateQuoteTemplate").ProducesValidationProblem();
        templates.MapPut("/{id:guid}", async Task<Ok<QuoteTemplateDto>> (Guid id, QuoteTemplateInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdateQuoteTemplateCommand(id, input), ct)))
            .RequireAuthorization(Policies.Admin).WithName("UpdateQuoteTemplate").ProducesValidationProblem().ProducesProblem(422);
    }

    private static void MapQuotes(RouteGroupBuilder api)
    {
        var quotes = api.MapGroup("/quotes").WithTags("Quotes");

        quotes.MapGet("/", async Task<Ok<PagedResult<QuoteSummaryDto>>> (
                    string? search, QuoteStatus? status, Guid? ownerId, Guid? dealId, bool? includeSuperseded, int? page, int? pageSize,
                    ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListQuotesQuery(search, status, ownerId, dealId, includeSuperseded ?? false, page, pageSize), ct)))
            .WithName("ListQuotes");

        quotes.MapGet("/{id:guid}", async Task<Ok<QuoteDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetQuoteQuery(id), ct)))
            .WithName("GetQuote").ProducesProblem(404);

        quotes.MapPost("/", async Task<Created<QuoteDetailDto>> (CreateQuoteRequest request, ISender s, CancellationToken ct) =>
            {
                var quote = await s.SendAsync(new CreateQuoteCommand(request), ct);
                return TypedResults.Created($"/api/quotes/{quote.Summary.Id}", quote);
            })
            .RequireAuthorization(Policies.Sales).WithName("CreateQuote").WithSummary("Create a draft quote (v1) for a deal")
            .ProducesProblem(404).ProducesProblem(422);

        quotes.MapPut("/{id:guid}", async Task<Ok<QuoteDetailDto>> (Guid id, UpdateQuoteRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdateQuoteCommand(id, request), ct)))
            .RequireAuthorization(Policies.Sales).WithName("UpdateQuote").WithSummary("Save a draft: header and lines (priced on the server)")
            .ProducesValidationProblem().ProducesProblem(422);

        quotes.MapPost("/{id:guid}/preview", async Task<Ok<QuotePreviewDto>> (Guid id, UpdateQuoteRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new PreviewQuoteQuery(id, request), ct)))
            .RequireAuthorization(Policies.Sales).WithName("PreviewQuote").WithSummary("Price unsaved changes and evaluate guardrails without saving")
            .ProducesValidationProblem().ProducesProblem(422);

        quotes.MapPost("/{id:guid}/submit", async Task<Ok<QuoteDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SubmitQuoteCommand(id), ct)))
            .RequireAuthorization(Policies.Sales).WithName("SubmitQuote").WithSummary("Submit for approval (auto-approves within guardrails)")
            .ProducesProblem(422);

        quotes.MapPost("/{id:guid}/approvals/{approvalId:guid}/approve", async Task<Ok<QuoteDetailDto>> (
                    Guid id, Guid approvalId, ApprovalDecisionRequest body, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new DecideApprovalCommand(id, approvalId, true, body.Comment), ct)))
            .WithName("ApproveQuote").ProducesProblem(403).ProducesProblem(422);

        quotes.MapPost("/{id:guid}/approvals/{approvalId:guid}/reject", async Task<Ok<QuoteDetailDto>> (
                    Guid id, Guid approvalId, ApprovalDecisionRequest body, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new DecideApprovalCommand(id, approvalId, false, body.Comment), ct)))
            .WithName("RejectQuote").ProducesValidationProblem().ProducesProblem(403).ProducesProblem(422);

        quotes.MapPost("/{id:guid}/send", async Task<Ok<QuoteDetailDto>> (Guid id, SendQuoteRequest? request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SendQuoteCommand(id, request?.CoverNote), ct)))
            .RequireAuthorization(Policies.Sales).WithName("SendQuote").WithSummary("Email the quote link to the recipient (creates the public link)")
            .ProducesProblem(422);

        quotes.MapPost("/{id:guid}/revise", async Task<Ok<QuoteDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ReviseQuoteCommand(id), ct)))
            .RequireAuthorization(Policies.Sales).WithName("ReviseQuote").WithSummary("Create the next version as an editable draft")
            .ProducesProblem(422);

        quotes.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender s, CancellationToken ct) =>
            {
                await s.SendAsync(new DeleteQuoteCommand(id), ct);
                return TypedResults.NoContent();
            })
            .RequireAuthorization(Policies.Sales).WithName("DeleteQuote").ProducesProblem(422);

        quotes.MapGet("/{id:guid}/diff", async Task<Ok<QuoteDiffDto>> (Guid id, Guid? against, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetQuoteDiffQuery(id, against), ct)))
            .WithName("GetQuoteDiff").WithSummary("Compare a version with the previous one (or another version)").ProducesProblem(422);

        quotes.MapGet("/{id:guid}/pdf", async Task<FileContentHttpResult> (Guid id, ISender s, CancellationToken ct) =>
            {
                var file = await s.SendAsync(new GetQuotePdfQuery(id), ct);
                return TypedResults.File(file.Content, "application/pdf", file.FileName);
            })
            .WithName("GetQuotePdf").WithSummary("Download the branded quote PDF").ProducesProblem(404);

        api.MapGet("/approvals/pending", async Task<Ok<IReadOnlyList<PendingApprovalDto>>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListPendingApprovalsQuery(), ct)))
            .WithTags("Quotes").WithName("ListPendingApprovals").WithSummary("Approval steps waiting on the signed-in user's role");
    }
}

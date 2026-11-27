using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Application.Features.Catalog;

// ---------------------------------------------------------------- DTOs

public sealed record ProductDto(
    Guid Id, string Sku, string Name, string? Description, ProductType Type, BillingPeriod? BillingPeriod,
    string Unit, string? Category, bool IsActive);

public sealed record ProductInput(
    string Sku, string Name, string? Description, ProductType Type, BillingPeriod? BillingPeriod,
    string Unit, string? Category, bool IsActive);

public sealed record PriceTierDto(int FromQuantity, int? UpTo, decimal UnitPrice);

public sealed record PriceBookEntryDto(
    Guid Id, Guid ProductId, string Sku, string ProductName, ProductType ProductType, BillingPeriod? BillingPeriod,
    string Unit, bool ProductIsActive, PricingModel PricingModel, decimal UnitPrice, IReadOnlyList<PriceTierDto> Tiers);

public sealed record PriceBookDto(Guid Id, string Name, string Currency, string? Description, bool IsDefault, bool IsActive, int EntryCount);

public sealed record PriceBookDetailDto(PriceBookDto PriceBook, IReadOnlyList<PriceBookEntryDto> Entries);

public sealed record PriceBookInput(string Name, string Currency, string? Description, bool IsDefault, bool IsActive);

public sealed record PriceBookEntryInput(PricingModel PricingModel, decimal UnitPrice, IReadOnlyList<PriceTierDto>? Tiers);

public sealed record DiscountRuleDto(
    Guid Id, string Name, GuardrailMetric Metric, decimal Threshold, GuardrailAction Action, string? ApproverRole, int Step, bool IsActive);

public sealed record DiscountRuleInput(
    string Name, GuardrailMetric Metric, decimal Threshold, GuardrailAction Action, string? ApproverRole, int Step, bool IsActive);

public sealed record QuoteTemplateDto(
    Guid Id, string Name, string? AccentColor, string? LogoUrl, string? HeaderText, string? FooterText, string? DefaultTerms, bool IsDefault);

public sealed record QuoteTemplateInput(
    string Name, string? AccentColor, string? LogoUrl, string? HeaderText, string? FooterText, string? DefaultTerms, bool IsDefault);

// ---------------------------------------------------------------- Requests

public sealed record ListProductsQuery(string? Search, bool IncludeInactive) : IRequest<IReadOnlyList<ProductDto>>;
public sealed record CreateProductCommand(ProductInput Input) : IRequest<ProductDto>;
public sealed record UpdateProductCommand(Guid Id, ProductInput Input) : IRequest<ProductDto>;

public sealed record ListPriceBooksQuery : IRequest<IReadOnlyList<PriceBookDto>>;
public sealed record GetPriceBookQuery(Guid Id) : IRequest<PriceBookDetailDto>;
public sealed record CreatePriceBookCommand(PriceBookInput Input) : IRequest<PriceBookDetailDto>;
public sealed record UpdatePriceBookCommand(Guid Id, PriceBookInput Input) : IRequest<PriceBookDetailDto>;
public sealed record UpsertPriceBookEntryCommand(Guid PriceBookId, Guid ProductId, PriceBookEntryInput Input) : IRequest<PriceBookDetailDto>;
public sealed record RemovePriceBookEntryCommand(Guid PriceBookId, Guid ProductId) : IRequest<PriceBookDetailDto>;

public sealed record ListDiscountRulesQuery : IRequest<IReadOnlyList<DiscountRuleDto>>;
public sealed record CreateDiscountRuleCommand(DiscountRuleInput Input) : IRequest<DiscountRuleDto>;
public sealed record UpdateDiscountRuleCommand(Guid Id, DiscountRuleInput Input) : IRequest<DiscountRuleDto>;
public sealed record DeleteDiscountRuleCommand(Guid Id) : IRequest<bool>;

public sealed record ListQuoteTemplatesQuery : IRequest<IReadOnlyList<QuoteTemplateDto>>;
public sealed record CreateQuoteTemplateCommand(QuoteTemplateInput Input) : IRequest<QuoteTemplateDto>;
public sealed record UpdateQuoteTemplateCommand(Guid Id, QuoteTemplateInput Input) : IRequest<QuoteTemplateDto>;

// ---------------------------------------------------------------- Validation

public sealed class ProductInputValidator : AbstractValidator<ProductInput>
{
    public ProductInputValidator()
    {
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(64).Matches("^[A-Za-z0-9._-]+$").WithMessage("SKU may contain letters, digits, dot, dash and underscore.");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.BillingPeriod).NotNull().IsInEnum().When(x => x.Type == ProductType.Recurring)
            .WithMessage("Recurring products need a billing period.");
        RuleFor(x => x.BillingPeriod).Null().When(x => x.Type == ProductType.OneTime)
            .WithMessage("One-time products don't have a billing period.");
        RuleFor(x => x.Unit).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Category).MaximumLength(60);
    }
}

public sealed class CreateProductCommandValidator : AbstractValidator<CreateProductCommand>
{
    public CreateProductCommandValidator() => RuleFor(x => x.Input).SetValidator(new ProductInputValidator());
}

public sealed class UpdateProductCommandValidator : AbstractValidator<UpdateProductCommand>
{
    public UpdateProductCommandValidator() => RuleFor(x => x.Input).SetValidator(new ProductInputValidator());
}

public sealed class PriceBookInputValidator : AbstractValidator<PriceBookInput>
{
    public PriceBookInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Currency).NotEmpty().Length(3).Matches("^[A-Za-z]{3}$");
        RuleFor(x => x.Description).MaximumLength(500);
        RuleFor(x => x.IsActive).Equal(true).When(x => x.IsDefault).WithMessage("The default price book must be active.");
    }
}

public sealed class CreatePriceBookCommandValidator : AbstractValidator<CreatePriceBookCommand>
{
    public CreatePriceBookCommandValidator() => RuleFor(x => x.Input).SetValidator(new PriceBookInputValidator());
}

public sealed class UpdatePriceBookCommandValidator : AbstractValidator<UpdatePriceBookCommand>
{
    public UpdatePriceBookCommandValidator() => RuleFor(x => x.Input).SetValidator(new PriceBookInputValidator());
}

public sealed class UpsertPriceBookEntryCommandValidator : AbstractValidator<UpsertPriceBookEntryCommand>
{
    public UpsertPriceBookEntryCommandValidator()
    {
        RuleFor(x => x.Input.PricingModel).IsInEnum();
        RuleFor(x => x.Input.UnitPrice).GreaterThanOrEqualTo(0).LessThan(100_000_000);
        RuleFor(x => x.Input)
            .Must(i => i.PricingModel == PricingModel.Flat ||
                       PricingEngine.ValidateTiers(Tiers(i)) is null)
            .WithName("tiers")
            .WithMessage(x => PricingEngine.ValidateTiers(Tiers(x.Input)) ?? "Invalid tiers.");
    }

    internal static List<PriceTier> Tiers(PriceBookEntryInput input) =>
        (input.Tiers ?? []).Select(t => new PriceTier { FromQuantity = t.FromQuantity, UpTo = t.UpTo, UnitPrice = t.UnitPrice }).ToList();
}

public sealed class DiscountRuleInputValidator : AbstractValidator<DiscountRuleInput>
{
    private static readonly string[] ApproverRoles = [Roles.Finance, Roles.Admin];

    public DiscountRuleInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Metric).IsInEnum();
        RuleFor(x => x.Action).IsInEnum();
        RuleFor(x => x.Threshold).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Threshold).LessThanOrEqualTo(100).When(x => x.Metric == GuardrailMetric.DiscountPercent);
        RuleFor(x => x.ApproverRole).Must(r => r is not null && ApproverRoles.Contains(r))
            .When(x => x.Action == GuardrailAction.RequireApproval)
            .WithMessage("Approvals must be assigned to Finance or Admin.");
        RuleFor(x => x.Step).InclusiveBetween(1, 5);
    }
}

public sealed class CreateDiscountRuleCommandValidator : AbstractValidator<CreateDiscountRuleCommand>
{
    public CreateDiscountRuleCommandValidator() => RuleFor(x => x.Input).SetValidator(new DiscountRuleInputValidator());
}

public sealed class UpdateDiscountRuleCommandValidator : AbstractValidator<UpdateDiscountRuleCommand>
{
    public UpdateDiscountRuleCommandValidator() => RuleFor(x => x.Input).SetValidator(new DiscountRuleInputValidator());
}

public sealed class QuoteTemplateInputValidator : AbstractValidator<QuoteTemplateInput>
{
    public QuoteTemplateInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.AccentColor).Matches("^#[0-9A-Fa-f]{6}$").When(x => !string.IsNullOrWhiteSpace(x.AccentColor))
            .WithMessage("Use a hex color like #0F766E.");
        RuleFor(x => x.LogoUrl).MaximumLength(2048)
            .Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == "https")
            .When(x => !string.IsNullOrWhiteSpace(x.LogoUrl)).WithMessage("Logo URL must be an https:// URL.");
        RuleFor(x => x.HeaderText).MaximumLength(2000);
        RuleFor(x => x.FooterText).MaximumLength(2000);
        RuleFor(x => x.DefaultTerms).MaximumLength(8000);
    }
}

public sealed class CreateQuoteTemplateCommandValidator : AbstractValidator<CreateQuoteTemplateCommand>
{
    public CreateQuoteTemplateCommandValidator() => RuleFor(x => x.Input).SetValidator(new QuoteTemplateInputValidator());
}

public sealed class UpdateQuoteTemplateCommandValidator : AbstractValidator<UpdateQuoteTemplateCommand>
{
    public UpdateQuoteTemplateCommandValidator() => RuleFor(x => x.Input).SetValidator(new QuoteTemplateInputValidator());
}

// ---------------------------------------------------------------- Handlers

internal static class CatalogMapping
{
    public static ProductDto ToDto(this Product p) =>
        new(p.Id, p.Sku, p.Name, p.Description, p.Type, p.BillingPeriod, p.Unit, p.Category, p.IsActive);

    public static DiscountRuleDto ToDto(this DiscountRule r) =>
        new(r.Id, r.Name, r.Metric, r.Threshold, r.Action, r.ApproverRole, r.Step, r.IsActive);

    public static QuoteTemplateDto ToDto(this QuoteTemplate t) =>
        new(t.Id, t.Name, t.AccentColor, t.LogoUrl, t.HeaderText, t.FooterText, t.DefaultTerms, t.IsDefault);

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

internal sealed class ProductHandlers(IAppDbContext db) :
    IRequestHandler<ListProductsQuery, IReadOnlyList<ProductDto>>,
    IRequestHandler<CreateProductCommand, ProductDto>,
    IRequestHandler<UpdateProductCommand, ProductDto>
{
    public async Task<IReadOnlyList<ProductDto>> HandleAsync(ListProductsQuery request, CancellationToken cancellationToken)
    {
        var query = db.Products.AsNoTracking();
        if (!request.IncludeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        if (Common.Paging.NormalizeSearch(request.Search) is { } term)
        {
            query = query.Where(p => p.Name.ToLower().Contains(term) || p.Sku.ToLower().Contains(term));
        }

        // Type is stored as text; "Recurring" sorts after "OneTime", so descending lists subscriptions first.
        var products = await query.OrderByDescending(p => p.Type).ThenBy(p => p.Category).ThenBy(p => p.Name).ToListAsync(cancellationToken);
        return products.Select(p => p.ToDto()).ToList();
    }

    public async Task<ProductDto> HandleAsync(CreateProductCommand request, CancellationToken cancellationToken)
    {
        await EnsureUniqueSkuAsync(request.Input.Sku, null, cancellationToken);
        var product = new Product { Sku = request.Input.Sku, Name = request.Input.Name };
        Apply(product, request.Input);
        db.Products.Add(product);
        await db.SaveChangesAsync(cancellationToken);
        return product.ToDto();
    }

    public async Task<ProductDto> HandleAsync(UpdateProductCommand request, CancellationToken cancellationToken)
    {
        var product = await db.Products.SingleOrDefaultAsync(p => p.Id == request.Id, cancellationToken)
                      ?? throw new NotFoundException("Product", request.Id);
        await EnsureUniqueSkuAsync(request.Input.Sku, product.Id, cancellationToken);
        if (product.Type != request.Input.Type || product.BillingPeriod != request.Input.BillingPeriod)
        {
            var used = await db.QuoteLineItems.AnyAsync(l => l.ProductId == product.Id, cancellationToken);
            if (used)
            {
                throw new BusinessRuleException("product_in_use", "Type and billing period can't change once the product is on a quote. Create a new product instead.");
            }
        }

        Apply(product, request.Input);
        await db.SaveChangesAsync(cancellationToken);
        return product.ToDto();
    }

    private async Task EnsureUniqueSkuAsync(string sku, Guid? exceptId, CancellationToken ct)
    {
        var normalized = sku.Trim().ToUpperInvariant();
        if (await db.Products.AnyAsync(p => p.Sku == normalized && p.Id != exceptId, ct))
        {
            throw new BusinessRuleException("duplicate_sku", $"SKU {normalized} already exists.");
        }
    }

    private static void Apply(Product product, ProductInput input)
    {
        product.Sku = input.Sku.Trim().ToUpperInvariant();
        product.Name = input.Name.Trim();
        product.Description = CatalogMapping.Clean(input.Description);
        product.Type = input.Type;
        product.BillingPeriod = input.Type == ProductType.Recurring ? input.BillingPeriod : null;
        product.Unit = input.Unit.Trim().ToLowerInvariant();
        product.Category = CatalogMapping.Clean(input.Category);
        product.IsActive = input.IsActive;
    }
}

internal sealed class PriceBookHandlers(IAppDbContext db, ISender sender) :
    IRequestHandler<ListPriceBooksQuery, IReadOnlyList<PriceBookDto>>,
    IRequestHandler<GetPriceBookQuery, PriceBookDetailDto>,
    IRequestHandler<CreatePriceBookCommand, PriceBookDetailDto>,
    IRequestHandler<UpdatePriceBookCommand, PriceBookDetailDto>,
    IRequestHandler<UpsertPriceBookEntryCommand, PriceBookDetailDto>,
    IRequestHandler<RemovePriceBookEntryCommand, PriceBookDetailDto>
{
    public async Task<IReadOnlyList<PriceBookDto>> HandleAsync(ListPriceBooksQuery request, CancellationToken cancellationToken) =>
        await db.PriceBooks.AsNoTracking()
            .OrderByDescending(p => p.IsDefault).ThenBy(p => p.Name)
            .Select(p => new PriceBookDto(p.Id, p.Name, p.Currency, p.Description, p.IsDefault, p.IsActive, p.Entries.Count))
            .ToListAsync(cancellationToken);

    public async Task<PriceBookDetailDto> HandleAsync(GetPriceBookQuery request, CancellationToken cancellationToken)
    {
        var book = await db.PriceBooks.AsNoTracking()
                       .Where(p => p.Id == request.Id)
                       .Select(p => new PriceBookDto(p.Id, p.Name, p.Currency, p.Description, p.IsDefault, p.IsActive, p.Entries.Count))
                       .SingleOrDefaultAsync(cancellationToken)
                   ?? throw new NotFoundException("Price book", request.Id);

        var entries = await db.PriceBookEntries.AsNoTracking()
            .Where(e => e.PriceBookId == request.Id)
            .Include(e => e.Product)
            .OrderByDescending(e => e.Product!.Type).ThenBy(e => e.Product!.Name)
            .ToListAsync(cancellationToken);

        return new PriceBookDetailDto(book, entries.Select(e => new PriceBookEntryDto(
            e.Id, e.ProductId, e.Product!.Sku, e.Product.Name, e.Product.Type, e.Product.BillingPeriod, e.Product.Unit,
            e.Product.IsActive, e.PricingModel, e.UnitPrice,
            e.Tiers.OrderBy(t => t.FromQuantity).Select(t => new PriceTierDto(t.FromQuantity, t.UpTo, t.UnitPrice)).ToList())).ToList());
    }

    public async Task<PriceBookDetailDto> HandleAsync(CreatePriceBookCommand request, CancellationToken cancellationToken)
    {
        var book = new PriceBook { Name = request.Input.Name.Trim() };
        await ApplyAsync(book, request.Input, cancellationToken);
        db.PriceBooks.Add(book);
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetPriceBookQuery(book.Id), cancellationToken);
    }

    public async Task<PriceBookDetailDto> HandleAsync(UpdatePriceBookCommand request, CancellationToken cancellationToken)
    {
        var book = await db.PriceBooks.SingleOrDefaultAsync(p => p.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Price book", request.Id);
        if (book.IsDefault && !request.Input.IsDefault)
        {
            throw new BusinessRuleException("default_required", "Make another price book the default instead of unsetting this one.");
        }

        if (!string.Equals(book.Currency, request.Input.Currency, StringComparison.OrdinalIgnoreCase) &&
            await db.Quotes.AnyAsync(q => q.PriceBookId == book.Id, cancellationToken))
        {
            throw new BusinessRuleException("currency_locked", "The currency can't change once quotes use this price book.");
        }

        await ApplyAsync(book, request.Input, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetPriceBookQuery(book.Id), cancellationToken);
    }

    public async Task<PriceBookDetailDto> HandleAsync(UpsertPriceBookEntryCommand request, CancellationToken cancellationToken)
    {
        if (!await db.PriceBooks.AnyAsync(p => p.Id == request.PriceBookId, cancellationToken))
        {
            throw new NotFoundException("Price book", request.PriceBookId);
        }

        if (!await db.Products.AnyAsync(p => p.Id == request.ProductId, cancellationToken))
        {
            throw new NotFoundException("Product", request.ProductId);
        }

        var entry = await db.PriceBookEntries.SingleOrDefaultAsync(
            e => e.PriceBookId == request.PriceBookId && e.ProductId == request.ProductId, cancellationToken);
        if (entry is null)
        {
            entry = new PriceBookEntry { PriceBookId = request.PriceBookId, ProductId = request.ProductId };
            db.PriceBookEntries.Add(entry);
        }

        entry.PricingModel = request.Input.PricingModel;
        entry.UnitPrice = decimal.Round(request.Input.UnitPrice, 4);
        entry.Tiers = request.Input.PricingModel == PricingModel.Flat
            ? []
            : UpsertPriceBookEntryCommandValidator.Tiers(request.Input).OrderBy(t => t.FromQuantity).ToList();
        if (entry.PricingModel != PricingModel.Flat)
        {
            // Keep the fallback price meaningful: the first tier's price.
            entry.UnitPrice = entry.Tiers[0].UnitPrice;
        }

        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetPriceBookQuery(request.PriceBookId), cancellationToken);
    }

    public async Task<PriceBookDetailDto> HandleAsync(RemovePriceBookEntryCommand request, CancellationToken cancellationToken)
    {
        var entry = await db.PriceBookEntries.SingleOrDefaultAsync(
                        e => e.PriceBookId == request.PriceBookId && e.ProductId == request.ProductId, cancellationToken)
                    ?? throw new NotFoundException("Price book entry", request.ProductId);
        db.PriceBookEntries.Remove(entry);
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetPriceBookQuery(request.PriceBookId), cancellationToken);
    }

    private async Task ApplyAsync(PriceBook book, PriceBookInput input, CancellationToken ct)
    {
        book.Name = input.Name.Trim();
        book.Currency = input.Currency.ToUpperInvariant();
        book.Description = CatalogMapping.Clean(input.Description);
        book.IsActive = input.IsActive;
        if (input.IsDefault && !book.IsDefault)
        {
            // Only one default per tenant (also enforced by a filtered unique index).
            await foreach (var other in db.PriceBooks.Where(p => p.IsDefault && p.Id != book.Id).AsAsyncEnumerable().WithCancellation(ct))
            {
                other.IsDefault = false;
            }

            await db.SaveChangesAsync(ct);
        }

        book.IsDefault = input.IsDefault;
    }
}

internal sealed class DiscountRuleHandlers(IAppDbContext db) :
    IRequestHandler<ListDiscountRulesQuery, IReadOnlyList<DiscountRuleDto>>,
    IRequestHandler<CreateDiscountRuleCommand, DiscountRuleDto>,
    IRequestHandler<UpdateDiscountRuleCommand, DiscountRuleDto>,
    IRequestHandler<DeleteDiscountRuleCommand, bool>
{
    public async Task<IReadOnlyList<DiscountRuleDto>> HandleAsync(ListDiscountRulesQuery request, CancellationToken cancellationToken)
    {
        var rules = await db.DiscountRules.AsNoTracking()
            .OrderBy(r => r.Action).ThenBy(r => r.Step).ThenBy(r => r.Metric).ThenBy(r => r.Threshold)
            .ToListAsync(cancellationToken);
        return rules.Select(r => r.ToDto()).ToList();
    }

    public async Task<DiscountRuleDto> HandleAsync(CreateDiscountRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = new DiscountRule { Name = request.Input.Name.Trim() };
        Apply(rule, request.Input);
        db.DiscountRules.Add(rule);
        await db.SaveChangesAsync(cancellationToken);
        return rule.ToDto();
    }

    public async Task<DiscountRuleDto> HandleAsync(UpdateDiscountRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await db.DiscountRules.SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Discount rule", request.Id);
        Apply(rule, request.Input);
        await db.SaveChangesAsync(cancellationToken);
        return rule.ToDto();
    }

    public async Task<bool> HandleAsync(DeleteDiscountRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await db.DiscountRules.SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Discount rule", request.Id);
        db.DiscountRules.Remove(rule);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static void Apply(DiscountRule rule, DiscountRuleInput input)
    {
        rule.Name = input.Name.Trim();
        rule.Metric = input.Metric;
        rule.Threshold = input.Threshold;
        rule.Action = input.Action;
        rule.ApproverRole = input.Action == GuardrailAction.RequireApproval ? input.ApproverRole : null;
        rule.Step = input.Step;
        rule.IsActive = input.IsActive;
    }
}

internal sealed class QuoteTemplateHandlers(IAppDbContext db) :
    IRequestHandler<ListQuoteTemplatesQuery, IReadOnlyList<QuoteTemplateDto>>,
    IRequestHandler<CreateQuoteTemplateCommand, QuoteTemplateDto>,
    IRequestHandler<UpdateQuoteTemplateCommand, QuoteTemplateDto>
{
    public async Task<IReadOnlyList<QuoteTemplateDto>> HandleAsync(ListQuoteTemplatesQuery request, CancellationToken cancellationToken)
    {
        var templates = await db.QuoteTemplates.AsNoTracking().OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name).ToListAsync(cancellationToken);
        return templates.Select(t => t.ToDto()).ToList();
    }

    public async Task<QuoteTemplateDto> HandleAsync(CreateQuoteTemplateCommand request, CancellationToken cancellationToken)
    {
        var template = new QuoteTemplate { Name = request.Input.Name.Trim() };
        await ApplyAsync(template, request.Input, cancellationToken);
        db.QuoteTemplates.Add(template);
        await db.SaveChangesAsync(cancellationToken);
        return template.ToDto();
    }

    public async Task<QuoteTemplateDto> HandleAsync(UpdateQuoteTemplateCommand request, CancellationToken cancellationToken)
    {
        var template = await db.QuoteTemplates.SingleOrDefaultAsync(t => t.Id == request.Id, cancellationToken)
                       ?? throw new NotFoundException("Quote template", request.Id);
        if (template.IsDefault && !request.Input.IsDefault)
        {
            throw new BusinessRuleException("default_required", "Make another template the default instead of unsetting this one.");
        }

        await ApplyAsync(template, request.Input, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return template.ToDto();
    }

    private async Task ApplyAsync(QuoteTemplate template, QuoteTemplateInput input, CancellationToken ct)
    {
        template.Name = input.Name.Trim();
        template.AccentColor = CatalogMapping.Clean(input.AccentColor)?.ToUpperInvariant();
        template.LogoUrl = CatalogMapping.Clean(input.LogoUrl);
        template.HeaderText = CatalogMapping.Clean(input.HeaderText);
        template.FooterText = CatalogMapping.Clean(input.FooterText);
        template.DefaultTerms = CatalogMapping.Clean(input.DefaultTerms);
        if (input.IsDefault && !template.IsDefault)
        {
            await foreach (var other in db.QuoteTemplates.Where(t => t.IsDefault && t.Id != template.Id).AsAsyncEnumerable().WithCancellation(ct))
            {
                other.IsDefault = false;
            }

            await db.SaveChangesAsync(ct);
        }

        template.IsDefault = input.IsDefault;
    }
}

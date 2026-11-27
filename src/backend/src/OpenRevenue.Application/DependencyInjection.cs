using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using OpenRevenue.Application.Common.Messaging;

namespace OpenRevenue.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.AddScoped<ISender, Sender>();
        services.AddScoped<Features.Crm.CrmGuards>();
        services.AddScoped<Features.Quotes.QuotePricer>();
        services.AddScoped<Features.Quotes.QuoteReader>();
        services.AddScoped<Features.Quotes.QuoteNotifier>();
        services.AddScoped<Features.PublicQuotes.PublicQuoteAccess>();
        services.AddScoped<Features.Billing.BillingEngine>();
        services.AddScoped<Features.Reporting.ReportEngine>();
        services.AddScoped<Features.Billing.BillingNotifier>();
        services.AddScoped<Features.Billing.InvoiceReader>();
        services.AddScoped<Features.Billing.PaymentLinkService>();
        services.AddScoped<Features.Billing.PaymentCompletion>();
        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);

        // Register every IRequestHandler<,> in this assembly (MediatR-style, without the dependency).
        var handlerContract = typeof(IRequestHandler<,>);
        foreach (var type in assembly.GetTypes().Where(t => t is { IsAbstract: false, IsInterface: false }))
        {
            foreach (var contract in type.GetInterfaces()
                         .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == handlerContract))
            {
                services.AddScoped(contract, type);
            }
        }

        return services;
    }
}

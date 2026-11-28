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

        // AI agents (Phase 7): the runner streams a turn; each agent is a prompt plus typed tools.
        services.AddScoped<Features.Ai.AgentRunner>();
        services.AddScoped<Features.Ai.KnowledgeService>();
        services.AddScoped<Features.Ai.QuoteCopilotAgent>();
        services.AddScoped<Features.Ai.IAgent>(sp => sp.GetRequiredService<Features.Ai.QuoteCopilotAgent>());
        services.AddScoped<Features.Ai.IAgent, Features.Ai.DataQaAgent>();
        services.AddScoped<Features.Ai.IAgent, Features.Ai.ClosingAgent>();
        services.AddScoped<Features.Ai.IAgent, Features.Ai.BillingAgent>();
        services.AddScoped<Features.Ai.CollectionsAgent>();
        services.AddScoped<Features.Ai.RenewalSignalsAgent>();

        // Integrations (accounting export, outbound webhooks)
        services.AddScoped<Features.Integrations.AccountingJournal>();
        services.AddScoped<Features.Integrations.IWebhookPublisher, Features.Integrations.WebhookPublisher>();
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

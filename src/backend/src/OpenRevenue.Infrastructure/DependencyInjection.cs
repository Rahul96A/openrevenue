using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Infrastructure.Ai;
using OpenRevenue.Infrastructure.Auth;
using OpenRevenue.Infrastructure.Integrations;
using OpenRevenue.Infrastructure.Identity;
using OpenRevenue.Infrastructure.Jobs;
using OpenRevenue.Infrastructure.Outbound;
using OpenRevenue.Infrastructure.Payments;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Persistence.Interceptors;
using OpenRevenue.Infrastructure.Persistence.Seed;
using OpenRevenue.Infrastructure.Tenancy;

namespace OpenRevenue.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Postgres";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddSingleton(TimeProvider.System);

        // Persistence — connection string resolved lazily so test hosts can override configuration.
        services.AddScoped<ITenantContext, TenantContext>();
        services.AddScoped<AuditingInterceptor>();
        services.AddDbContext<AppDbContext>((sp, options) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                                   ?? throw new InvalidOperationException(
                                       $"Connection string '{ConnectionStringName}' is not configured.");
            ConfigureNpgsql(options, connectionString);
            options.AddInterceptors(sp.GetRequiredService<AuditingInterceptor>());
        });
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        // Data Protection keys live in Postgres so Identity tokens stay valid across container rebuilds.
        var dataProtection = services.AddDataProtection().SetApplicationName("OpenRevenue");
        if (!BuildTimeTooling.IsActive)
        {
            dataProtection.PersistKeysToDbContext<AppDbContext>();
        }

        // Identity (user store only — the API issues JWTs, no cookies).
        services.AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Lockout.MaxFailedAccessAttempts = 10;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            })
            .AddRoles<AppRole>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddTokenProvider<DataProtectorTokenProvider<AppUser>>(IdentityService.MagicLinkProvider);
        // Magic-link sign-in tokens expire quickly (and are single-use via the security stamp).
        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromMinutes(15));
        services.AddScoped<IIdentityService, IdentityService>();

        // JWT
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.SigningKey) && !string.IsNullOrWhiteSpace(options.KeyFile) && !BuildTimeTooling.IsActive)
                {
                    options.SigningKey = JwtOptions.LoadOrCreateKeyFile(options.KeyFile);
                }

                if (string.IsNullOrWhiteSpace(options.SigningKey) && (environment.IsDevelopment() || BuildTimeTooling.IsActive))
                {
                    // Dev/tooling convenience only: tokens become invalid when the process restarts.
                    options.SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
                }
            })
            .ValidateDataAnnotations()
            .Validate(o => System.Text.Encoding.UTF8.GetByteCount(o.SigningKey) >= JwtOptions.MinimumKeyBytes,
                $"Jwt:SigningKey must be at least {JwtOptions.MinimumKeyBytes} bytes. Set it via user-secrets or JWT__SigningKey.")
            .ValidateOnStart();
        services.AddSingleton<ITokenService, JwtTokenService>();

        // Seeding
        services.AddOptions<SeedOptions>().Bind(configuration.GetSection(SeedOptions.SectionName));
        services.AddScoped<DemoSeeder>();
        services.AddScoped<DemoCrmSeeder>();
        services.AddScoped<DemoCpqSeeder>();
        services.AddScoped<DemoContractSeeder>();
        services.AddScoped<DemoBillingSeeder>();
        services.AddScoped<DemoAiSeeder>();
        services.AddBackgroundJobs(configuration);

        // Outbound: email, numbering, links, documents
        services.AddOptions<SmtpOptions>().Bind(configuration.GetSection(SmtpOptions.SectionName));
        services.AddOptions<AppOptions>().Bind(configuration.GetSection(AppOptions.SectionName));
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<IAppUrls, AppUrls>();
        services.AddSingleton<IQuotePdfRenderer, Documents.QuestQuotePdfRenderer>();
        services.AddSingleton<IInvoicePdfRenderer, Documents.QuestInvoicePdfRenderer>();
        services.AddScoped<ISequenceGenerator, SequenceGenerator>();
        services.AddScoped<IDemoDataService, DemoDataService>();

        // Payments: Stripe in test mode when an sk_test_ key is configured, otherwise the built-in test checkout.
        services.AddOptions<StripeOptions>().Bind(configuration.GetSection(StripeOptions.SectionName));
        services.AddSingleton<StripeWebhookParser>();
        services.AddScoped<StripePaymentGateway>();
        services.AddScoped<SimulatedPaymentGateway>();
        services.AddScoped<IPaymentGateway>(sp =>
        {
            var stripe = sp.GetRequiredService<IOptions<StripeOptions>>().Value;
            if (stripe.IsTestModeConfigured)
            {
                return sp.GetRequiredService<StripePaymentGateway>();
            }

            if (stripe.IsLiveKey)
            {
                sp.GetRequiredService<ILoggerFactory>().CreateLogger("OpenRevenue.Payments")
                    .LogError("A live Stripe key is configured. OpenRevenue only runs Stripe in test mode; using the built-in test checkout instead.");
            }

            return sp.GetRequiredService<SimulatedPaymentGateway>();
        });

        // AI: Azure OpenAI or Mock, always behind AiCostGuard.
        services.AddAi(configuration);

        // Integrations: accounting sync, signed webhooks, MCP switch
        services.AddIntegrations(configuration);

        // Real-time notifications (SignalR)
        services.AddSignalR();
        services.AddScoped<IRealtimeNotifier, SignalRRealtimeNotifier>();

        // CRM read services
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<ISearchService, Search.SearchService>();

        return services;
    }

    internal static void ConfigureNpgsql(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsHistoryTable("__ef_migrations_history");
                npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
            })
            .UseSnakeCaseNamingConvention()
            // Required navigations (e.g. Deal → Company) cross the soft-delete filter. Deleting a company
            // soft-deletes its deals and contacts too, so the interaction EF warns about can't occur.
            .ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
}

using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Identity;
using OpenRevenue.Infrastructure;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Auth;

namespace OpenRevenue.Api.Hosting;

public static class ApiServiceCollectionExtensions
{
    public const string CorsPolicy = "web";
    public const string AuthRateLimit = "auth";
    public const string PublicRateLimit = "public";

    private static void AddPerIpPolicy(RateLimiterOptions options, string name, int permitPerMinute) =>
        options.AddPolicy(name, http => RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permitPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();

        services.AddProblemDetails();
        services.AddExceptionHandler<GlobalExceptionHandler>();

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            // Strict numbers so the OpenAPI document (and generated client) types them as number, not number | string.
            o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
        });

        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
        });

        // JWT bearer — shares the resolved JwtOptions (incl. the dev fallback key) with the token issuer.
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwtOptions) =>
            {
                var jwt = jwtOptions.Value;
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = jwt.GetSecurityKey(),
                    ValidateIssuerSigningKey = true,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = AppClaims.DisplayName,
                    RoleClaimType = "role",
                };
                // SignalR (Phase 5) sends the token as a query string parameter.
                bearer.Events = new JwtBearerEvents
                {
                    OnMessageReceived = ctx =>
                    {
                        var token = ctx.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        {
                            ctx.Token = token;
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Staff, p => p.RequireRole(Roles.Admin, Roles.SalesRep, Roles.Finance))
            .AddPolicy(Policies.Finance, p => p.RequireRole(Roles.Admin, Roles.Finance))
            .AddPolicy(Policies.Sales, p => p.RequireRole(Roles.Admin, Roles.SalesRep))
            .AddPolicy(Policies.Admin, p => p.RequireRole(Roles.Admin))
            .AddPolicy(Policies.Customer, p => p.RequireRole(Roles.Customer));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Per client IP, so one noisy client can't lock everyone else out.
            AddPerIpPolicy(options, AuthRateLimit, configuration.GetValue("RateLimiting:AuthPermitPerMinute", 20));
            AddPerIpPolicy(options, PublicRateLimit, configuration.GetValue("RateLimiting:PublicPermitPerMinute", 60));
        });

        // Behind our own nginx (docker compose), trust X-Forwarded-For so e-signatures record the client's IP.
        if (configuration.GetValue("Api:TrustForwardedHeaders", false))
        {
            services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                o.ForwardLimit = 1;
                o.KnownIPNetworks.Clear();
                o.KnownProxies.Clear();
            });
        }

        var origins = configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"];
        services.AddCors(o => o.AddPolicy(CorsPolicy, p => p
            .WithOrigins(origins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));

        // Works for Postgres and SQL Server alike (opens a connection through the configured provider).
        services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");

        return services;
    }
}

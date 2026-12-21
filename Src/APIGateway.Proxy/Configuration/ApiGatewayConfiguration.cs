using APIGateway.Proxy.Auth;
using APIGateway.Proxy.Auth.Requirements.PaymentRead;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Enrichers.Span;
using Serilog.Events;
using Serilog.Sinks.OpenTelemetry;

namespace APIGateway.Proxy.Configuration;

internal static class ApiGatewayConfiguration
{
    internal const string ServiceName = "tranzr-api-gateway";

    internal static LoggerConfiguration ConfigureGatewaySerilog(
        this LoggerConfiguration loggerConfiguration,
        IConfiguration configuration)
    {
        loggerConfiguration
            .Enrich.FromLogContext()
            .Enrich.WithSpan()
            .MinimumLevel.Override("Microsoft.AspNetCore.Hosting.Diagnostics", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.AspNetCore.Routing.EndpointMiddleware", LogEventLevel.Warning)
            .MinimumLevel.Override("Yarp", LogEventLevel.Warning)
            .WriteTo.Console();

        if (IsOtlpExportEnabled(configuration))
        {
            var endpoint = ResolveOtlpEndpoint(configuration)!;
            var protocol = ResolveOtlpProtocol(configuration);
            var resourceAttributes = ParseResourceAttributes(configuration, ServiceName);

            loggerConfiguration.WriteTo.OpenTelemetry(options =>
            {
                options.Endpoint = endpoint;
                options.Protocol = protocol;
                options.ResourceAttributes = resourceAttributes;
                options.IncludedData =
                    IncludedData.TraceIdField
                    | IncludedData.SpanIdField
                    | IncludedData.MessageTemplateTextAttribute
                    | IncludedData.SpecRequiredResourceAttributes;
            });
        }

        return loggerConfiguration;
    }

    internal static void RegisterAuthorizationPolicies(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(AuthPolicy.AuthenticatedPolicy, policy =>
            {
                policy.RequireAuthenticatedUser();
            });
    }

    internal static void RegisterAuthorizationHandlers(this IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationHandler, PaymentReadRequirementHandler>();
    }

    internal static void RegisterOpenTelemetry(this IServiceCollection _, WebApplicationBuilder builder)
    {
        Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator(
        [
            new TraceContextPropagator(),
            new BaggagePropagator()
        ]));

        var openTelemetry = builder.Services.AddOpenTelemetry();
        openTelemetry.ConfigureResource(resource =>
            resource.AddService(ServiceName));

        openTelemetry.WithTracing(tracing =>
            tracing
                .AddAspNetCoreInstrumentation(aspNetCore =>
                    aspNetCore.Filter = ExcludeHealthCheckRequests)
                .AddHttpClientInstrumentation()
                .AddSource("Yarp.ReverseProxy")
                .AddSource("Wolverine"));

        openTelemetry.WithMetrics(metrics =>
            metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter("Wolverine*"));

        if (IsOtlpExportEnabled(builder.Configuration))
        {
            openTelemetry.UseOtlpExporter();
        }
    }

    internal static void RegisterAuthentication(this IServiceCollection _, WebApplicationBuilder builder)
    {
        var issuer = builder.Configuration["SUPABASE_JWT_ISSUER"];

        if (string.IsNullOrWhiteSpace(issuer))
        {
            throw new ArgumentException("Missing SUPABASE_JWT_ISSUER configuration");
        }

        const string audience = "authenticated";

        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.UseSecurityTokenValidators = true;
                options.RefreshOnIssuerKeyNotFound = true;
                options.Authority = issuer;
                options.MetadataAddress = $"{issuer}/.well-known/openid-configuration";
                options.RequireHttpsMetadata = true;
                options.IncludeErrorDetails = true;
                options.MapInboundClaims = false;
                options.Audience = audience;

                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ClockSkew = TimeSpan.FromMinutes(2),
                    NameClaimType = "sub",
                    RoleClaimType = "role"
                };

                // options.Events = new JwtBearerEvents
                // {
                //     OnAuthenticationFailed = context =>
                //     {
                //         Console.WriteLine($"JWT failed: {context.Exception}");
                //         return Task.CompletedTask;
                //     },
                //     OnTokenValidated = context =>
                //     {
                //         var sub = context.Principal?.FindFirst("sub")?.Value;
                //         Console.WriteLine($"JWT ok for sub={sub}");
                //         return Task.CompletedTask;
                //     }
                // };
            });
    }

    private static bool ExcludeHealthCheckRequests(HttpContext context) =>
        !context.Request.Path.StartsWithSegments("/healthz")
        && !context.Request.Path.StartsWithSegments("/ready");

    internal static bool IsOtlpExportEnabled(IConfiguration configuration)
    {
        var sdkDisabled = configuration["OTEL_SDK_DISABLED"]
            ?? Environment.GetEnvironmentVariable("OTEL_SDK_DISABLED");
        if (string.Equals(sdkDisabled, "true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(ResolveOtlpEndpoint(configuration));
    }

    internal static string? ResolveOtlpEndpoint(IConfiguration configuration)
    {
        var endpoint = configuration["OTEL_EXPORTER_OTLP_LOGS_ENDPOINT"]
            ?? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT")
            ?? configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]
            ?? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT");

        return string.IsNullOrWhiteSpace(endpoint) ? null : endpoint.Trim();
    }

    internal static OtlpProtocol ResolveOtlpProtocol(IConfiguration configuration)
    {
        var protocol = configuration["OTEL_EXPORTER_OTLP_LOGS_PROTOCOL"]
            ?? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_LOGS_PROTOCOL")
            ?? configuration["OTEL_EXPORTER_OTLP_PROTOCOL"]
            ?? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_PROTOCOL");

        return string.Equals(protocol?.Trim(), "http/protobuf", StringComparison.OrdinalIgnoreCase)
            ? OtlpProtocol.HttpProtobuf
            : OtlpProtocol.Grpc;
    }

    internal static Dictionary<string, object> ParseResourceAttributes(
        IConfiguration configuration,
        string serviceName)
    {
        var attributes = new Dictionary<string, object>(StringComparer.Ordinal);
        var raw = configuration["OTEL_RESOURCE_ATTRIBUTES"]
            ?? Environment.GetEnvironmentVariable("OTEL_RESOURCE_ATTRIBUTES");

        if (!string.IsNullOrWhiteSpace(raw))
        {
            foreach (var pair in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var separatorIndex = pair.IndexOf('=');
                if (separatorIndex <= 0 || separatorIndex == pair.Length - 1)
                {
                    continue;
                }

                var key = pair[..separatorIndex].Trim();
                var value = Uri.UnescapeDataString(pair[(separatorIndex + 1)..].Trim());
                if (key.Length > 0 && value.Length > 0)
                {
                    attributes[key] = value;
                }
            }
        }

        attributes["service.name"] = serviceName;
        return attributes;
    }
}

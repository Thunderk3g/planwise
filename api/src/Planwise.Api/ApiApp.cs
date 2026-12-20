using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.EntityFrameworkCore;
using Planwise.Config;
using Planwise.Core;
using Planwise.Data;
using Planwise.Endpoints;
using Planwise.Http;

namespace Planwise;

/// <summary>
/// The API application (architecture.md 3.3): request ID -> security headers -> body limit
/// -> session/CSRF -> routes. Every route lives under /api/v1 and runs in one transaction.
/// </summary>
public static class ApiApp
{
    public const string ApiPrefix = "/api/v1";

    public static WebApplication Build(Settings settings, Action<WebApplicationBuilder>? configure = null, string[]? args = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args ?? [],
            EnvironmentName = settings.IsDevelopment ? "Development" : "Production",
        });
        builder.Logging.ClearProviders();
        Logging.Configure(builder.Logging, settings);
        builder.WebHost.UseKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = settings.UploadBodyLimitBytes;
        });
        builder.WebHost.UseUrls(settings.ListenUrls);
        builder.WebHost.UseShutdownTimeout(TimeSpan.FromSeconds(20));

        AddServices(builder.Services, settings);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = Json.Options.PropertyNamingPolicy;
            options.SerializerOptions.Encoder = Json.Options.Encoder;
        });
        builder.Services.AddRouting();
        // The API description is served in development only, like the Python app's /docs.
        if (settings.IsDevelopment) builder.Services.AddOpenApi();
        configure?.Invoke(builder);

        var app = builder.Build();
        Security.UseFastHashing(settings.FastPasswordHashing && settings.IsTest);
        Outside.OutsideHttp.Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("planwise.outside");

        // Trust X-Forwarded-For only from Caddy (architecture.md 4.3).
        var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();
        foreach (var ip in settings.ForwardedAllowIps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (IPAddress.TryParse(ip, out var parsed)) forwarded.KnownProxies.Add(parsed);
        app.UseForwardedHeaders(forwarded);

        app.UseMiddleware<RequestIdMiddleware>();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<BodyLimitMiddleware>();
        app.UseMiddleware<SessionMiddleware>();
        app.UseMiddleware<LicenceMiddleware>();
        app.UseRouting();
        // Unknown paths and known paths with the wrong method get the API's error format.
        app.Use(async (http, next) =>
        {
            var endpoint = http.GetEndpoint();
            if (endpoint is null)
            {
                await Errors.WriteAsync(http, "not_found", message: "We can't find that page or item.");
                return;
            }
            if (endpoint.DisplayName?.StartsWith("405 ", StringComparison.Ordinal) == true)
            {
                if (AllowedMethods(http) is { } allowed) http.Response.Headers.Allow = allowed;
                await Errors.WriteAsync(http, "method_not_allowed");
                return;
            }
            await next(http);
        });

        var api = app.MapGroup(ApiPrefix).AddEndpointFilter<UnitOfWorkFilter>();
        MapAll(api);
        if (settings.IsDevelopment) app.MapOpenApi(SessionMiddleware.OpenApiPath);
        return app;
    }

    /// <summary>
    /// What the Allow header of a "wrong method" answer names: the method of the first route
    /// declared for this path, as the Python API answered (it stopped at the first route whose
    /// path matched).
    /// </summary>
    private static string? AllowedMethods(HttpContext http)
    {
        var path = http.Request.Path;
        foreach (var route in http.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var methods = route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            if (methods is null || methods.Count == 0) continue;
            var matcher = new TemplateMatcher(new RouteTemplate(route.RoutePattern), []);
            if (matcher.TryMatch(path, [])) return string.Join(", ", methods);
        }
        return null;
    }

    public static void AddServices(IServiceCollection services, Settings settings)
    {
        services.AddSingleton(settings);
        services.AddSingleton<ConnectionGauge>();
        services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>(sp => sp.GetRequiredService<ConnectionGauge>());
        services.AddDbContext<PlanwiseDb>((sp, options) =>
        {
            PlanwiseDb.Configure(options, settings.AppConnectionString);
            // The gauge, and whatever the tests add to watch the statements.
            options.AddInterceptors(sp.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>());
        });
        services.AddSingleton(sp => new RateLimiter(settings.ValkeyUrl, sp.GetRequiredService<ILogger<RateLimiter>>()));
    }

    /// <summary>Every router, as in app/routers/__init__.py.</summary>
    public static void MapAll(RouteGroupBuilder api)
    {
        HealthEndpoints.Map(api);
        AuthEndpoints.Map(api);
        ProjectsEndpoints.Map(api);
        IssuesEndpoints.Map(api);
        CollabEndpoints.Map(api);
        SearchEndpoints.Map(api);
        CalendarEndpoints.Map(api);
        NotificationsEndpoints.Map(api);
        ReportsEndpoints.Map(api);
        PlanningEndpoints.Map(api);
        ExtrasEndpoints.Map(api);
        AdminEndpoints.Map(api);
        ServiceDeskEndpoints.Map(api);
        PortalEndpoints.Map(api);
        SupportEndpoints.Map(api);
        MeetingsEndpoints.Map(api);
    }
}

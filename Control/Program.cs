using Control.Data.Context;
using Control.Images;
using Control.Interface;
using Control.Ipam;
using Control.Middlewares;
using Control.Resources;
using Control.Security;
using Control.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.OpenApi;
using StackExchange.Redis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Control;

public static class Program
{
    public static async Task Main(string[] args)
    {
        const string applicationVersion = "kvm-control@v1.0.0-rc1";
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        IServiceCollection services = builder.Services;

        services.AddCors();
        services.AddOptions<AccessOptions>().BindConfiguration(AccessOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton(provider => new JwtTokenService(provider.GetRequiredService<IOptions<JwtOptions>>().Value, builder.Environment.IsDevelopment()));
        IDataProtectionBuilder protection = services.AddDataProtection().SetApplicationName("KvmControl.Control");
        string? keyDirectory = builder.Configuration["DataProtection:KeyDirectory"];
        if (string.IsNullOrWhiteSpace(keyDirectory) && !builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException("DataProtection:KeyDirectory is required outside Development; keep these keys with the management database.");
        }

        if (!string.IsNullOrWhiteSpace(keyDirectory))
        {
            protection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
        }

        services.AddSingleton(_ => DatabaseConfiguration.Create(
            builder.Configuration.GetConnectionString("MySql")));
        services.AddSingleton<AccessStore>();
        services.AddSingleton<IAdminSessionAuthenticator>(provider => provider.GetRequiredService<AccessStore>());
        services.AddSingleton<AuditWriter>();
        services.AddSingleton<ManagementAuditFilter>();
        services.AddSingleton<ResourceStore>();
        services.AddOptions<IpamOptions>().BindConfiguration(IpamOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<ImageArtifactOptions>().BindConfiguration(ImageArtifactOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<Model.Options.RecycleBinOptions>().BindConfiguration(Model.Options.RecycleBinOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<ImageArtifactStore>();
        services.AddSingleton<IpamStore>();
        services.AddSingleton<VmRecycleBinStore>();
        services.AddSingleton<VmBackupStore>();
        services.AddSingleton<AdvancedFeatureStore>();
        services.AddSingleton<Phase7Store>();
        services.AddSingleton<VmCreationCoordinator>();
        services.AddSingleton<NodeConnectionCheck>();
        services.AddSingleton<NodeRegistry>();
        services.AddSingleton<INodeRegistry>(provider => provider.GetRequiredService<NodeRegistry>());
        services.AddHostedService(provider => provider.GetRequiredService<NodeRegistry>());

        services
            .AddOptions<ClustersOptions>()
            .BindConfiguration(ClustersOptions.SectionName);
        services
            .AddOptions<CacheOptions>()
            .BindConfiguration(CacheOptions.SectionName);
        services
            .AddOptions<OperationOptions>()
            .BindConfiguration(OperationOptions.SectionName);
        services
            .AddOptions<ClusterMetricsOptions>()
            .BindConfiguration(ClusterMetricsOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.WebHost.UseSentry(options =>
        {
            options.Release = applicationVersion;
            options.Dsn = "https://99d741d8dda945e9ed3f0a4d226576ad@sentry.silveridc.cn/19";
            options.TracesSampleRate = 1D;
            options.SendDefaultPii = true;

            // options.Debug = true;
            options.AutoSessionTracking = true;
        });

        string? redisConnectionString = builder.Configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnectionString))
        {
            ConfigurationOptions redisConfiguration = ConfigurationOptions.Parse(redisConnectionString);
            services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConfiguration));
            services.AddStackExchangeRedisCache(options =>
            {
                options.ConfigurationOptions = redisConfiguration;
                options.InstanceName = applicationVersion;
            });
        }
        else
        {
            if (!builder.Environment.IsDevelopment())
            {
                throw new InvalidOperationException("ConnectionStrings:Redis is required outside the Development environment.");
            }

            services.AddDistributedMemoryCache();
        }

        // Singleton
        services
            .AddSingleton<ControlInstance>()
            .AddSingleton<IClusterClientFactory, ClusterClientFactory>()
            .AddSingleton<VncConsoleTicketStore>()
            .AddSingleton<VncConsoleProxy>()
            .AddSingleton<OperationCache>()
            .AddSingleton<OperationQueue>()
            .AddSingleton<MetricsStore>()
            .AddSingleton<MetricsHistoryStore>()
            .AddSingleton<OperationSubmissionService>();

        // Scoped
        services
            .AddScoped<AdminAccessService>()
            .AddScoped<AgentCapabilityService>()
            .AddScoped<ClusterManagementService>()
            .AddScoped<HostDiagnosticsService>()
            .AddScoped<VmOperationsService>()
            .AddScoped<VmResourceLimitService>()
            .AddScoped<ImageManagementService>()
            .AddScoped<IpamManagementService>()
            .AddScoped<MetricsHistoryService>()
            .AddScoped<NetworkManagementService>()
            .AddScoped<OperationQueryService>()
            .AddScoped<ProvisioningService>()
            .AddScoped<ResourceDirectoryService>()
            .AddScoped<VirtualMachineMetadataService>()
            .AddScoped<VmLifecycleService>()
            .AddScoped<VmProtectionService>()
            .AddScoped<StorageManagementService>()
            .AddScoped<AdvancedFeatureService>()
            .AddScoped<OperationsEnhancedService>()
            .AddScoped<VmNetworkService>();

        services
            .AddHostedService<VncConsoleTicketCleanupService>()
            .AddHostedService<ControlInstanceHeartbeatService>()
            .AddHostedService<MetricsPollingService>()
            .AddHostedService<RecycleBinCleanupService>()
            .AddHostedService<VmBackupSchedulerService>()
            .AddHostedService<AlertEvaluatorService>()
            .AddHostedService<OperationWorker>();

        services.AddAuthentication(options =>
        {
            options.DefaultScheme = AdminAuthenticationDefaults.Scheme;
            options.DefaultAuthenticateScheme = AdminAuthenticationDefaults.Scheme;
            options.DefaultChallengeScheme = AdminAuthenticationDefaults.Scheme;
            options.DefaultForbidScheme = AdminAuthenticationDefaults.Scheme;
        })
            .AddScheme<AuthenticationSchemeOptions, AdminBearerAuthenticationHandler>(AdminAuthenticationDefaults.Scheme, _ => { });
        services.AddSingleton<IAuthorizationPolicyProvider, AdminAuthorizationPolicyProvider>();
        services.AddSingleton<IAuthorizationHandler, AdminPermissionAuthorizationHandler>();
        services.AddSingleton<IAuthorizationHandler, AdminSuperAdminAuthorizationHandler>();
        services.AddAuthorization();
        services.AddHttpForwarder();

        services.Configure<RouteOptions>(options =>
        {
            options.LowercaseUrls = true;
        });

        services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
            options.ReportApiVersions = true;
            options.ApiVersionReader = new UrlSegmentApiVersionReader();
        })
            .AddMvc()
            .AddApiExplorer(options =>
            {
                options.GroupNameFormat = "'v'VVV";
                options.SubstituteApiVersionInUrl = true;
            });

        // Register Swagger services
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Api v1",
                Version = "v1",
            });
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Description = "Bearer token authentication. Example: Bearer {token}",
                Name = "Authorization",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "Opaque",
            });
            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = [],
            });
        });

        services.AddControllers(options =>
        {
            options.Conventions.Add(new AdminEndpointPermissionConvention());
            options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            options.Filters.AddService<ManagementAuditFilter>();
        })
            .ConfigureApiBehaviorOptions(options =>
            {
                options.InvalidModelStateResponseFactory = context =>
                {
                    Dictionary<string, string[]> errors = context.ModelState
                        .Where(entry => entry.Value is { Errors.Count: > 0 })
                        .ToDictionary(
                            entry => entry.Key,
                            entry => entry.Value!.Errors.Select(error => string.IsNullOrEmpty(error.ErrorMessage) ? Resources.Localization.API.invalid_value : error.ErrorMessage).ToArray());
                    return Response.Result(ResponseCode.RequestError, new ValidationErrorResponse(errors), Resources.Localization.API.request_error, StatusCodes.Status400BadRequest);
                };
            })
            .AddJsonOptions(options =>
            {
                JsonSerializerOptions jsonOptions = options.JsonSerializerOptions;
                jsonOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                jsonOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                jsonOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
                jsonOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
                jsonOptions.PropertyNameCaseInsensitive = true;
            });

        WebApplication app = builder.Build();
        await app.Services.GetRequiredService<AccessStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ResourceStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ImageArtifactStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<IpamStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<NodeRegistry>().RefreshAsync(app.Lifetime.ApplicationStopping);

        string[] supportedCultures = ["en-US"];
        app.UseRequestLocalization(new RequestLocalizationOptions()
            .SetDefaultCulture("en-US")
            .AddSupportedCultures(supportedCultures)
            .AddSupportedUICultures(supportedCultures));
        app.UseSwagger();
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint("/swagger/v1/swagger.json", "Api v1");
        });
        app.UseRouting();
        app.UseCors();
        app.UseHttpsRedirection();
        app.UseWebSockets();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                if (context.Context.Request.Path.StartsWithSegments("/ui"))
                {
                    context.Context.Response.Headers.CacheControl = context.File.Name == "index.html"
                        ? "no-store"
                        : "public, max-age=3600";
                }
            },
        });

        // Custom business middleware runs after Swagger
        app.UseMiddleware<ApiResponseMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<AdminRequestGuardMiddleware>();

        app.MapControllers();
        app.MapGet("/ui", () => Results.Redirect("/ui/index.html"));
        app.Map("/api/v1/consoles", async (HttpContext context, VncConsoleProxy proxy) => await proxy.ProxyAsync(context));

        await app.RunAsync();
    }
}

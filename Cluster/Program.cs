using Cluster.Data.Context;
using Cluster.Images;
using Cluster.Interface;
using Cluster.Models.Options;
using Cluster.Persistence;
using Cluster.Services;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Cluster;

public static class Program
{
    public static async Task Main(string[] args)
    {
        const string applicationVersion = "kvm-cluster@v1.0.0-rc1";
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        IServiceCollection services = builder.Services;
        builder.WebHost.ConfigureKestrel(options => options.ConfigureEndpointDefaults(endpointOptions => endpointOptions.Protocols = HttpProtocols.Http1AndHttp2));
        builder.WebHost.UseSentry(options =>
        {
            options.Release = applicationVersion;
            options.Dsn = "https://99d741d8dda945e9ed3f0a4d226576ad@sentry.silveridc.cn/19";
            options.TracesSampleRate = 1D;
            options.SendDefaultPii = true;

            // options.Debug = true;
            options.AutoSessionTracking = true;
        });
        services
            .AddOptions<LibvirtOptions>()
            .BindConfiguration(LibvirtOptions.SectionName)
            .ValidateDataAnnotations();
        services
            .AddOptions<RpcOptions>()
            .BindConfiguration(RpcOptions.SectionName)
            .ValidateOnStart();
        services
            .AddOptions<ProvisioningOptions>()
            .BindConfiguration(ProvisioningOptions.SectionName);
        services
            .AddOptions<BackupOptions>()
            .BindConfiguration(BackupOptions.SectionName);
        services
            .AddOptions<StorageOptions>()
            .BindConfiguration(StorageOptions.SectionName);
        services
            .AddOptions<FirewallOptions>()
            .BindConfiguration(FirewallOptions.SectionName);
        services
            .AddOptions<MigrationOptions>()
            .BindConfiguration(MigrationOptions.SectionName);
        services
            .AddOptions<PassthroughOptions>()
            .BindConfiguration(PassthroughOptions.SectionName);
        services
            .AddOptions<VncOptions>()
            .BindConfiguration(VncOptions.SectionName);
        services
            .AddOptions<NetworkOptions>()
            .BindConfiguration(NetworkOptions.SectionName);
        services.AddOptions<VmOperationsBootOptions>()
            .BindConfiguration(VmOperationsBootOptions.SectionName);
        services
            .AddOptions<ImageTransferOptions>()
            .BindConfiguration(ImageTransferOptions.SectionName)
            .PostConfigure(options => options.ImageDirectory = builder.Configuration["Provisioning:BaseImageDirectory"] ?? new ProvisioningOptions().BaseImageDirectory);

        // Singleton
        services
            .AddSingleton<ClusterDatabaseClient>(_ => ClusterDatabaseConfiguration.Create(
                builder.Configuration.GetConnectionString("MySql")))
            .AddSingleton<ClusterDatabase>()
            .AddSingleton<AgentIdentityStore>()
            .AddSingleton<ProvisioningReceiptStore>()
            .AddSingleton<ProvisioningLifecycleService>()
            .AddSingleton<ImageReceiptStore>()
            .AddSingleton(provider => new ImageTransferService(
                provider.GetRequiredService<ImageReceiptStore>(),
                provider.GetRequiredService<IOptions<ImageTransferOptions>>(),
                () => provider.GetRequiredService<AgentIdentityStore>().AgentId))
            .AddSingleton<FullAdoptionStore>()
            .AddSingleton<IFullAdoptionStore>(provider => provider.GetRequiredService<FullAdoptionStore>())
            .AddSingleton<NodeInventoryService>()
            .AddSingleton<VirshClient>()
            .AddSingleton<IVirshClient>(provider => provider.GetRequiredService<VirshClient>())
            .AddSingleton<IVmOperationsCommands>(provider => provider.GetRequiredService<VirshClient>())
            .AddSingleton<IVmResourceLimitCommands>(provider => provider.GetRequiredService<VirshClient>())
            .AddSingleton<VmOperationsService>()
            .AddSingleton<IVmBootFence, VmOperationsBootFence>()
            .AddSingleton<IVmHostBootSource, VmOperationsHostBootSource>()
            .AddHostedService<VmOperationsBootService>()
            .AddSingleton<VmResourceLimitService>()
            .AddSingleton<HostDiagnosticsService>()
            .AddSingleton<GuestCredentialsService>()
            .AddSingleton<RescueModeService>()
            .AddSingleton<VirtualMachineLifecycleService>()
            .AddSingleton<VirtualMachineTemplateService>()
            .AddSingleton<VmSnapshotService>()
            .AddSingleton<VmBackupService>()
            .AddSingleton<StoragePoolService>()
            .AddSingleton<IsoMediaService>()
            .AddSingleton<VmDataDiskService>()
            .AddSingleton<VmFirewallService>()
            .AddSingleton<VmMigrationService>()
            .AddSingleton<HostPassthroughService>()
            .AddSingleton<IHostNetworkClient, HostNetworkClient>()
            .AddSingleton<IVirtualMachineLockManager, VirtualMachineLockManager>()
            .AddSingleton<VirtualMachineProvisioner>()
            .AddSingleton<IVirtualMachineProvisioner>(provider => provider.GetRequiredService<VirtualMachineProvisioner>())
            .AddSingleton<IVirtualMachineConfigurationManager, VirtualMachineConfigurationManager>()
            .AddSingleton<VirtualMachineAdoptionService>()
            .AddSingleton<WebsockifyTokenStore>()
            .AddSingleton<IWebsockifyProcessRunner, WebsockifyProcessRunner>()
            .AddSingleton<WebsockifyDaemon>()
            .AddSingleton<IWebsockifyDaemon>(provider => provider.GetRequiredService<WebsockifyDaemon>())
            .AddHostedService(provider => provider.GetRequiredService<WebsockifyDaemon>())
            .AddSingleton<IVncConsoleService, VncConsoleService>()
            .AddSingleton<INodeMetricsCollector, NodeMetricsCollector>()
            .AddHostedService<VncConsoleCleanupService>()
            .AddSingleton<ClusterAuthenticationInterceptor>()
            .AddSingleton<ClusterExceptionInterceptor>()
            .AddSingleton<ClusterExecutionInterceptor>()
            .AddGrpc(options =>
            {
                options.Interceptors.Add<ClusterAuthenticationInterceptor>();
                options.Interceptors.Add<ClusterExceptionInterceptor>();
                options.Interceptors.Add<ClusterExecutionInterceptor>();
            });
        services.AddOpenApi();
        services.AddHttpForwarder();

        WebApplication app = builder.Build();
        await app.Services.GetRequiredService<AgentIdentityStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ProvisioningReceiptStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ImageTransferService>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ClusterDatabase>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<FullAdoptionStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        app.MapOpenApi("/doc/get");
        app.UseWebSockets();
        app.MapGet("/consoles", (HttpContext context, IVncConsoleService consoles) => consoles.ProxyAsync(context));
        app.MapGroup("/rpc").MapGrpcService<ClusterAgentService>();
        app.MapGet("/rpc", () => Results.Ok(new { service = "KvmControl Cluster", protocol = "gRPC" }));

        await app.RunAsync();
    }
}

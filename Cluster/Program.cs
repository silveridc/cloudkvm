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
        builder.WebHost.ConfigureKestrel(options => options.ConfigureEndpointDefaults(endpointOptions => endpointOptions.Protocols = HttpProtocols.Http2));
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
            .AddOptions<VncOptions>()
            .BindConfiguration(VncOptions.SectionName);
        services
            .AddOptions<NetworkOptions>()
            .BindConfiguration(NetworkOptions.SectionName);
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
            .AddSingleton<IVirshClient, VirshClient>()
            .AddSingleton<IHostNetworkClient, HostNetworkClient>()
            .AddSingleton<IVirtualMachineLockManager, VirtualMachineLockManager>()
            .AddSingleton<VirtualMachineProvisioner>()
            .AddSingleton<IVirtualMachineProvisioner>(provider => provider.GetRequiredService<VirtualMachineProvisioner>())
            .AddSingleton<IVirtualMachineConfigurationManager, VirtualMachineConfigurationManager>()
            .AddSingleton<VirtualMachineAdoptionService>()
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

        WebApplication app = builder.Build();
        await app.Services.GetRequiredService<AgentIdentityStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ProvisioningReceiptStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ImageTransferService>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<ClusterDatabase>().InitializeAsync(app.Lifetime.ApplicationStopping);
        await app.Services.GetRequiredService<FullAdoptionStore>().InitializeAsync(app.Lifetime.ApplicationStopping);
        app.MapOpenApi("/doc/get");
        app.MapGroup("/rpc").MapGrpcService<ClusterAgentService>();
        app.MapGet("/rpc", () => Results.Ok(new { service = "KvmControl Cluster", protocol = "gRPC" }));

        await app.RunAsync();
    }
}

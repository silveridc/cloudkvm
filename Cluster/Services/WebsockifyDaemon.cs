using Cluster.Interface;
using Cluster.Models.Options;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using System.Net;
using System.Security.Cryptography;

namespace Cluster.Services;

// The callback has its own configuration and IPv4 loopback listener.
public sealed class WebsockifyDaemon(
    IOptions<VncOptions> options,
    WebsockifyTokenStore tokens,
    IWebsockifyProcessRunner runner,
    IHostApplicationLifetime lifetime,
    ILogger<WebsockifyDaemon> logger) : IWebsockifyDaemon, IHostedService, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
    private int _stopped;
    private WebApplication? _callback;
    private string? _tokenSource;
    private IWebsockifyProcess? _process;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Start lazily so Windows logic-only checks do not require websockify.
        return Task.CompletedTask;
    }

    public async Task<WebsockifyEndpoint> GetEndpointAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            if (_process is not null && !_process.Exited.IsCancellationRequested)
            {
                return new WebsockifyEndpoint(_process.Port, _process.Exited);
            }

            await DisposeProcessAsync();
            if (_callback is null)
            {
                await StartCallbackAsync(linked.Token);
            }

            try
            {
                _process = await runner.StartAsync(options.Value.WebsockifyPath, options.Value.WebsockifyPort, _tokenSource!, _stopping.Token, linked.Token);
            }
            catch
            {
                await DisposeCallbackAsync();
                throw;
            }

            return new WebsockifyEndpoint(_process.Port, _process.Exited);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        await _stopping.CancelAsync();
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            await DisposeProcessAsync();
            await DisposeCallbackAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _stopping.Dispose();
        _gate.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task StartCallbackAsync(CancellationToken cancellationToken)
    {
        int configuredPort = options.Value.WebsockifyCallbackPort;
        if (configuredPort is < 0 or > 65535)
        {
            throw new InvalidOperationException("The VNC token callback port is invalid.");
        }

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(WebsockifyDaemon).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.AddServerHeader = false;
            server.Limits.MaxRequestHeadersTotalSize = 8192;
            server.Limits.MaxRequestLineSize = 8192;
            server.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            server.Listen(IPAddress.Loopback, configuredPort, listener => listener.Protocols = HttpProtocols.Http1);
        });

        WebApplication callback = builder.Build();
        string prefix = "/internal/websockify/" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)) + "/";
        callback.MapGet(prefix + "{token}", (HttpContext context, string token) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            int? port = context.Request.QueryString.HasValue ? null : tokens.Take(token);
            return port is null
                ? Results.NotFound()
                : Results.Json(new { host = "127.0.0.1", port = port.Value });
        });

        try
        {
            await callback.StartAsync(cancellationToken);
            IServer server = callback.Services.GetRequiredService<IServer>();
            string address = server.Features.Get<IServerAddressesFeature>()?.Addresses.SingleOrDefault()
                ?? throw new InvalidOperationException("The VNC token callback has no listening address.");
            Uri endpoint = new(address);
            if (endpoint.Scheme != Uri.UriSchemeHttp || endpoint.Host != IPAddress.Loopback.ToString() || endpoint.Port is < 1 or > 65535)
            {
                throw new InvalidOperationException("The VNC token callback address is invalid.");
            }

            _tokenSource = endpoint.GetLeftPart(UriPartial.Authority) + prefix + "%s";
            _callback = callback;
        }
        catch
        {
            await callback.DisposeAsync();
            throw;
        }
    }

    private async Task DisposeProcessAsync()
    {
        IWebsockifyProcess? process = _process;
        _process = null;
        if (process is not null)
        {
            try
            {
                await process.DisposeAsync();
            }
            catch (Exception exception)
            {
                logger.LogWarning("VNC daemon cleanup failed ({Category}).", exception.GetType().Name);
            }
        }
    }

    private async Task DisposeCallbackAsync()
    {
        WebApplication? callback = _callback;
        _callback = null;
        _tokenSource = null;
        if (callback is not null)
        {
            try
            {
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
                await callback.StopAsync(timeout.Token);
            }
            catch (Exception exception)
            {
                logger.LogWarning("VNC token callback cleanup failed ({Category}).", exception.GetType().Name);
            }
            finally
            {
                await callback.DisposeAsync();
            }
        }
    }
}

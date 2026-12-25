using Cluster.Interface;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Cluster.Services;

public sealed class WebsockifyProcessRunner(ILogger<WebsockifyProcessRunner> logger) : IWebsockifyProcessRunner
{
    public async Task<IWebsockifyProcess> StartAsync(
        string executable,
        int port,
        string tokenSource,
        CancellationToken stoppingToken,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The VNC WebSocket proxy requires Linux.");
        }

        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) || port is < 1 or > 65535)
        {
            throw new InvalidOperationException("The VNC WebSocket daemon configuration is invalid.");
        }

        using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, cancellationToken);
        startup.CancelAfter(TimeSpan.FromSeconds(10));
        startup.Token.ThrowIfCancellationRequested();

        // Never attach to an already running listener belonging to another process.
        using (TcpListener reservation = new(IPAddress.Loopback, port))
        {
            reservation.Start();
        }

        ProcessStartInfo startInfo = new(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--token-plugin");
        startInfo.ArgumentList.Add("JSONTokenApi");
        startInfo.ArgumentList.Add("--token-source");
        startInfo.ArgumentList.Add(tokenSource);
        startInfo.ArgumentList.Add("--host-token");
        startInfo.ArgumentList.Add("127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture));
        startInfo.Environment["NO_PROXY"] = "127.0.0.1,localhost";
        startInfo.Environment["no_proxy"] = "127.0.0.1,localhost";

        Process process = new() { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("The VNC WebSocket daemon could not start.");
            }
        }
        catch
        {
            process.Dispose();
            throw;
        }

        OwnedProcess owned = new(process, port, stoppingToken, logger);
        try
        {
            while (true)
            {
                startup.Token.ThrowIfCancellationRequested();
                if (owned.Exited.IsCancellationRequested)
                {
                    throw new InvalidOperationException("The VNC WebSocket daemon exited during startup.");
                }

                try
                {
                    using TcpClient probe = new(AddressFamily.InterNetwork);
                    await probe.ConnectAsync(IPAddress.Loopback, port, startup.Token);

                    // Allow a bind failure to become visible before accepting this listener.
                    await Task.Delay(TimeSpan.FromMilliseconds(100), startup.Token);
                    if (owned.Exited.IsCancellationRequested)
                    {
                        throw new InvalidOperationException("The VNC WebSocket daemon exited during startup.");
                    }

                    return owned;
                }
                catch (SocketException)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50), startup.Token);
                }
            }
        }
        catch
        {
            await owned.DisposeAsync();
            throw;
        }
    }

    private sealed class OwnedProcess : IWebsockifyProcess
    {
        private readonly Process _process;
        private readonly ILogger _logger;
        private readonly CancellationTokenSource _exited = new();
        private readonly CancellationTokenRegistration _stopping;
        private readonly Task _exit;
        private readonly Task _stdout;
        private readonly Task _stderr;

        public OwnedProcess(Process process, int port, CancellationToken stoppingToken, ILogger logger)
        {
            _process = process;
            _logger = logger;
            Port = port;
            _stdout = DrainAsync(process.StandardOutput.BaseStream);
            _stderr = DrainAsync(process.StandardError.BaseStream);
            _exit = ObserveExitAsync();
            _stopping = stoppingToken.Register(Terminate);
        }

        public int Port { get; }

        public CancellationToken Exited
        {
            get
            {
                return _exited.Token;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stopping.DisposeAsync();
            Terminate();
            try
            {
                await _exit;
                await Task.WhenAll(_stdout, _stderr).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception exception)
            {
                _logger.LogWarning("VNC child cleanup failed ({Category}).", exception.GetType().Name);
            }
            finally
            {
                _process.Dispose();
            }
        }

        private async Task ObserveExitAsync()
        {
            try
            {
                await _process.WaitForExitAsync(CancellationToken.None);
            }
            finally
            {
                await _exited.CancelAsync();
            }
        }

        private async Task DrainAsync(Stream stream)
        {
            try
            {
                // Discard output without buffering credentials or Python tracebacks in memory.
                await stream.CopyToAsync(Stream.Null);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
            }
        }

        private void Terminate()
        {
            try
            {
                if (!_process.HasExited)
                {
                    // websockify 0.9 forks workers. Only kill the tree rooted at our own child.
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception exception)
            {
                _logger.LogWarning("VNC child termination failed ({Category}).", exception.GetType().Name);
            }
        }
    }
}

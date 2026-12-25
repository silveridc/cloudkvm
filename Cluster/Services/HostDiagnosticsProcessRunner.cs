using System.Diagnostics;

namespace Cluster.Services;

public sealed record HostDiagnosticsCommandResult(int ExitCode, string StandardOutput, bool HasStandardError = false);

internal static class HostDiagnosticsProcessRunner
{
    internal const int MaximumLineBytes = 1024;
    internal const int UnitOutputBytes = 2048;
    internal const int JournalOutputBytes = 56 * 1024;
    private const int _errorBytes = 1024;

    internal static async Task<HostDiagnosticsCommandResult> RunAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Process process = Process.Start(start) ?? throw new IOException("Unable to start diagnostics.");
        using CancellationTokenSource pipes = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<string> output = ReadOutputAsync(process.StandardOutput.BaseStream, start.FileName == "/usr/bin/systemctl" ? UnitOutputBytes : JournalOutputBytes, pipes.Token);
        Task<bool> error = DrainErrorAsync(process.StandardError.BaseStream, pipes.Token);
        try
        {
            // Observe either pipe immediately: waiting for both first can deadlock on overflow.
            Task first = await Task.WhenAny(output, error).WaitAsync(cancellationToken);
            await first;
            await Task.WhenAll(output, error).WaitAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return new HostDiagnosticsCommandResult(process.ExitCode, await output, await error);
        }
        finally
        {
            pipes.Cancel();
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                using CancellationTokenSource reap = new(TimeSpan.FromSeconds(1));
                await process.WaitForExitAsync(reap.Token);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
            {
                // Only the process created above is eligible for termination.
            }

            try
            {
                await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception)
            {
                // Observe pipe failures without retaining or logging their contents.
            }
        }
    }

    private static async Task<string> ReadOutputAsync(Stream stream, int maximumBytes, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[maximumBytes + 1];
        int count = 0;
        int line = 0;
        while (count < bytes.Length)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(count), cancellationToken);
            if (read == 0)
            {
                return new System.Text.UTF8Encoding(false, true).GetString(bytes, 0, count);
            }

            for (int index = count; index < count + read; index++)
            {
                line = bytes[index] == (byte)'\n' ? 0 : line + 1;
                if (line > MaximumLineBytes)
                {
                    throw new InvalidDataException("Diagnostics line limit exceeded.");
                }
            }

            count += read;
            if (count > maximumBytes)
            {
                throw new InvalidDataException("Diagnostics output limit exceeded.");
            }
        }

        throw new InvalidDataException("Diagnostics output limit exceeded.");
    }

    private static async Task<bool> DrainErrorAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[_errorBytes + 1];
        int read = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
        if (read > _errorBytes)
        {
            throw new InvalidDataException("Diagnostics error output limit exceeded.");
        }

        return read != 0;
    }
}

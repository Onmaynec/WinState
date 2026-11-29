using System.Diagnostics;

namespace WinState.Domain.Providers;

/// <summary>Не начинаем rollback после отмены, пока запущенный дочерний процесс не завершён.</summary>
public static class ExternalProcess
{
    public static async Task WaitForExitAsync(Process process, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromMinutes(15));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception
                or NotSupportedException)
            {
                // Leave Running in the WAL, do not start an unsafe automatic rollback.
                if (!process.HasExited)
                    throw new ProcessTerminationException("Не удалось остановить дочерний процесс; проверьте его состояние перед recover.", exception);
            }
            await process.WaitForExitAsync(CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Истёк тайм-аут внешнего процесса; процесс остановлен.");
        }
    }
}

public sealed class ProcessTerminationException(string message, Exception innerException)
    : Exception(message, innerException) { }

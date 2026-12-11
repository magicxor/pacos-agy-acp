using System.IO.Pipelines;
using System.Text;
using CliWrap;

namespace Pacos.Services.Acp;

/// <summary>
/// Runs <c>agy acp</c> as a long-lived subprocess and exposes its stdin/stdout as an
/// <see cref="IAcpTransport"/>.
/// </summary>
public sealed class AcpProcessTransport : IAcpTransport
{
    // Closing stdin is agy's shutdown signal: it exits on its own, well under a second when
    // idle, and its stdio MCP servers follow once they notice their own stdin closing (agy
    // does not wait for them). Only an agy that ignores the signal is killed, with its tree.
    private static readonly TimeSpan GracefulExitTimeout = TimeSpan.FromSeconds(5);

    private readonly ILogger _logger;
    private readonly string _command;
    private readonly IReadOnlyList<string> _args;
    private readonly string _workingDir;
    private readonly IReadOnlyDictionary<string, string?> _environment;
    private readonly TimeProvider _timeProvider;

    private readonly Pipe _stdinPipe = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _forcefulCts = new();

    private Task? _runTask;
    private volatile bool _alive;
    private int _disposed;

    public AcpProcessTransport(
        ILogger logger,
        string command,
        IReadOnlyList<string> args,
        string workingDir,
        IReadOnlyDictionary<string, string?> environment,
        TimeProvider timeProvider)
    {
        _logger = logger;
        _command = command;
        _args = args;
        _workingDir = workingDir;
        _environment = environment;
        _timeProvider = timeProvider;
    }

    public bool IsAlive => _alive;

    public void Start(Func<string, CancellationToken, Task> onLineAsync, Action onClosed)
    {
        // UTF-8 is spelled out: CliWrap otherwise decodes with the console code page, which
        // on Windows mangles everything outside ASCII.
        var command = Cli.Wrap(_command)
            .WithArguments(_args)
            .WithWorkingDirectory(_workingDir)
            .WithEnvironmentVariables(_environment)
            .WithValidation(CommandResultValidation.None)
            .WithStandardInputPipe(PipeSource.FromStream(_stdinPipe.Reader.AsStream()))
            .WithStandardOutputPipe(PipeTarget.ToDelegate(onLineAsync, Encoding.UTF8))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(OnStderrLine, Encoding.UTF8));

        _alive = true;
        _runTask = RunAsync(command, onClosed);
        _logger.LogInformation(
            "Spawned agy process '{Command} {Args}' in '{WorkingDir}'",
            _command,
            string.Join(' ', _args),
            _workingDir);
    }

    public async Task SendLineAsync(string line, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            await _stdinPipe.Writer.WriteAsync(bytes, cancellationToken);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task RunAsync(Command command, Action onClosed)
    {
        try
        {
            await command.ExecuteAsync(_forcefulCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected when the transport is disposed.
        }
        catch (Exception e)
        {
            _logger.LogError(e, "agy process terminated unexpectedly");
        }
        finally
        {
            _alive = false;
            onClosed();
        }
    }

    private void OnStderrLine(string line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            _logger.LogWarning("agy stderr: {Line}", line.TrimEnd());
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _alive = false;

        try
        {
            await _stdinPipe.Writer.CompleteAsync();
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Failed to complete agy stdin pipe");
        }

        if (_runTask is not null)
        {
            try
            {
                await _runTask.WaitAsync(GracefulExitTimeout, _timeProvider, CancellationToken.None);
            }
            catch (TimeoutException e)
            {
                _logger.LogWarning(
                    e,
                    "agy did not exit within {Timeout}s of its stdin closing; killing its process tree",
                    GracefulExitTimeout.TotalSeconds);
                await _forcefulCts.CancelAsync();
                await _runTask;
            }

            _runTask.Dispose();
        }

        _forcefulCts.Dispose();
        _writeLock.Dispose();
    }
}

using System;
using System.Threading;
using System.Threading.Tasks;
using YTPlayer.Models;

namespace YTPlayer.Core.Playback
{
    /// <summary>
    /// 播放命令队列 - 统一管理所有播放命令，确保串行执行和优雅取消
    /// </summary>
    public class PlaybackCommandQueue : IDisposable
    {
        private readonly PlaybackOrchestrator _orchestrator;
        private readonly PlaybackQueueManager _queueManager;
        private readonly SemaphoreSlim _executionSemaphore;
        private CancellationTokenSource? _currentCts;
        private bool _disposed;

        private static readonly TimeSpan ExecutionSemaphoreTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(20);

        // 命令执行回调（用于需要 MainForm 上下文的操作）
        public Func<PlaybackCommand, CancellationToken, Task<CommandResult>>? OnExecuteNext { get; set; }
        public Func<PlaybackCommand, CancellationToken, Task<CommandResult>>? OnExecutePrevious { get; set; }

        public event EventHandler<CommandStateChangedEventArgs>? CommandStateChanged;

        public PlaybackCommandQueue(PlaybackOrchestrator orchestrator, PlaybackQueueManager queueManager)
        {
            _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
            _queueManager = queueManager ?? throw new ArgumentNullException(nameof(queueManager));
            _executionSemaphore = new SemaphoreSlim(1, 1);  // 确保命令串行执行
        }

        /// <summary>
        /// 提交新命令（会取消当前命令）
        /// </summary>
        public async Task<CommandResult> EnqueueCommandAsync(PlaybackCommand command)
        {
            if (_disposed)
            {
                return CommandResult.Cancelled;
            }

            // 等待获取执行权（串行执行）
            if (!await TryEnterExecutionSemaphoreAsync(command.CancellationToken).ConfigureAwait(false))
            {
                return CommandResult.Cancelled;
            }

            bool lockTaken = true;
            try
            {
                // 取消当前命令
                _currentCts?.Cancel();
                _currentCts?.Dispose();

                // 创建新的取消源（链接外部取消令牌）
                _currentCts = CancellationTokenSource.CreateLinkedTokenSource(command.CancellationToken);
                TimeSpan commandTimeout = GetCommandTimeout(command.Type);
                _currentCts.CancelAfter(commandTimeout);
                var ct = _currentCts.Token;

                // 触发命令开始事件
                OnCommandStateChanged(command, CommandState.Executing);

                // 执行命令
                var result = await ExecuteCommandInternalAsync(command, ct).ConfigureAwait(false);

                // 触发命令完成事件
                OnCommandStateChanged(command, result.IsSuccess ? CommandState.Completed : CommandState.Failed, result.ErrorMessage);

                return result;
            }
            catch (OperationCanceledException)
            {
                if (!command.CancellationToken.IsCancellationRequested)
                {
                    OnCommandStateChanged(command, CommandState.Failed, L.T("Playback command timed out"));
                    return CommandResult.Error(L.T("Playback command timed out"));
                }

                OnCommandStateChanged(command, CommandState.Cancelled);
                return CommandResult.Cancelled;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CommandQueue] 命令执行异常: {ex.Message}");
                OnCommandStateChanged(command, CommandState.Failed, ex.Message);
                return CommandResult.Error(ex);
            }
            finally
            {
                if (lockTaken)
                {
                    try
                    {
                        _executionSemaphore.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                        // 已释放时忽略
                    }
                }
            }
        }

        private async Task<CommandResult> ExecuteCommandInternalAsync(PlaybackCommand command, CancellationToken ct)
        {
            System.Diagnostics.Debug.WriteLine($"[CommandQueue] 开始执行命令: {command.Type}");

            try
            {
                switch (command.Type)
                {
                    case CommandType.Play:
                        if (command.Payload is not SongInfo song)
                        {
                            return CommandResult.Error(L.T("Playback command has no valid song details"));
                        }

                        bool playSuccess = await _orchestrator.PlayAsync(song, ct).ConfigureAwait(false);
                        return playSuccess ? CommandResult.Success : CommandResult.Error(L.T("Playback failed"));

                    case CommandType.Pause:
                        bool pauseSuccess = await _orchestrator.PauseAsync(15, ct).ConfigureAwait(false);
                        return pauseSuccess ? CommandResult.Success : CommandResult.Error(L.T("Could not pause"));

                    case CommandType.Resume:
                        bool resumeSuccess = await _orchestrator.ResumeAsync(15, ct).ConfigureAwait(false);
                        return resumeSuccess ? CommandResult.Success : CommandResult.Error(L.T("Could not resume playback"));

                    case CommandType.Seek:
                        double position = command.Payload is double value
                            ? value
                            : command.Payload is float f
                                ? f
                                : command.Payload is TimeSpan span
                                    ? span.TotalSeconds
                                    : throw new ArgumentException(L.T("The seek command has no valid position."), nameof(command));

                        bool seekSuccess = await _orchestrator.SeekAsync(position, 15, ct).ConfigureAwait(false);
                        return seekSuccess ? CommandResult.Success : CommandResult.Error(L.T("Could not jump to the requested position"));

                    case CommandType.Next:
                        // 调用 MainForm 的下一曲逻辑
                        if (OnExecuteNext != null)
                        {
                            return await OnExecuteNext(command, ct).ConfigureAwait(false);
                        }
                        return CommandResult.Error(L.T("No handler for next track"));

                    case CommandType.Previous:
                        // 调用 MainForm 的上一曲逻辑
                        if (OnExecutePrevious != null)
                        {
                            return await OnExecutePrevious(command, ct).ConfigureAwait(false);
                        }
                        return CommandResult.Error(L.T("No handler for previous track"));

                    case CommandType.Stop:
                        bool stopSuccess = await _orchestrator.StopAsync().ConfigureAwait(false);
                        return stopSuccess ? CommandResult.Success : CommandResult.Error(L.T("Could not stop playback"));

                    default:
                        return CommandResult.Error(L.F($"Unknown command type: {command.Type}"));
                }
            }
            catch (OperationCanceledException)
            {
                throw;  // 取消操作向上传递
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CommandQueue] 命令执行内部异常: {ex.Message}");
                return CommandResult.Error(ex);
            }
        }

        private void OnCommandStateChanged(PlaybackCommand command, CommandState state, string? message = null)
        {
            CommandStateChanged?.Invoke(this, new CommandStateChangedEventArgs(command, state, message));
        }

        /// <summary>
        /// 取消所有待处理的命令
        /// </summary>
        public void CancelAll()
        {
            _currentCts?.Cancel();
        }

        public void Dispose()
        {
            if (_disposed) return;

            _currentCts?.Cancel();
            _currentCts?.Dispose();
            _executionSemaphore?.Dispose();
            _disposed = true;
        }

        private async Task<bool> TryEnterExecutionSemaphoreAsync(CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return false;
            }

            using var timeoutCts = new CancellationTokenSource(ExecutionSemaphoreTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            try
            {
                await _executionSemaphore.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine("[CommandQueue] Wait execution semaphore timeout");
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        private static TimeSpan GetCommandTimeout(CommandType commandType)
        {
            return commandType switch
            {
                CommandType.Seek => TimeSpan.FromSeconds(25),
                CommandType.Play => TimeSpan.FromSeconds(30),
                CommandType.Next => TimeSpan.FromSeconds(15),
                CommandType.Previous => TimeSpan.FromSeconds(15),
                _ => DefaultCommandTimeout
            };
        }
    }

    #region 命令模型和枚举

    /// <summary>
    /// 命令类型
    /// </summary>
    public enum CommandType
    {
        Play,        // 播放指定歌曲
        Pause,       // 暂停
        Resume,      // 恢复播放
        Stop,        // 停止
        Seek,        // 跳转
        Next,        // 下一曲
        Previous     // 上一曲
    }

    /// <summary>
    /// 命令状态
    /// </summary>
    public enum CommandState
    {
        Queued,      // 排队中
        Executing,   // 执行中
        Completed,   // 已完成
        Cancelled,   // 已取消
        Failed       // 失败
    }

    /// <summary>
    /// 播放命令
    /// </summary>
    public class PlaybackCommand
    {
        public CommandType Type { get; set; }
        public object? Payload { get; set; }  // 例如: SongInfo, double(Seek位置)
        public int Priority { get; set; }     // 0 = 低, 100 = 高（预留，当前未使用）
        public CancellationToken CancellationToken { get; set; } = CancellationToken.None;

        public override string ToString()
        {
            return $"Command[Type={Type}, Payload={Payload}, Priority={Priority}]";
        }
    }

    /// <summary>
    /// 命令执行结果
    /// </summary>
    public class CommandResult
    {
        public bool IsSuccess { get; private set; }
        public string? ErrorMessage { get; private set; }

        public static CommandResult Success { get; } = new CommandResult { IsSuccess = true };
        public static CommandResult Cancelled => new CommandResult { IsSuccess = false, ErrorMessage = L.T("Canceled") };

        public static CommandResult Error(string? message)
        {
            return new CommandResult
            {
                IsSuccess = false,
                ErrorMessage = string.IsNullOrWhiteSpace(message) ? L.T("An unknown error occurred") : message
            };
        }

        public static CommandResult Error(Exception? ex) => Error(ex?.Message);

        public override string ToString()
        {
            return IsSuccess ? "Success" : $"Failed: {ErrorMessage ?? L.T("Unknown error")}";
        }
    }

    /// <summary>
    /// 命令状态变更事件参数
    /// </summary>
    public class CommandStateChangedEventArgs : EventArgs
    {
        public PlaybackCommand Command { get; }
        public CommandState State { get; }
        public string? Message { get; }

        public CommandStateChangedEventArgs(PlaybackCommand command, CommandState state, string? message = null)
        {
            Command = command;
            State = state;
            Message = message;
        }

        public override string ToString()
        {
            return $"CommandStateChanged[Command={Command.Type}, State={State}, Message={Message}]";
        }
    }

    #endregion
}





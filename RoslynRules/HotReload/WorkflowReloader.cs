using Microsoft.Extensions.Logging;
using RoslynRules.Compiler;
using RoslynRules.Models;
using RoslynRules.Snapshots;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace RoslynRules.HotReload
{
    /// <summary>
    /// Serves a compiled workflow from a rules file and replaces it when the file changes,
    /// without restarting the process.
    /// <para>
    /// A reload builds a new workflow and swaps it in atomically; the old one is never modified, so
    /// executions already in progress finish against the version they started with. If the changed
    /// file cannot be loaded, validated or compiled, the last good workflow keeps being served.
    /// </para>
    /// <para>
    /// Rules files are compiled as trusted, full-trust code. Anyone who can write to the watched
    /// file can run code in this process.
    /// </para>
    /// </summary>
    public sealed class WorkflowReloader : IDisposable
    {
        private const int MaxReadAttempts = 10;
        private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(250);

        private readonly string _path;
        private readonly RuleParameter _parameter;
        private readonly Func<string, Workflow> _loader;
        private readonly string[]? _additionalNamespaces;
        private readonly AssemblyReferenceProvider? _referenceProvider;
        private readonly TimeSpan _debounce;
        private readonly ILogger? _logger;

        private readonly object _reloadLock = new();
        private readonly object _signal = new();
        private bool _changePending; // guarded by _signal
        private readonly FileSystemWatcher _watcher;
        private volatile CompiledWorkflow _current;
        private volatile bool _disposed;

        /// <summary>
        /// The workflow currently being served. Always compiled and valid. Read it once per unit of
        /// work if several calls must see the same version. Remains usable after disposal.
        /// </summary>
        public CompiledWorkflow Current => _current;

        /// <summary>
        /// Fired after a changed file was swapped in. File changes raise it on a background thread.
        /// </summary>
        public event EventHandler<WorkflowReloadedEventArgs>? Reloaded;

        /// <summary>
        /// Fired when a reload failed and <see cref="Current"/> was left unchanged. File changes
        /// raise it on a background thread.
        /// </summary>
        public event EventHandler<WorkflowReloadFailedEventArgs>? ReloadFailed;

        private WorkflowReloader(string path, RuleParameter parameter, Func<string, Workflow> loader,
            string[]? additionalNamespaces, AssemblyReferenceProvider? referenceProvider, TimeSpan debounce, ILogger? logger)
        {
            _path = path;
            _parameter = parameter;
            _loader = loader;
            _additionalNamespaces = additionalNamespaces;
            _referenceProvider = referenceProvider;
            _debounce = debounce;
            _logger = logger;
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
            };

            try
            {
                _watcher.Changed += (_, _) => ScheduleReload();
                _watcher.Created += (_, _) => ScheduleReload();
                _watcher.Renamed += (_, _) => ScheduleReload(); // editors that save via a temporary file
                _watcher.Error += OnWatcherError;

                lock (_reloadLock)
                {
                    // Watch before the first load so a change made while it compiles is not missed.
                    _watcher.EnableRaisingEvents = true;
                    _current = Load();
                }
            }
            catch
            {
                Dispose();
                throw;
            }

            // A dedicated thread, because a thread-pool timer would be delayed for as long as the pool
            // is busy, and compiling would block a pool thread for seconds.
            new Thread(ReloadOnChange) { IsBackground = true, Name = "RoslynRules hot reload" }.Start();
        }

        /// <summary>
        /// Loads and compiles a rules file, then watches it for changes.
        /// JIT-only: throws <see cref="Exceptions.AotCompatibilityException"/> under Native AOT.
        /// </summary>
        /// <param name="path">The rules file to load and watch.</param>
        /// <param name="parameter">Parameter name and type the rules are compiled for. Stays the same across reloads.</param>
        /// <param name="loader">
        /// Creates a new, uncompiled workflow from the file path, for example
        /// <c>path => JsonRuleLoader.LoadWorkflowFromFile(path)</c>. Attach loggers and event handlers
        /// here: every reload starts from a new workflow, so they are not carried over.
        /// </param>
        /// <param name="additionalNamespaces">Extra namespaces for expression compilation.</param>
        /// <param name="referenceProvider">Optional custom assembly reference provider.</param>
        /// <param name="debounce">How long the file must be unchanged before it is reloaded. Defaults to 250 ms.</param>
        /// <param name="logger">Optional logger for reloads, failures and exceptions thrown by event handlers.</param>
        /// <exception cref="FileNotFoundException">Thrown when the file does not exist.</exception>
        /// <remarks>
        /// The first load has no earlier version to fall back on, so any load, validation or
        /// compilation error is thrown to the caller.
        /// </remarks>
        public static WorkflowReloader Watch(
            string path,
            RuleParameter parameter,
            Func<string, Workflow> loader,
            string[]? additionalNamespaces = null,
            AssemblyReferenceProvider? referenceProvider = null,
            TimeSpan? debounce = null,
            ILogger? logger = null)
        {
            AotCompatibility.ThrowIfAot(nameof(WorkflowReloader) + "." + nameof(Watch));
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(parameter);
            ArgumentNullException.ThrowIfNull(loader);
            if (debounce < TimeSpan.Zero || debounce > TimeSpan.FromDays(1))
                throw new ArgumentOutOfRangeException(nameof(debounce), debounce, "Debounce must be between zero and one day.");

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Rules file '{fullPath}' does not exist.", fullPath);

            return new WorkflowReloader(fullPath, parameter, loader, additionalNamespaces, referenceProvider,
                debounce ?? DefaultDebounce, logger);
        }

        /// <summary>
        /// Reloads the file immediately on the calling thread, whether or not it changed. Useful where
        /// file change notifications are unreliable, such as network shares and containers.
        /// </summary>
        /// <returns>True if the new workflow is now current; false if the reload failed and
        /// <see cref="ReloadFailed"/> was raised.</returns>
        public bool ReloadNow()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return TryReload();
        }

        /// <summary>
        /// Stops watching the file. <see cref="Current"/> remains usable. A reload already in
        /// progress is discarded.
        /// </summary>
        public void Dispose()
        {
            _disposed = true;
            _watcher.Dispose();
            lock (_signal)
            {
                Monitor.Pulse(_signal); // let the reload thread end
            }
        }

        private void ScheduleReload()
        {
            lock (_signal)
            {
                _changePending = true;
                Monitor.Pulse(_signal);
            }
        }

        private void ReloadOnChange()
        {
            while (true)
            {
                lock (_signal)
                {
                    while (!_changePending && !_disposed)
                        Monitor.Wait(_signal);

                    // Start waiting again on every further change, so a burst of saves causes one reload.
                    while (_changePending && !_disposed)
                    {
                        _changePending = false;
                        Monitor.Wait(_signal, _debounce);
                    }
                }

                if (_disposed)
                    return;

                TryReload();
            }
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            // Notifications may have been lost, so reload in case the file changed.
            _logger?.LogWarning(e.GetException(), "Watching rules file {Path} reported an error; reloading it", _path);
            ScheduleReload();
        }

        private bool TryReload()
        {
            CompiledWorkflow next, previous;
            try
            {
                lock (_reloadLock)
                {
                    if (_disposed)
                        return false;

                    next = Load();

                    if (_disposed)
                        return false;

                    // Dropping the reference is enough to free the old version: its assemblies are
                    // collected once the last execution using it has finished.
                    previous = _current;
                    _current = next;
                }
            }
            catch (Exception ex)
            {
                if (_disposed)
                    return false;

                _logger?.LogError(ex, "Reloading rules file {Path} failed; still serving the last good workflow", _path);
                Raise(ReloadFailed, new WorkflowReloadFailedEventArgs(ex));
                return false;
            }

            _logger?.LogInformation("Reloaded rules file {Path} (workflow version {Version})", _path, next.Version);
            Raise(Reloaded, new WorkflowReloadedEventArgs(next, previous));
            return true;
        }

        private CompiledWorkflow Load()
        {
            var workflow = LoadWithRetry()
                ?? throw new InvalidOperationException($"The loader returned null for rules file '{_path}'.");

            // Compiling the live instance again would modify it while it is executing.
            if (ReferenceEquals(workflow, _current?.Workflow))
                throw new InvalidOperationException("The loader must return a new workflow each time it is called.");

            workflow.Validate();

            try
            {
                // Validation only checks syntax; errors such as an unknown property surface here.
                return CompiledWorkflow.Compile(workflow, _parameter, _additionalNamespaces, _referenceProvider);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                // Expressions are compiled via reflection; surface the actual compiler error.
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Calls the loader, retrying while another process is still writing or replacing the file.
        /// </summary>
        private Workflow? LoadWithRetry()
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return _loader(_path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    && attempt < MaxReadAttempts && !_disposed)
                {
                    Thread.Sleep(ReadRetryDelay);
                }
            }
        }

        private void Raise<TArgs>(EventHandler<TArgs>? handler, TArgs args) where TArgs : EventArgs
        {
            try
            {
                handler?.Invoke(this, args);
            }
            catch (Exception ex)
            {
                // Usually on a background thread, where an unhandled exception would end the process.
                _logger?.LogError(ex, "An event handler of the reloader for {Path} threw an exception", _path);
            }
        }
    }
}
